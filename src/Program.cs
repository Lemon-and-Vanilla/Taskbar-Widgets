// Entry point: one instance at a time, crash-proofing, restart / quit.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace TaskbarWidgets
{
    public static class Program
    {
        static Mutex mutex;
        static bool ownsMutex;
        static Host host;

        [STAThread]
        public static int Main(string[] args)
        {
            string dir = Host.AppDir;
            bool selfTest = args.Contains("--selftest"), snapshot = args.Contains("--snapshot");
            bool setup = args.Length == 0 && Installer.IsSetup(Assembly.GetExecutingAssembly().Location);
            // setup runs from Downloads: keep its log out of there
            Log.Init(setup ? Path.Combine(Path.GetTempPath(), "TaskbarWidgets-setup.log") : Path.Combine(dir, selfTest || snapshot ? "selftest.log" : "widget.log"));
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Log.Error("unhandled (fatal)", e.ExceptionObject as Exception);
            };
            TaskScheduler.UnobservedTaskException += delegate(object s, UnobservedTaskExceptionEventArgs e)
            {
                Log.Error("background task", e.Exception);
                e.SetObserved();
            };
            Http.Init();

            // tests only: "--culture de-DE" runs them as a PC with another number format (comma decimals), to catch text that depends on it
            int ci = Array.IndexOf(args, "--culture");
            if ((selfTest || snapshot) && ci >= 0 && ci + 1 < args.Length)
            {
                try
                {
                    var culture = System.Globalization.CultureInfo.GetCultureInfo(args[ci + 1]);
                    System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
                    System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
                    System.Threading.Thread.CurrentThread.CurrentCulture = culture;
                    System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
                }
                catch { }
            }
            if (selfTest)
            {
                Func<string, string[]> names = flag => { int i = Array.IndexOf(args, flag); return i >= 0 && i + 1 < args.Length ? args[i + 1].Split(',') : null; };
                return SelfTest.RunTests(dir, names("--only"), names("--except"));
            }
            if (snapshot) return SelfTest.RunSnapshot(dir, args.Contains("--live"));

            // TaskbarWidgets-Setup.exe, the download for friends: install, don't run
            if (setup) return Installer.Run();

            // started by an app that may end its whole process group when it closes (e.g. the Claude app
            // updating): run as an independent copy instead
            if (Detach.MoveOutIfNeeded(args)) return 0;

            // the update this copy came from crashed on its last start: go back to the version before it
            if (Updater.GoBackIfBroken(Assembly.GetExecutingAssembly().Location)) return 0;

            try
            {
                mutex = new Mutex(false, "TaskbarWidgets.SingleInstance.7c1f2a");
                bool replacing = args.Contains("--restarted") || args.Contains("--detached") || Detach.JustRelaunchedByExplorer;
                try { ownsMutex = mutex.WaitOne(replacing ? 10000 : 0); }
                catch (AbandonedMutexException) { ownsMutex = true; }   // the previous copy was killed
            }
            catch (Exception e) { Log.Error("single-instance check", e); ownsMutex = true; }
            if (!ownsMutex)
            {
                Log.Write("already running: this copy is exiting");
                return 0;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Lumen.StyleToolTips(app.Resources);
            app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                Log.Error("ui", e.Exception);
                e.Handled = true;   // one bad callback must not take the bar down
            };
            // .NET remembers the PC's time zone: a laptop that changes zone (travel, automatic time zone) would show
            // the old one in clocks and countdowns until a restart
            Microsoft.Win32.SystemEvents.TimeChanged += delegate { TimeZoneInfo.ClearCachedData(); };
            try
            {
                Startup.MigrateLegacy();
                Startup.FixPath();
                StartMenu.Ensure(StartMenu.DefaultFolder, System.Reflection.Assembly.GetExecutingAssembly().Location);
                var config = new Config(Path.Combine(dir, "config.json"));
                if (config.Migrated)
                {
                    Log.Write("this PC (" + config.Machine + ") uses the profile \"" + config.Profile + "\"");
                    config.Save();
                }
                // config.json was unreadable when this started (OneDrive busy at boot) and is fine now: start again to load it
                config.ReadableAgain += delegate { app.Dispatcher.BeginInvoke(new Action(Restart)); };
                host = new Host(config, false);
                host.Verbose = args.Contains("--verbose");
                Updater.StartChecking();
                host.Start();
            }
            catch (Exception e)
            {
                Log.Error("startup", e);
                ReleaseMutex();
                Updater.GoBack(Assembly.GetExecutingAssembly().Location);   // only acts just after an update
                return 1;
            }
            // signing out or shutting down: save now (a drag's save may still be waiting half a second)
            app.SessionEnding += delegate { try { if (host != null) host.Config.SaveFinal(); } catch { } };
            int code = app.Run();
            ReleaseMutex();
            return code;
        }

        static void ReleaseMutex()
        {
            if (mutex != null && ownsMutex)
            {
                ownsMutex = false;
                try { mutex.ReleaseMutex(); } catch { }
            }
        }

        public static void Quit()
        {
            Log.Write("quit");
            if (host != null) host.Shutdown();
            if (Application.Current != null) Application.Current.Shutdown();
        }

        /// <summary>Start a fresh copy, then exit. The new copy waits for this one to let go.</summary>
        public static void Restart()
        {
            Log.Write("restart");
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Assembly.GetExecutingAssembly().Location,
                    Arguments = "--restarted",
                    WorkingDirectory = Host.AppDir,
                    UseShellExecute = false
                });
            }
            catch (Exception e)
            {
                Log.Error("restart (still running the current copy)", e);
                return;
            }
            if (host != null) host.Shutdown();
            ReleaseMutex();
            if (Application.Current != null) Application.Current.Shutdown();
        }
    }
}
