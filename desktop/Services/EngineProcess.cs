using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Alvoxa
{
    /// <summary>
    /// Owns the python process: finding a python that can run the engine,
    /// starting it, and noticing when it goes away.
    ///
    /// The engine is started with PYTHONIOENCODING=utf-8 (the .bat files do
    /// the same) so both ends agree on bytes; we read and write UTF-8
    /// ourselves rather than trusting the console code page, which in a
    /// windowed process is whatever the OEM happens to be.
    /// </summary>
    public sealed class EngineProcess : IDisposable
    {
        /// <summary>Raised for every line the engine writes to stderr.</summary>
        public event Action<string> Line;

        /// <summary>Raised once, when the process we are holding exits.</summary>
        public event Action Stopped;

        private readonly UTF8Encoding _utf8 = new UTF8Encoding(false);
        private readonly StringBuilder _startupText = new StringBuilder();
        private readonly object _gate = new object();

        private Process _process;
        private bool _closing;
        private bool _owned;

        public string StartupError { get; private set; }

        public Process Process
        {
            get { lock (_gate) { return _process; } }
        }

        public bool IsRunning
        {
            get
            {
                lock (_gate)
                {
                    try
                    {
                        return _process != null && !_process.HasExited;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }
        }

        /// <summary>
        /// Try every python we can think of until one stays alive.
        /// Returns false and fills <see cref="StartupError"/> if none does.
        /// </summary>
        public bool Start(string workingDirectory)
        {
            var bundledEngine = Path.Combine(workingDirectory, "AlvoxaEngine.exe");
            var candidates = new[]
            {
                new[] { File.Exists(bundledEngine) ? bundledEngine : "", "" },
                new[] { "py", "-3.13 -m engine" },
                new[] { "py", "-m engine" },
                new[] { "python", "-m engine" }
            };

            var last = "no python was found on this machine";
            foreach (var candidate in candidates)
            {
                if (candidate[0].Length == 0)
                {
                    continue;
                }

                Process probe = null;
                var adopted = false;
                try
                {
                    _startupText.Length = 0;
                    probe = Build(candidate[0], candidate[1], workingDirectory);
                    probe.Start();
                    probe.BeginErrorReadLine();

                    if (!probe.WaitForExit(1600))
                    {
                        // still running a moment and a half later: this is it
                        lock (_gate)
                        {
                            _process = probe;
                            _owned = true;
                        }
                        adopted = true;
                        return true;
                    }

                    // it died straight away - collect what it had to say
                    probe.WaitForExit();
                    last = _startupText.ToString().Trim();
                    if (last.Length == 0)
                    {
                        last = candidate[0] + " " + candidate[1] + " exited immediately";
                    }
                }
                catch (Exception ex)
                {
                    last = ex.Message;
                }
                finally
                {
                    // The one we kept is still in use, and closing it here
                    // would take the engine's pipes with it - only throw away
                    // the candidates that did not work.
                    if (probe != null && !adopted)
                    {
                        try
                        {
                            probe.Dispose();
                        }
                        catch
                        {
                            // nothing to release that matters
                        }
                    }
                }
            }

            StartupError = last;
            return false;
        }

        private Process Build(string fileName, string arguments, string workingDirectory)
        {
            var info = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = _utf8,
                StandardErrorEncoding = _utf8
            };

            info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            info.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
            info.EnvironmentVariables["ALVOXA_UI"] = "1";
            info.EnvironmentVariables["ALVOXA_APP_DIR"] = workingDirectory;
            if (File.Exists(Path.Combine(workingDirectory, "AlvoxaEngine.exe")))
            {
                var dataDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Alvoxa");
                Directory.CreateDirectory(dataDirectory);
                info.EnvironmentVariables["ALVOXA_DATA_DIR"] = dataDirectory;
            }

            var proc = new Process { StartInfo = info, EnableRaisingEvents = true };
            proc.ErrorDataReceived += OnStderr;
            proc.Exited += OnExited;
            return proc;
        }

        private void OnStderr(object sender, DataReceivedEventArgs args)
        {
            var text = args.Data;
            if (text == null)
            {
                return;
            }
            lock (_startupText)
            {
                if (_startupText.Length < 8000)
                {
                    _startupText.AppendLine(text);
                }
            }
            var handler = Line;
            if (handler != null)
            {
                handler(text);
            }
        }

        private void OnExited(object sender, EventArgs args)
        {
            bool owned;
            lock (_gate)
            {
                owned = _owned && ReferenceEquals(_process, sender);
            }
            if (owned && !_closing)
            {
                var handler = Stopped;
                if (handler != null)
                {
                    handler();
                }
            }
        }

        /// <summary>Ask politely, then insist.</summary>
        public void Stop(int graceMilliseconds)
        {
            Process proc;
            lock (_gate)
            {
                _closing = true;
                proc = _process;
            }
            if (proc == null)
            {
                return;
            }
            try
            {
                if (!proc.HasExited)
                {
                    if (!proc.WaitForExit(graceMilliseconds))
                    {
                        proc.Kill();
                        proc.WaitForExit(3000);
                    }
                }
            }
            catch
            {
                try
                {
                    proc.Kill();
                }
                catch
                {
                    // already gone
                }
            }
        }

        public void Dispose()
        {
            Stop(1500);
            lock (_gate)
            {
                _owned = false;
            }
        }
    }
}
