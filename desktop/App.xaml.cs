using System;
using System.Windows;
using System.Windows.Threading;

namespace Alvoxa
{
    public partial class App : Application
    {
        /// <summary>The single connection to the engine. Every button goes here.</summary>
        public static EngineClient Client { get; private set; }

        /// <summary>Held for the life of the process so a second copy of the
        /// window cannot fight this one for the engine pipe.</summary>
        private static System.Threading.Mutex _single;

        /// <summary>Project folder - the engine lives next to it.</summary>
        public static string ProjectRoot { get; private set; }

        /// <summary>Set once, so the window knows a state has ever arrived.</summary>
        public static EngineState LastState { get; set; }

        static App()
        {
            // A window that never appears gives nobody anything to read, so
            // whatever goes wrong on the way in is written to a file first.
            AppDomain.CurrentDomain.UnhandledException += OnCrash;

            var folder = AppDomain.CurrentDomain.BaseDirectory;
            var dir = new System.IO.DirectoryInfo(folder);
            while (dir != null)
            {
                var sourceEngine = System.IO.Path.Combine(
                    dir.FullName, "engine", "__main__.py");
                var packagedEngine = System.IO.Path.Combine(
                    dir.FullName, "AlvoxaEngine.exe");
                if (System.IO.File.Exists(sourceEngine)
                    || System.IO.File.Exists(packagedEngine))
                {
                    ProjectRoot = dir.FullName;
                    break;
                }
                // Also check common subdirs
                var pkg2 = System.IO.Path.Combine(dir.FullName, "bin", "AlvoxaEngine.exe");
                if (System.IO.File.Exists(pkg2))
                {
                    ProjectRoot = dir.FullName;
                    break;
                }
                dir = dir.Parent;
            }
            // Also look in same dir as exe
            if (ProjectRoot == null)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(folder, "AlvoxaEngine.exe")))
                {
                    ProjectRoot = folder;
                }
            }
            if (ProjectRoot == null)
            {
                // running straight out of bin\Release\engine copy is absent
                ProjectRoot = folder;
            }
        }

        public App()
        {
            DispatcherUnhandledException += OnUnhandled;
            Client = new EngineClient();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // Two copies of the window would share one engine and fight over
            // its pipe, so only the first one runs.  The OS drops the mutex
            // when this process dies, so a crash never locks the app out.
            bool first;
            _single = new System.Threading.Mutex(true, "Alvoxa.Desktop.SingleInstance", out first);
            if (!first)
            {
                Shutdown();
                return;
            }

            Note("startup: root=" + (ProjectRoot ?? "(none)"));
            // The remembered theme has to be applied before the first window
            // is built, or it would flash the wrong colours on the way in.
            UiSettings.Load();
            Theme.Apply(UiSettings.Get(UiSettings.ThemeKey, Theme.Night));
            Note("theme=" + Theme.Current);
            base.OnStartup(e);
            Note("base startup done");

            // The window is built here rather than from StartupUri, so a
            // second copy exits before it wastes time building one.
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        /// <summary>
        /// A restarted engine needs a fresh client - the old one has given up
        /// on its pipe and will not answer.
        /// </summary>
        public static void NewClient()
        {
            var previous = Client;
            Client = new EngineClient();
            if (previous != null)
            {
                try
                {
                    previous.Dispose();
                }
                catch
                {
                    // already gone
                }
            }
        }

        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // Anything that escapes a click becomes a toast in the corner and a
            // line in crash.log. The window stays up: one bad command should
            // never take the whole app with it.
            e.Handled = true;
            Log(e.Exception);

            var detail = e.Exception == null
                ? "Something went wrong."
                : e.Exception.Message;
            var where = UiSettings.FilePath.Replace("ui.json", "crash.log");

            if (Ui.Shell != null)
            {
                Ui.Tell(detail + "  (details: crash.log)", true);
                return;
            }

            try
            {
                MessageBox.Show(
                    "Something went wrong in the interface:\n\n" + detail +
                    "\n\nDetails: " + where,
                    "Alvoxa",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch
            {
                // nothing left to do if even the message box fails
            }
        }

        private static void OnCrash(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception;
            Log(exception ?? new Exception(Convert.ToString(e.ExceptionObject)));
        }

        /// <summary>Append a failure to crash.log, without ever throwing.</summary>
        public static void Log(Exception error)
        {
            if (error == null)
            {
                return;
            }
            Write("crash.log",
                  Environment.NewLine + "=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                  " ===" + Environment.NewLine + error + Environment.NewLine);
        }

        /// <summary>A breadcrumb in app.log, so startup can be followed
        /// when the window never shows up.</summary>
        public static void Note(string text)
        {
            Write("app.log", DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text + Environment.NewLine);
        }

        private static void Write(string name, string text)
        {
            try
            {
                var path = UiSettings.FilePath.Replace("ui.json", name);
                var folder = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                {
                    System.IO.Directory.CreateDirectory(folder);
                }
                System.IO.File.AppendAllText(path, text);
            }
            catch
            {
                // logging must never be the thing that stops the app
            }
        }
    }
}
