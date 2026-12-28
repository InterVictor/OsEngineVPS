// The SSH key of this computer as a normal OpenSSH key file, so that the same login works outside the program
// (ssh, scp, deploy.ps1 and the other scripts of the repository): ~\.ssh\osengine_vps_<host> plus a "Host osengine-v<id>"
// block in ~\.ssh\config. The program itself keeps using the DPAPI-encrypted copy in its settings; the file is a derived copy
// that is recreated whenever it is missing. The name follows the server address, not the profile name (the user may rename it).
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace OsEngine.OsTrader.Gui.RobotsVps
{
    internal static class VpsSshKeyFile
    {
        private static readonly object Locker = new object();

        /// <summary>~\.ssh\osengine_vps_&lt;host&gt; (the port is added only when it is not 22)</summary>
        public static string PathFor(string host, int port) =>
            Path.Combine(SshFolder(), "osengine_vps_" + Safe(host) + (port == 22 ? "" : "_" + port));

        public static string AliasFor(string profileId) => "osengine-" + VpsProfiles.Slug(profileId);

        /// <summary>
        /// Writes the key file (if it is missing or differs) and the ssh config block of this VPS. Never throws:
        /// a failure only means the outside tools have no key file yet; it returns the problem text or null.
        /// </summary>
        public static string Ensure(string profileId, VpsSshCredentials credentials, string privateKey)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(privateKey) || credentials == null) return null;

                string keyText = privateKey.Replace("\r\n", "\n").Trim('\n', '\r', ' ') + "\n";
                string path = PathFor(credentials.Host, credentials.Port);

                lock (Locker)
                {
                    Directory.CreateDirectory(SshFolder());

                    // the file may be used by an open ssh: rewrite only when the content is different
                    if (!File.Exists(path) || File.ReadAllText(path) != keyText)
                    {
                        if (File.Exists(path)) File.Delete(path);
                        File.WriteAllText(path, keyText, new UTF8Encoding(false));
                        RestrictToCurrentUser(path);
                    }

                    UpdateConfig(profileId, credentials, path);
                }

                return null;
            }
            catch (Exception ex)
            {
                return "SSH key file for ssh/scp was not written: " + ex.Message;
            }
        }

        /// <summary>removes the config block (not the key file) — when the VPS is removed from this computer</summary>
        public static void RemoveConfig(string profileId)
        {
            try
            {
                lock (Locker) { WriteConfig(profileId, null); }
            }
            catch { /* the block is harmless */ }
        }

        private static string SshFolder() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");

        private static string Safe(string host)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in host) sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_');
            return sb.ToString();
        }

        // OpenSSH on Windows refuses a private key that other users can read
        private static void RestrictToCurrentUser(string path)
        {
            string user = Environment.UserDomainName + "\\" + Environment.UserName;

            ProcessStartInfo info = new ProcessStartInfo("icacls.exe", $"\"{path}\" /inheritance:r /grant:r \"{user}:F\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using Process process = Process.Start(info);
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit(10000);
            if (process.ExitCode != 0) throw new InvalidOperationException("icacls failed for " + path);
        }

        private static void UpdateConfig(string profileId, VpsSshCredentials credentials, string keyPath)
        {
            string block =
                BeginMarker(profileId) + "\n" +
                $"Host {AliasFor(profileId)}\n" +
                $"    HostName {credentials.Host}\n" +
                $"    Port {credentials.Port}\n" +
                $"    User {credentials.User}\n" +
                $"    IdentityFile \"{keyPath.Replace('\\', '/')}\"\n" +
                "    IdentitiesOnly yes\n" +
                "    StrictHostKeyChecking accept-new\n" +
                EndMarker(profileId) + "\n";

            WriteConfig(profileId, block);
        }

        // replaces the block of this VPS in ~\.ssh\config (or removes it when block is null); other lines stay untouched
        private static void WriteConfig(string profileId, string block)
        {
            string file = Path.Combine(SshFolder(), "config");
            string text = File.Exists(file) ? File.ReadAllText(file).Replace("\r\n", "\n") : "";

            string begin = BeginMarker(profileId);
            string end = EndMarker(profileId);
            int from = text.IndexOf(begin, StringComparison.Ordinal);
            int to = from >= 0 ? text.IndexOf(end, from, StringComparison.Ordinal) : -1;

            if (from >= 0 && to >= 0)
            {
                int after = to + end.Length;
                if (after < text.Length && text[after] == '\n') after++;
                text = text.Substring(0, from) + (block ?? "") + text.Substring(after);
            }
            else if (block != null)
            {
                if (text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal)) text += "\n";
                text += (text.Length > 0 ? "\n" : "") + block;
            }
            else
            {
                return;
            }

            if (File.Exists(file) && File.ReadAllText(file).Replace("\r\n", "\n") == text) return;

            Directory.CreateDirectory(SshFolder());
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }

        private static string BeginMarker(string profileId) => "# >>> OsEngineVPS " + profileId + " (managed by the program, do not edit)";
        private static string EndMarker(string profileId) => "# <<< OsEngineVPS " + profileId;
    }
}
