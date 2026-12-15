using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Alvoxa
{
    /// <summary>
    /// Owns the engine process: preferring the bundled executable in
    /// production, using Python only from a source checkout, and noticing
    /// when the process goes away.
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
        public string ExecutablePath { get; private set; }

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
        /// Start the bundled engine, or a source-checkout Python fallback.
        /// Returns false and fills <see cref="StartupError"/> on failure.
        /// </summary>
        public bool Start(string workingDirectory)
        {
            var bundledEngine = Path.Combine(workingDirectory, "AlvoxaEngine.exe");
            var entryAsm = System.Reflection.Assembly.GetEntryAssembly();
            var exeDir = entryAsm == null ? null : Path.GetDirectoryName(entryAsm.Location);
            if (string.IsNullOrEmpty(exeDir))
            {
                exeDir = AppDomain.CurrentDomain.BaseDirectory;
            }
            var bundledEngine2 = Path.Combine(exeDir != null ? exeDir : workingDirectory, "AlvoxaEngine.exe");
            var parentDir = exeDir != null ? Path.GetDirectoryName(exeDir) : null;
            var bundledEngine3 = Path.Combine(parentDir != null ? parentDir : workingDirectory, "AlvoxaEngine.exe");
            string engineToUse = null;
            if (File.Exists(bundledEngine)) engineToUse = bundledEngine;
            else if (File.Exists(bundledEngine2)) engineToUse = bundledEngine2;
            else if (File.Exists(bundledEngine3)) engineToUse = bundledEngine3;

            var candidates = new System.Collections.Generic.List<EngineCandidate>();
            if (!string.IsNullOrEmpty(engineToUse))
            {
                candidates.Add(new EngineCandidate(engineToUse, "", ""));
            }
            else if (HasSourceEngine(workingDirectory) || HasSourceEngine(exeDir))
            {
                // Newer Python installs can take over the ``py`` default while
                // the engine's packages live on an older one.  The explicit
                // versions come first; a wrong interpreter exits during the
                // grace check below and the next candidate is tried.
                candidates.Add(new EngineCandidate("py", "-3.13", "-m engine"));
                candidates.Add(new EngineCandidate("py", "-3.12", "-m engine"));
                candidates.Add(new EngineCandidate("py", "-3.11", "-m engine"));
                var venv = Path.Combine(workingDirectory, "installer", ".venv", "Scripts", "python.exe");
                if (File.Exists(venv))
                {
                    candidates.Add(new EngineCandidate(venv, "", "-m engine"));
                }
                candidates.Add(new EngineCandidate("py", "", "-m engine"));
                candidates.Add(new EngineCandidate("python", "", "-m engine"));
            }
            else
            {
                StartupError =
                    "The bundled engine is missing. Reinstall Alvoxa to repair this installation.";
                return false;
            }
            var candidateArray = candidates.ToArray();

            var last = "no python was found on this machine";
            foreach (var candidate in candidateArray)
            {
                if (candidate.File.Length == 0)
                {
                    continue;
                }

                // A broken interpreter exits within a few hundred
                // milliseconds; a healthy engine stays alive while it loads.
                // The short grace below is what tells them apart, so a slow
                // first ``import discord`` is never mistaken for a failure.
                Process probe = null;
                var adopted = false;
                try
                {
                    _startupText.Length = 0;
                    probe = Build(candidate.File, candidate.Arguments, workingDirectory);
                    probe.Start();
                    probe.BeginErrorReadLine();

                    if (!probe.WaitForExit(900))
                    {
                        lock (_gate)
                        {
                            _process = probe;
                            _owned = true;
                        }
                        ExecutablePath = candidate.File;
                        adopted = true;
                        return true;
                    }

                    last = _startupText.ToString().Trim();
                    if (last.Length == 0)
                    {
                        last = candidate.File + " " + candidate.Arguments + " exited immediately";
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

        private sealed class EngineCandidate
        {
            public readonly string File;
            public readonly string Launcher;
            public readonly string Script;

            public EngineCandidate(string file, string launcher, string script)
            {
                File = file;
                Launcher = launcher;
                Script = script;
            }

            public string Arguments
            {
                get
                {
                    return string.IsNullOrEmpty(Launcher)
                        ? Script
                        : Launcher + " " + Script;
                }
            }
        }

        private static bool HasSourceEngine(string root)
        {
            return !string.IsNullOrEmpty(root) &&
                   File.Exists(Path.Combine(root, "engine", "__main__.py"));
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
            var engineExeCheck = Path.Combine(workingDirectory, "AlvoxaEngine.exe");
            if (!File.Exists(engineExeCheck))
            {
                var entryAsm2 = System.Reflection.Assembly.GetEntryAssembly();
                var exeDir2 = entryAsm2 == null ? null : Path.GetDirectoryName(entryAsm2.Location);
                if (string.IsNullOrEmpty(exeDir2)) exeDir2 = AppDomain.CurrentDomain.BaseDirectory;
                if (exeDir2 != null && File.Exists(Path.Combine(exeDir2, "AlvoxaEngine.exe")))
                {
                    engineExeCheck = Path.Combine(exeDir2, "AlvoxaEngine.exe");
                    workingDirectory = exeDir2;
                    info.WorkingDirectory = workingDirectory;
                }
            }
            if (File.Exists(engineExeCheck))
            {
                var dataDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Alvoxa");
                Directory.CreateDirectory(dataDirectory);
                info.EnvironmentVariables["ALVOXA_DATA_DIR"] = dataDirectory;
                info.EnvironmentVariables["ALVOXA_APP_DIR"] = workingDirectory;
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
