using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Alvoxa
{
    /// <summary>
    /// The one place that talks to the engine.
    ///
    /// The wire is newline-delimited JSON on stdin/stdout: one request out,
    /// exactly one response back carrying the same <c>id</c>, and unsolicited
    /// <c>{"event":"state"}</c> snapshots whenever anything changes. stdout
    /// carries nothing else - the engine redirects its own logging to stderr
    /// - so this reader only ever sees protocol.
    /// </summary>
    public sealed class EngineClient : IDisposable
    {
        /// <summary>A fresh state snapshot. Raised on the reader thread.</summary>
        public event Action<EngineState> StateReceived;

        /// <summary>One line of engine log (stderr). Raised on a reader thread.</summary>
        public event Action<string> LogReceived;

        /// <summary>The engine process went away.</summary>
        public event Action Stopped;

        private readonly UTF8Encoding _utf8 = new UTF8Encoding(false);
        private readonly Dictionary<int, TaskCompletionSource<object>> _pending =
            new Dictionary<int, TaskCompletionSource<object>>();
        private readonly object _idGate = new object();
        private readonly object _writeGate = new object();

        private readonly EngineProcess _process = new EngineProcess();

        private int _nextId = 1;
        private bool _dead;
        private bool _disposed;

        public bool Running
        {
            get { return !_dead && _process.IsRunning; }
        }

        public string StartupError
        {
            get { return _process.StartupError; }
        }

        public string EnginePath
        {
            get { return _process.ExecutablePath; }
        }

        /// <summary>Bring the engine up. False means the UI should say why.</summary>
        public bool Start(string workingDirectory)
        {
            _process.Line += OnLine;
            _process.Stopped += OnStopped;

            if (!_process.Start(workingDirectory))
            {
                _dead = true;
                return false;
            }

            var stdout = _process.Process.StandardOutput;
            var reader = new Thread(() => ReadLoop(stdout))
            {
                IsBackground = true,
                Name = "engine-stdout"
            };
            reader.Start();
            return true;
        }

        // -- sending -----------------------------------------------------

        /// <summary>
        /// Send one command. The task completes with the response body, or
        /// faults with an <see cref="EngineException"/> carrying the engine's
        /// own wording.
        /// </summary>
        public Task<object> Send(string cmd, object args)
        {
            return Send(cmd, args, 20000);
        }

        public Task<object> Send(string cmd, object args, int timeoutMilliseconds)
        {
            int id;
            TaskCompletionSource<object> tcs;

            lock (_idGate)
            {
                if (_dead || _disposed)
                {
                    return Failed("engine is not running");
                }
                id = _nextId++;
                tcs = new TaskCompletionSource<object>();
                _pending[id] = tcs;
            }

            var body = Json.New(new object[] { "id", id, "cmd", cmd, "args", args ?? Json.New() });
            try
            {
                var bytes = _utf8.GetBytes(Json.Write(body) + "\n");
                lock (_writeGate)
                {
                    var stream = _process.Process.StandardInput.BaseStream;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
            }
            catch (Exception ex)
            {
                lock (_idGate)
                {
                    _pending.Remove(id);
                }
                tcs.TrySetException(new EngineException("internal", "could not reach the engine: " + ex.Message));
                return tcs.Task;
            }

            // A command that is never answered would otherwise sit here forever.
            var captured = tcs;
            Task.Delay(timeoutMilliseconds).ContinueWith(ignored =>
            {
                TaskCompletionSource<object> target;
                lock (_idGate)
                {
                    if (!_pending.TryGetValue(id, out target))
                    {
                        return;
                    }
                    _pending.Remove(id);
                }
                target.TrySetException(new EngineException(
                    "timeout",
                    "the engine did not answer in time"));
            });

            return tcs.Task;
        }

        /// <summary>Convenience for commands that only need one string argument.</summary>
        public Task<object> Send(string cmd, string key, string value)
        {
            return Send(cmd, Json.New(new object[] { key, value }));
        }

        private static Task<object> Failed(string message)
        {
            var tcs = new TaskCompletionSource<object>();
            tcs.TrySetException(new EngineException("not_running", message));
            return tcs.Task;
        }

        // -- receiving ---------------------------------------------------

        private void ReadLoop(StreamReader reader)
        {
            while (true)
            {
                string line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (Exception)
                {
                    break;      // the pipe closed; OnStopped covers it
                }
                if (line == null)
                {
                    break;      // the engine exited
                }
                line = line.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                // One message the reader cannot parse must never stop the
                // stream.  Before this, a single bad frame threw out of the
                // loop and killed the thread: the engine kept pushing state
                // into a pipe nobody read, and the window simply stopped
                // updating - the same run also filled the engine log with
                // "could not write to the app: OSError(22)".
                try
                {
                    Handle(line);
                }
                catch (Exception ex)
                {
                    Emit("could not read one engine message: " +
                         ex.GetType().Name + " " + Clip(ex.Message));
                }
            }
        }

        private void Handle(string line)
        {
            object raw;
            try
            {
                raw = Json.Parse(line);
            }
            catch (Exception)
            {
                Emit("engine sent something unreadable: " + Clip(line));
                return;
            }

            var map = Json.Obj(raw);
            if (map == null)
            {
                return;
            }

            if (map.ContainsKey("event"))
            {
                if (Json.Get(map, "event") == "state")
                {
                    var state = EngineState.Read(Json.Obj(map, "data"));
                    var handler = StateReceived;
                    if (handler != null)
                    {
                        handler(state);
                    }
                }
                return;
            }

            var id = Json.GetInt(map, "id");
            TaskCompletionSource<object> tcs;
            lock (_idGate)
            {
                if (!_pending.TryGetValue(id, out tcs))
                {
                    return;
                }
                _pending.Remove(id);
            }

            if (Json.GetFlag(map, "ok"))
            {
                tcs.TrySetResult(Json.Obj(map, "data"));
            }
            else
            {
                var error = Json.Obj(map, "error");
                var code = error == null ? "error" : Json.Get(error, "code", "error");
                var message = error == null
                    ? "the engine reported an error"
                    : Json.Get(error, "message", "the engine reported an error");
                tcs.TrySetException(new EngineException(code, message));
            }
        }

        private void OnLine(string line)
        {
            Emit(line);
        }

        private void OnStopped()
        {
            List<TaskCompletionSource<object>> left;
            lock (_idGate)
            {
                if (_dead)
                {
                    return;
                }
                _dead = true;
                left = new List<TaskCompletionSource<object>>(_pending.Values);
                _pending.Clear();
            }
            foreach (var tcs in left)
            {
                tcs.TrySetException(new EngineException("stopped", "the engine stopped"));
            }
            var handler = Stopped;
            if (handler != null)
            {
                handler();
            }
        }

        private void Emit(string text)
        {
            var handler = LogReceived;
            if (handler != null)
            {
                handler(text);
            }
        }

        private static string Clip(string text)
        {
            if (text == null)
            {
                return "";
            }
            return text.Length <= 120 ? text : text.Substring(0, 120) + "…";
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            OnStopped();
            _process.Dispose();
        }
    }
}
