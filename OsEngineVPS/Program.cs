using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OsEngine.Alerts;
using OsEngine.Language;

namespace OsEngineVPS
{
    /// <summary>
    /// OsEngineVPS: the VPS connection and administration window as a program of its own. It runs OsEngine.App (its
    /// resources hold the themes, window styles and their handlers) with the VPS window as the main window instead
    /// of OsEngine's MainWindow: no local engine, no MCP host, no connectors are started here.
    /// </summary>
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            // OsEngine keeps its settings in Engine\ next to the program
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
            Directory.CreateDirectory("Engine");

            if (!CheckOtherInstances())
            {
                return;
            }

            // SSH.NET leaves an internal task with the error when the connection drops in the middle of a command;
            // our call has handled it already and the tunnel reconnects — do not let it crash the program
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                if (e.Exception != null && e.Exception.InnerExceptions.Count > 0
                    && e.Exception.InnerExceptions.All(ex => ex is Renci.SshNet.Common.SshException))
                {
                    e.SetObserved();
                }
            };

            OsEngine.App app = new OsEngine.App();
            app.InitializeComponent();
            // the main window of this program instead of OsEngine's MainWindow
            app.StartupUri = new Uri("pack://application:,,,/OsEngineVPS;component/MainUi.xaml");

            // What OsEngine's MainWindow sets on start. Done here, not in app.Startup: OsEngine.App.OnStartup does not
            // call the base method, so the Startup event never fires.
            Thread.CurrentThread.CurrentCulture = OsLocalization.CurCulture;

            // OsEngine's background loops (the chart painter and ~50 others) run only while this flag is up —
            // without it the charts stayed empty
            OsEngine.MainWindow.ProccesIsWorked = true;
            OsEngine.MainWindow.DebuggerIsWork = System.Diagnostics.Debugger.IsAttached;

            // alerts raised by the remote terminals are shown in the usual alert window
            AlertMessageManager.TextBoxFromStaThread = new System.Windows.Controls.TextBox();

            // OsEngine.App shuts down only explicitly (ShutdownMode.OnExplicitShutdown): if the main window is gone without
            // Shutdown (it failed to open, an error closed it) the process stayed in the background without a window and
            // kept its SSH tunnels. The watchdog ends it.
            StartNoWindowWatchdog(app);

            try
            {
                app.Run();
            }
            finally
            {
                // foreground threads of OsEngine and SSH.NET must not keep a closed program alive
                Environment.Exit(0);
            }
        }

        // Ends the program when it has had no visible window for about a minute (checked every 20 s, the first check
        // after 60 s so the start is not cut short). The main window of OsEngineVPS is never hidden while it works.
        private static void StartNoWindowWatchdog(Application app)
        {
            int missed = 0;
            DateTime started = DateTime.UtcNow;

            System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromSeconds(20), System.Windows.Threading.DispatcherPriority.Background, (s, e) =>
                {
                    if (DateTime.UtcNow - started < TimeSpan.FromSeconds(60)) return;

                    bool visible = app.Windows.Cast<Window>().Any(w => w.IsVisible);
                    missed = visible ? 0 : missed + 1;

                    if (missed >= 3)
                    {
                        try
                        {
                            File.AppendAllText(Path.Combine("Engine", "OsEngineVPS-exit.log"),
                                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} no visible window for a minute, the program ends{Environment.NewLine}");
                        }
                        catch
                        {
                            // the log is only for the record
                        }

                        Environment.Exit(1);
                    }
                }, app.Dispatcher);

            timer.Start();
        }

        // Another OsEngineVPS of this user: two copies would hold two sets of SSH tunnels and MCP connections to the same VPS.
        // A copy with a window: say where it runs and do not start. A copy without a window (hung): offer to end it.
        // Returns false when this start should stop.
        private static bool CheckOtherInstances()
        {
            try
            {
                Process self = Process.GetCurrentProcess();
                Process[] others = Process.GetProcessesByName(self.ProcessName)
                    .Where(p => p.Id != self.Id && p.SessionId == self.SessionId).ToArray();

                foreach (Process other in others)
                {
                    string path = PathOf(other);

                    if (other.MainWindowHandle != IntPtr.Zero)
                    {
                        MessageBox.Show($"OsEngineVPS is already running (PID {other.Id}):\n{path}\n\n"
                            + "A second copy would open its own SSH tunnels to the same VPS. Use the running window.",
                            "OsEngineVPS", MessageBoxButton.OK, MessageBoxImage.Information);
                        return false;
                    }

                    MessageBoxResult answer = MessageBox.Show($"A copy of OsEngineVPS is running WITHOUT a window (PID {other.Id}, started "
                        + $"{StartOf(other)}):\n{path}\n\nIt is most likely hung and may still hold SSH tunnels. End it and start?",
                        "OsEngineVPS", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                    if (answer != MessageBoxResult.Yes)
                    {
                        return false;
                    }

                    other.Kill();
                    other.WaitForExit(10000);
                }
            }
            catch (Exception ex)
            {
                // the check must not prevent the start
                Debug.WriteLine("OsEngineVPS instance check: " + ex.Message);
            }

            return true;
        }

        private static string PathOf(Process process)
        {
            try { return process.MainModule?.FileName ?? "?"; } catch { return "?"; }
        }

        private static string StartOf(Process process)
        {
            try { return process.StartTime.ToString("dd.MM.yyyy HH:mm"); } catch { return "?"; }
        }
    }
}
