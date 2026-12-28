// Robots.VPS server provisioning: deploy OsEngine on a VPS and register this computer's SSH key.
using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;

namespace OsEngine.OsTrader.Gui.RobotsVps
{
    // Everything runs over plain SSH/SFTP with the root login, so it works on a fresh server where
    // OsEngine (and its MCP API) does not exist yet.
    internal sealed class VpsProvisioner
    {
        // Files shipped next to OsEngine.exe: the setup script (copied by the build) and the headless
        // linux-x64 build package (produced in D:\ff-research\headless, not stored in git — ~60 MB).
        public const string PackageFolder = "VpsServer";
        public const string ScriptFileName = "osengine-setup.sh";
        public const string PackageFileName = "osengine-headless-linux-x64.tgz";

        private const string RemoteScript = "/tmp/osengine-setup.sh";
        private const string RemotePackage = "/tmp/osengine-app.tgz";
        private const string RemoteCustom = "/tmp/osengine-custom.tgz";

        private readonly VpsSshCredentials _credentials;
        private readonly Action<string> _log;

        public VpsProvisioner(VpsSshCredentials credentials, Action<string> log)
        {
            _credentials = credentials;
            _log = log;
        }

        public static string LocalPath(string fileName) =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, PackageFolder, fileName);

        // One place for the build package that every copy of OsEngineVPS on this computer sees (%LOCALAPPDATA%\OsEngineVPS\VpsServer):
        // headless/build-package.sh puts each new package there as well, so a client started from another folder (another clone,
        // Google Drive) does not keep offering an old package.
        public static string SharedPackageFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OsEngineVPS", PackageFolder);

        // The build package to install: the newer (by file time) of the one next to this program and the shared one.
        // Returns the path next to the program when neither exists (for the "put the package here" messages).
        public static string PackagePath()
        {
            string own = LocalPath(PackageFileName);
            string shared = Path.Combine(SharedPackageFolder, PackageFileName);

            if (!File.Exists(shared)) return own;
            if (!File.Exists(own)) return shared;

            return File.GetLastWriteTimeUtc(shared) > File.GetLastWriteTimeUtc(own) ? shared : own;
        }

        // When the build package was made (file time, UTC); null when there is no package
        public static DateTime? LocalPackageTimeUtc()
        {
            string path = PackagePath();
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }

        // A terminal that runs another build installed AFTER the local package was made runs a newer build: "Update build" would
        // put it back on the older one. Such terminals are not updated (a deliberate rollback is done with app.prev on the server).
        // Terminals installed before versioning (no install time) are not treated as newer.
        public static bool RunsNewerBuild(VpsInstance instance, string localVersion, DateTime? localTimeUtc) =>
            instance.Build != localVersion
            && !string.IsNullOrEmpty(instance.Build)
            && instance.BuildTimeUtc.HasValue
            && localTimeUtc.HasValue
            && instance.BuildTimeUtc.Value > localTimeUtc.Value.AddMinutes(1);

        // Uploads what the server is missing and runs osengine-setup.sh, showing its progress in the log.
        // Safe on a working server: the script only fills in what is absent ("repair" mode).
        // instanceName: VpsRemoteSession.MainInstance for the main terminal, otherwise an extra terminal
        // (/opt/osengine-<name>, service osengine-<name>, its own MCP port).
        public Task DeployAsync(CancellationToken cancel) =>
            DeployAsync(VpsRemoteSession.MainInstance, VpsInstances.MainPort, cancel);

        public async Task DeployAsync(string instanceName, int mcpPort, CancellationToken cancel)
        {
            string baseFolder = VpsInstances.BaseFolderFor(instanceName);
            string environment = $"OSENGINE_BASE={baseFolder} OSENGINE_SERVICE={VpsInstances.ServiceFor(instanceName)} OSENGINE_MCP_PORT={mcpPort}";

            string scriptPath = LocalPath(ScriptFileName);
            if (!File.Exists(scriptPath)) throw new FileNotFoundException("Setup script not found", scriptPath);

            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);

            using SftpClient sftp = new SftpClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(sftp, _log, cancel).ConfigureAwait(false);

            _log("Connected to " + _credentials.HostId + " as " + _credentials.User);

            try
            {
                // Windows checkouts may turn LF into CRLF — bash needs LF.
                string script = File.ReadAllText(scriptPath).Replace("\r\n", "\n");
                await UploadAsync(sftp, new MemoryStream(Encoding.UTF8.GetBytes(script)), RemoteScript, "setup script", cancel).ConfigureAwait(false);

                // an extra terminal copies the build and the robot scripts from the main one on the server itself
                bool appInstalled = Run(ssh, $"test -x {baseFolder}/app/OsEngine || test -x /opt/osengine/app/OsEngine") == 0;
                string packageArg = "";

                if (appInstalled)
                {
                    _log("OsEngine build is already installed on the server — package upload skipped");
                }
                else
                {
                    string packagePath = PackagePath();
                    if (!File.Exists(packagePath)) throw new FileNotFoundException("Server build package not found", packagePath);

                    using FileStream package = File.OpenRead(packagePath);
                    await UploadAsync(sftp, package, RemotePackage, "OsEngine build", cancel).ConfigureAwait(false);
                    packageArg = RemotePackage;
                }

                bool customPresent = Run(ssh, $"test -d {baseFolder}/data/Custom/Robots || test -d /opt/osengine/data/Custom/Robots") == 0;
                string customArg = "";
                string customFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Custom");

                if (customPresent)
                {
                    _log("Robot scripts (Custom) are already on the server — upload skipped");
                }
                else if (Directory.Exists(customFolder))
                {
                    using MemoryStream custom = PackFolder(customFolder);
                    await UploadAsync(sftp, custom, RemoteCustom, "robot scripts (Custom)", cancel).ConfigureAwait(false);
                    customArg = RemoteCustom;
                }

                _log("Running the setup script on the server...");
                int exitCode = await RunStreamingAsync(ssh, $"{environment} bash {RemoteScript} '{packageArg}' '{customArg}'", cancel).ConfigureAwait(false);

                if (exitCode != 0)
                {
                    throw new InvalidOperationException($"Setup script failed (exit code {exitCode}) — see the lines above");
                }

                _log("Server is ready");
                await InstallReleaseToolAsync(sftp, ssh, cancel).ConfigureAwait(false);
                await TryInstallSystemUpdateToolAsync(sftp, ssh, cancel).ConfigureAwait(false);
            }
            finally
            {
                Run(ssh, $"rm -f {RemoteScript} {RemotePackage} {RemoteCustom}");
            }
        }

        public const string ReleaseToolFileName = "osengine-release.sh";
        public const string ReleaseSignersFileName = "release-signers";

        // "osengine-release": updates the terminals from the newest SIGNED release of the server package on GitHub
        // (started from the phone app or by hand) — plus the permanent copy of osengine-update.sh it calls and the public
        // half of the signing key. Installed or refreshed by every deploy and every build update; no terminal is touched,
        // and a failure here never fails the deploy / update itself.
        private async Task InstallReleaseToolAsync(SftpClient sftp, SshClient ssh, CancellationToken cancel)
        {
            try
            {
                string[] sources = { ReleaseToolFileName, UpdateScriptFileName, ReleaseSignersFileName };
                string[] remotes = { "/tmp/osengine-release.sh", "/tmp/osengine-update-permanent.sh", "/tmp/release-signers" };

                if (sources.Any(name => !File.Exists(LocalPath(name))))
                {
                    _log("The update tool for the phone app (osengine-release) was not installed: its files are missing next to the program");
                    return;
                }

                for (int i = 0; i < sources.Length; i++)
                {
                    string text = File.ReadAllText(LocalPath(sources[i])).Replace("\r\n", "\n");
                    await UploadAsync(sftp, new MemoryStream(Encoding.UTF8.GetBytes(text)), remotes[i], sources[i], cancel).ConfigureAwait(false);
                }

                int exitCode = Run(ssh,
                    "set -e; install -d -m 755 /etc/osengine /usr/local/lib/osengine /var/lib/osengine-release; "
                    + "install -m 755 /tmp/osengine-release.sh /usr/local/bin/osengine-release; "
                    + "install -m 755 /tmp/osengine-update-permanent.sh /usr/local/lib/osengine/osengine-update.sh; "
                    + "install -m 644 /tmp/release-signers /etc/osengine/allowed_signers; "
                    + "[ -f /etc/osengine/release.conf ] || printf 'REPO=InterVictor/OsEngineVPS\\nTAG_PREFIX=server-\\n' > /etc/osengine/release.conf; "
                    + "rm -f /tmp/osengine-release.sh /tmp/osengine-update-permanent.sh /tmp/release-signers");

                _log(exitCode == 0
                    ? "Update tool for the phone app installed on the server (osengine-release)"
                    : $"The update tool for the phone app could not be installed (exit code {exitCode})");
            }
            catch (Exception ex)
            {
                _log("The update tool for the phone app was not installed: " + ex.Message);
            }
        }

        public const string UpdateScriptFileName = "osengine-update.sh";
        private const string RemoteUpdateScript = "/tmp/osengine-update.sh";

        // SHA-256 of the local build package, first 8 chars — the same short id the server shows per terminal.
        // Cached by path, size and file time: the windows ask for it on every refresh, the package is ~65 MB.
        public static string LocalPackageVersion()
        {
            string path = PackagePath();
            if (!File.Exists(path)) return null;

            FileInfo info = new FileInfo(path);
            string key = path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;

            lock (_versionLocker)
            {
                if (_versionKey == key) return _version;
            }

            string version;
            using (FileStream stream = File.OpenRead(path))
            {
                byte[] hash = System.Security.Cryptography.SHA256.HashData(stream);
                version = Convert.ToHexString(hash).ToLowerInvariant().Substring(0, 8);
            }

            lock (_versionLocker)
            {
                _versionKey = key;
                _version = version;
            }

            return version;
        }

        private static readonly object _versionLocker = new object();
        private static string _versionKey;
        private static string _version;

        // Uploads the local build package once and updates the terminals one by one with osengine-update.sh
        // (new build next to the old one, switch, health check, automatic rollback). Terminals that already run
        // this package are skipped. Throws if any terminal failed (the others are still updated).
        public async Task UpdateBuildAsync(IReadOnlyList<VpsInstance> instances, CancellationToken cancel)
        {
            string scriptPath = LocalPath(UpdateScriptFileName);
            string packagePath = PackagePath();
            if (!File.Exists(scriptPath)) throw new FileNotFoundException("Update script not found", scriptPath);
            if (!File.Exists(packagePath)) throw new FileNotFoundException("Server build package not found", packagePath);

            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);
            using SftpClient sftp = new SftpClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(sftp, _log, cancel).ConfigureAwait(false);

            List<string> failed = new List<string>();

            try
            {
                string script = File.ReadAllText(scriptPath).Replace("\r\n", "\n");
                await UploadAsync(sftp, new MemoryStream(Encoding.UTF8.GetBytes(script)), RemoteUpdateScript, "update script", cancel).ConfigureAwait(false);
                await InstallReleaseToolAsync(sftp, ssh, cancel).ConfigureAwait(false);
                await TryInstallSystemUpdateToolAsync(sftp, ssh, cancel).ConfigureAwait(false);

                using (FileStream package = File.OpenRead(packagePath))
                {
                    await UploadAsync(sftp, package, RemotePackage, "OsEngine build", cancel).ConfigureAwait(false);
                }

                foreach (VpsInstance instance in instances)
                {
                    _log($"=== Updating terminal \"{instance.Name}\" ===");
                    int exitCode = await RunStreamingAsync(ssh,
                        $"{InstanceEnvironment(instance)} bash {RemoteUpdateScript} {RemotePackage}", cancel).ConfigureAwait(false);

                    if (exitCode != 0) failed.Add(instance.Name);
                }
            }
            finally
            {
                Run(ssh, $"rm -f {RemoteUpdateScript} {RemotePackage}");
            }

            if (failed.Count > 0)
            {
                throw new InvalidOperationException("Update failed for: " + string.Join(", ", failed) + " — see the lines above");
            }
        }

        // Deletes the terminal's OsEngine log files except today's (those are still being written) and trims the
        // systemd journal to the last 7 days. Returns a short report.
        public async Task<string> CleanLogsAsync(VpsInstance instance, CancellationToken cancel)
        {
            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);

            string log = instance.DataRoot + "/Engine/Log";
            string script =
                $"L='{log}'\n" +
                "before=$(du -sk \"$L\" 2>/dev/null | cut -f1)\n" +
                "count=$(find \"$L\" -type f ! -newermt \"$(date +%Y-%m-%d)\" 2>/dev/null | wc -l)\n" +
                "find \"$L\" -type f ! -newermt \"$(date +%Y-%m-%d)\" -delete 2>/dev/null\n" +
                "after=$(du -sk \"$L\" 2>/dev/null | cut -f1)\n" +
                "jb=$(journalctl --disk-usage | grep -o '[0-9.]*[KMG]' | head -1)\n" +
                "journalctl --vacuum-time=7d >/dev/null 2>&1\n" +
                "ja=$(journalctl --disk-usage | grep -o '[0-9.]*[KMG]' | head -1)\n" +
                "echo \"OsEngine logs: $count files deleted, $((before/1024)) MB -> $((after/1024)) MB; systemd journal: $jb -> $ja\"\n";

            using SshCommand command = ssh.RunCommand("bash -c " + ShellQuote(script));
            return command.Result.Trim();
        }

        // ---- updates of the VPS itself: Ubuntu packages, kernel, reboot (osengine-sysupdate on the server) ----

        public const string SystemUpdateFileName = "osengine-sysupdate.sh";
        private const string RemoteSystemUpdate = "/tmp/osengine-sysupdate.sh";
        private const string SystemUpdateTool = "/usr/local/sbin/osengine-sysupdate";

        // Uploads osengine-sysupdate and runs its "install": the tool itself, the boot queue (after a boot the terminals start one by
        // one, not all at once: together they exceed the Binance request limit of the IP) and the needrestart exception. Restarts nothing.
        private async Task InstallSystemUpdateToolAsync(SftpClient sftp, SshClient ssh, CancellationToken cancel)
        {
            string path = LocalPath(SystemUpdateFileName);
            if (!File.Exists(path)) throw new FileNotFoundException("System update script not found", path);

            string text = File.ReadAllText(path).Replace("\r\n", "\n");
            await UploadAsync(sftp, new MemoryStream(Encoding.UTF8.GetBytes(text)), RemoteSystemUpdate, "system update tool", cancel).ConfigureAwait(false);
            int exitCode = await RunStreamingAsync(ssh, $"bash {RemoteSystemUpdate} install; rc=$?; rm -f {RemoteSystemUpdate}; exit $rc", cancel).ConfigureAwait(false);
            if (exitCode != 0) throw new InvalidOperationException($"The system update tool was not installed (exit code {exitCode})");
        }

        // The same as a side step of a deploy or a build update: a failure is only written to the log
        private async Task TryInstallSystemUpdateToolAsync(SftpClient sftp, SshClient ssh, CancellationToken cancel)
        {
            try
            {
                await InstallSystemUpdateToolAsync(sftp, ssh, cancel).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log("The system update tool was not installed: " + ex.Message);
            }
        }

        // Installs / refreshes the tool and reads what is waiting on the server. Changes no Ubuntu package.
        public async Task<VpsSystemState> CheckSystemAsync(CancellationToken cancel)
        {
            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);
            using SftpClient sftp = new SftpClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(sftp, _log, cancel).ConfigureAwait(false);

            await InstallSystemUpdateToolAsync(sftp, ssh, cancel).ConfigureAwait(false);

            List<string> lines = new List<string>();
            int exitCode = await RunStreamingAsync(ssh, SystemUpdateTool + " check", cancel, lines.Add).ConfigureAwait(false);
            VpsSystemState state = VpsSystemState.Parse(lines);

            if (exitCode != 0 || state == null)
            {
                throw new InvalidOperationException($"The server could not be checked (exit code {exitCode}) — see the lines above");
            }

            return state;
        }

        // Installs the waiting packages. Works on the server as a unit of its own: a lost connection does not interrupt it.
        public async Task ApplySystemUpdatesAsync(CancellationToken cancel)
        {
            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            ssh.KeepAliveInterval = TimeSpan.FromSeconds(30);
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);

            int exitCode = await RunStreamingAsync(ssh, SystemUpdateTool + " apply", cancel).ConfigureAwait(false);

            if (exitCode != 0)
            {
                throw new InvalidOperationException($"System update: exit code {exitCode} — see the lines above");
            }
        }

        // Planned reboot of the whole VPS: the server checks that it will boot, waits for the beginning of a candle, stops the
        // terminals and reboots; after the boot the terminals start one by one and the server compares them with the state before.
        // Returns when that check is finished (10-30 minutes in all) and throws if something is not as before.
        public async Task RebootAsync(CancellationToken cancel)
        {
            using (SshClient ssh = new SshClient(_credentials.CreateConnectionInfo()))
            {
                ssh.KeepAliveInterval = TimeSpan.FromSeconds(30);
                await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);

                using (SftpClient sftp = new SftpClient(_credentials.CreateConnectionInfo()))
                {
                    await _credentials.ConnectAsync(sftp, _log, cancel).ConfigureAwait(false);
                    await InstallSystemUpdateToolAsync(sftp, ssh, cancel).ConfigureAwait(false);
                }

                List<string> lines = new List<string>();

                try
                {
                    await RunStreamingAsync(ssh, SystemUpdateTool + " reboot", cancel, lines.Add).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // the reboot closes the connection
                }

                string fail;
                lock (lines) fail = lines.FirstOrDefault(l => l.StartsWith("FAIL", StringComparison.Ordinal));
                if (fail != null) throw new InvalidOperationException("The VPS was not rebooted: " + fail.Substring(4).Trim());
            }

            _log("Waiting for the server and for the check of the terminals after the boot...");
            await WaitForRebootResultAsync(cancel).ConfigureAwait(false);
        }

        private async Task WaitForRebootResultAsync(CancellationToken cancel)
        {
            // up to 15 min before the reboot (if the connection was lost while waiting for the candle) + 25 min of the check
            DateTime deadline = DateTime.UtcNow.AddMinutes(45);
            HashSet<string> shown = new HashSet<string>();

            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), cancel).ConfigureAwait(false);
                string status;

                try
                {
                    using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
                    await _credentials.ConnectAsync(ssh, _ => { }, cancel).ConfigureAwait(false);
                    using SshCommand command = ssh.RunCommand(SystemUpdateTool + " status");
                    status = command.Result;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // still rebooting
                    continue;
                }

                string[] all = status.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToArray();
                bool back = all.Any(l => l.StartsWith("OK the server is back", StringComparison.Ordinal));
                if (!back) continue;

                foreach (string line in all.SkipWhile(l => !l.StartsWith("OK the server is back", StringComparison.Ordinal)))
                {
                    if (shown.Add(line)) _log("  " + line);
                }

                if (all.Contains("RUNNING")) continue;

                if (all.Any(l => l.StartsWith("FAIL", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("The VPS is back, but not everything is as before the reboot — see the lines above");
                }

                return;
            }

            throw new InvalidOperationException("No result of the check after the reboot in 45 minutes — press \"System updates...\" to see the state of the server");
        }

        // Local folder for data backups: VpsBackups\<host>\<terminal> next to OsEngine.exe.
        public static string BackupFolder(string host, string instanceName) =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VpsBackups", host.Replace(':', '_'), instanceName);

        public const int BackupsToKeep = 14;

        // Packs the terminal's data (robots, bots, settings, journals, Custom scripts) and its MCP key — without the
        // log files — on the server and downloads the archive to this computer. The terminal keeps running: the
        // archive is a live snapshot (files changed while being read are taken as they were at that moment).
        // Returns the local file. Keeps the newest BackupsToKeep archives of the terminal.
        public async Task<string> BackupAsync(VpsInstance instance, CancellationToken cancel)
        {
            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);
            using SftpClient sftp = new SftpClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(sftp, _log, cancel).ConfigureAwait(false);

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string remote = $"/tmp/osengine-backup-{instance.Name}-{stamp}.tgz";

            try
            {
                // tar exit code 1 = "some files changed while being read" — fine for a live snapshot
                string script =
                    $"cd '{instance.BaseFolder}' && " +
                    $"tar czf '{remote}' --warning=no-file-changed --exclude='data/Engine/Log' data $( [ -f mcp.key ] && echo mcp.key ); " +
                    "rc=$?; [ $rc -le 1 ] || exit $rc";

                using (SshCommand command = ssh.RunCommand(script))
                {
                    if (!(command.ExitStatus is int status) || status != 0)
                    {
                        throw new InvalidOperationException("Could not pack the data on the server: " + command.Error.Trim());
                    }
                }

                string folder = BackupFolder(_credentials.Host, instance.Name);
                Directory.CreateDirectory(folder);
                string local = Path.Combine(folder, $"{instance.Name}-{stamp}.tgz");

                await Task.Run(() =>
                {
                    using FileStream output = File.Create(local);
                    sftp.DownloadFile(remote, output);
                }, cancel).ConfigureAwait(false);

                foreach (FileInfo old in new DirectoryInfo(folder).GetFiles("*.tgz")
                             .OrderByDescending(f => f.LastWriteTimeUtc).Skip(BackupsToKeep))
                {
                    old.Delete();
                }

                return local;
            }
            finally
            {
                Run(ssh, $"rm -f '{remote}'");
            }
        }

        // Replaces the terminal's data with a backup archive (from this terminal or another one — e.g. to move
        // robots to a new VPS). The current data is not deleted: it is kept as data.before-restore-<time>.
        // The terminal is stopped for the swap and started again; its MCP key comes from the archive.
        public async Task RestoreAsync(VpsInstance instance, string localArchive, CancellationToken cancel)
        {
            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);
            using SftpClient sftp = new SftpClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(sftp, _log, cancel).ConfigureAwait(false);

            string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");
            string remote = $"/tmp/osengine-restore-{stamp}.tgz";

            try
            {
                using (FileStream source = File.OpenRead(localArchive))
                {
                    await UploadAsync(sftp, source, remote, "backup archive", cancel).ConfigureAwait(false);
                }

                string b = instance.BaseFolder;
                string script =
                    "set -e\n" +
                    $"tar tzf '{remote}' | grep -q '^data/' || {{ echo 'FAIL not an OsEngine data backup (no data/ folder inside)'; exit 1; }}\n" +
                    $"systemctl stop {instance.Service}\n" +
                    $"mv '{b}/data' '{b}/data.before-restore-{stamp}'\n" +
                    // any failure from here on: put the previous data back and start the terminal again
                    $"trap \"rm -rf '{b}/data'; mv '{b}/data.before-restore-{stamp}' '{b}/data'; systemctl start {instance.Service}; " +
                    "echo 'FAIL restore failed — the previous data was put back'\" ERR\n" +
                    $"[ -f '{b}/mcp.key' ] && cp '{b}/mcp.key' '{b}/mcp.key.before-restore-{stamp}'\n" +
                    $"tar xzf '{remote}' -C '{b}'\n" +
                    $"mkdir -p '{b}/data/Engine/Log'\n" +
                    $"chown -R osengine:osengine '{b}/data' && [ -f '{b}/mcp.key' ] && chown osengine:osengine '{b}/mcp.key' && chmod 600 '{b}/mcp.key'\n" +
                    $"systemctl start {instance.Service}\n" +
                    $"echo \"OK data restored; previous data kept as {b}/data.before-restore-{stamp}\"\n";

                int exitCode = await RunStreamingAsync(ssh, "bash -c " + ShellQuote(script), cancel).ConfigureAwait(false);

                if (exitCode != 0)
                {
                    throw new InvalidOperationException($"Restore failed (exit code {exitCode}) — see the lines above");
                }
            }
            finally
            {
                Run(ssh, $"rm -f '{remote}'");
            }
        }

        private static string InstanceEnvironment(VpsInstance instance) =>
            $"OSENGINE_BASE={instance.BaseFolder} OSENGINE_SERVICE={instance.Service} OSENGINE_MCP_PORT={instance.Port}";

        private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        // Creates a key pair for this computer on the server, authorizes its public half for the login user
        // and returns the private half. The client keeps it (DPAPI-encrypted) and logs in with it from then on,
        // so the root password is needed only once per computer. The comment names the computer, so the key
        // can be found and revoked in ~/.ssh/authorized_keys later.
        public async Task<(string PrivateKey, string Comment)> RegisterThisComputerAsync(CancellationToken cancel)
        {
            string machine = new string(Environment.MachineName.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
            string comment = $"osengine-client-{machine}-{DateTime.UtcNow:yyyyMMdd}";

            using SshClient ssh = new SshClient(_credentials.CreateConnectionInfo());
            await _credentials.ConnectAsync(ssh, _log, cancel).ConfigureAwait(false);

            string script =
                "set -e\n" +
                "d=$(mktemp -d)\n" +
                $"ssh-keygen -q -t ed25519 -N '' -C '{comment}' -f \"$d/k\" >/dev/null\n" +
                "mkdir -p ~/.ssh && chmod 700 ~/.ssh\n" +
                "touch ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys\n" +
                "cat \"$d/k.pub\" >> ~/.ssh/authorized_keys\n" +
                "cat \"$d/k\"\n" +
                "rm -rf \"$d\"\n";

            using SshCommand command = ssh.RunCommand(script);

            if (!(command.ExitStatus is int status) || status != 0 || !command.Result.Contains("PRIVATE KEY"))
            {
                throw new InvalidOperationException("Could not create an SSH key on the server: " + command.Error.Trim());
            }

            string privateKey = command.Result;

            // make sure the new key really opens the server before relying on it
            VpsSshCredentials keyOnly = VpsSshCredentials.Create(_credentials.HostId, _credentials.User, null, privateKey, null, _log);
            using (SshClient check = new SshClient(keyOnly.CreateConnectionInfo()))
            {
                await keyOnly.ConnectAsync(check, _log, cancel).ConfigureAwait(false);
            }

            _log($"SSH key of this computer registered on the server ({comment})");
            return (privateKey, comment);
        }

        private async Task UploadAsync(SftpClient sftp, Stream source, string remotePath, string what, CancellationToken cancel)
        {
            long total = source.CanSeek ? source.Length : 0;
            int lastTenth = -1;

            Progress<UploadFileProgressReport> progress = new Progress<UploadFileProgressReport>(report =>
            {
                if (total <= 0) return;
                int tenth = (int)((long)report.TotalBytesUploaded * 10 / total);
                if (tenth > lastTenth && tenth < 10)
                {
                    lastTenth = tenth;
                    _log($"Uploading {what}: {tenth * 10} %");
                }
            });

            await sftp.UploadFileAsync(source, remotePath, true, progress, cancel).ConfigureAwait(false);
            _log($"Uploaded {what}" + (total > 0 ? $" ({total / 1024 / 1024.0:0.#} MB)" : ""));
        }

        // Runs a command and passes every output line to the log as it arrives.
        private async Task<int> RunStreamingAsync(SshClient ssh, string commandText, CancellationToken cancel, Action<string> onLine = null)
        {
            using SshCommand command = ssh.CreateCommand(commandText + " 2>&1");
            Task execution = command.ExecuteAsync(cancel);

            using StreamReader reader = new StreamReader(command.OutputStream, Encoding.UTF8);
            Task reading = Task.Run(async () =>
            {
                string line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    if (line.Length == 0) continue;
                    _log("  " + line);

                    if (onLine != null)
                    {
                        lock (onLine.Target ?? onLine) onLine(line);
                    }
                }
            });

            await execution.ConfigureAwait(false);
            await Task.WhenAny(reading, Task.Delay(3000)).ConfigureAwait(false);

            return command.ExitStatus is int status ? status : -1;
        }

        private static int Run(SshClient ssh, string commandText)
        {
            using SshCommand command = ssh.RunCommand(commandText);
            return command.ExitStatus is int status ? status : -1;
        }

        // Custom folder -> Custom.tgz with "Custom/..." entries (unpacked into /opt/osengine/data).
        private static MemoryStream PackFolder(string folder)
        {
            MemoryStream result = new MemoryStream();

            using (GZipStream gzip = new GZipStream(result, CompressionLevel.Optimal, true))
            {
                TarFile.CreateFromDirectory(folder, gzip, true);
            }

            result.Position = 0;
            return result;
        }
    }

    // The answer of "osengine-sysupdate check": its last line "STATE key=value ..." plus the lines about packages and warnings.
    internal sealed class VpsSystemState
    {
        public int Updates { get; private set; }
        public int Security { get; private set; }
        public int Terminals { get; private set; }
        public bool RebootRequired { get; private set; }
        public bool BootQueue { get; private set; }
        public string Kernel { get; private set; }
        public string NewestKernel { get; private set; }

        // stopped terminals whose autostart is on: a reboot starts them
        public IReadOnlyList<string> StartAfterReboot { get; private set; }
        public IReadOnlyList<string> Packages { get; private set; }
        public IReadOnlyList<string> Warnings { get; private set; }

        public static VpsSystemState Parse(IReadOnlyList<string> lines)
        {
            string last = lines.LastOrDefault(l => l.StartsWith("STATE ", StringComparison.Ordinal));
            if (last == null) return null;

            Dictionary<string, string> values = last.Substring(6).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);

            string Value(string key) => values.TryGetValue(key, out string value) ? value : "";
            int Number(string key) => int.TryParse(Value(key), out int number) ? number : 0;

            return new VpsSystemState
            {
                Updates = Number("updates"),
                Security = Number("security"),
                Terminals = Number("terminals"),
                RebootRequired = Value("reboot") == "yes",
                BootQueue = Value("queue") == "yes",
                Kernel = Value("kernel"),
                NewestKernel = Value("newest"),
                StartAfterReboot = Value("startsafterreboot").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(s => s != "-").ToList(),
                Packages = lines.Where(l => l.StartsWith("  ", StringComparison.Ordinal)).Select(l => l.Trim()).ToList(),
                Warnings = lines.Where(l => l.StartsWith("WARN ", StringComparison.Ordinal)).Select(l => l.Substring(5)).ToList()
            };
        }
    }
}
