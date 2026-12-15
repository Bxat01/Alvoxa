using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// Spam DM: one message, many accounts, many recipients.
    ///
    /// The engine does the actual writing on its own background task and this
    /// page only watches it, so closing the window does not stop a run and a
    /// slow account cannot freeze the UI.  The form is deliberately explicit:
    /// recipients, message, delay and rounds are all visible at once, and the
    /// Stop button is always one click away.
    /// </summary>
    public partial class SpamDmView : UserControl, IPage
    {
        private EngineState _state;
        private bool _pollBusy;
        private bool _knownRunning;
        private readonly DispatcherTimer _poll;

        public SpamDmView()
        {
            InitializeComponent();

            Picker.SelectionChanged += delegate { PaintHint(); };

            _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _poll.Tick += delegate { var ignored = Poll(); };

            IsVisibleChanged += delegate
            {
                if (IsVisible)
                {
                    var ignored = Poll();
                }
                else if (!_knownRunning)
                {
                    _poll.Stop();
                }
            };
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            Picker.SetFilter(account => account.LoggedIn);

            var connected = state.Accounts.Count(account => account.LoggedIn);
            Subtitle.Text = connected == 0
                ? "No account is connected yet. Sign in on the Accounts page, then come back here."
                : "Every ticked account writes to the same people, one message at a time. " +
                  connected + " account(s) are connected.";
            PaintHint();
        }

        private void PaintHint()
        {
            if (_state == null)
            {
                return;
            }
            var picked = Picker.CheckedIdArray().Length;
            var connected = _state.Accounts.Count(account => account.LoggedIn);
            AccountHint.Text = picked == 0
                ? "Tick the accounts that should send. " + connected + " are connected."
                : picked + " account" + (picked == 1 ? "" : "s") +
                  " will send, one message at a time.";
        }

        // -- the form ----------------------------------------------------

        private void OnDelayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (DelayLabel != null)
            {
                DelayLabel.Text = e.NewValue.ToString("0.0") + " s";
            }
        }

        private void OnTickConnected(object sender, RoutedEventArgs e)
        {
            if (_state == null)
            {
                return;
            }
            Picker.SetTicked(_state.Accounts
                .Where(account => account.LoggedIn)
                .Select(account => account.Id));
            PaintHint();
        }

        private void OnTickNone(object sender, RoutedEventArgs e)
        {
            Picker.SetTicked(new string[0]);
            PaintHint();
        }

        private void OnStart(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick the accounts that should send first.", true);
                return;
            }

            var targets = (TargetsBox.Text ?? "")
                .Split(new[] { '\r', '\n', ',', ';' },
                       StringSplitOptions.RemoveEmptyEntries)
                .Select(one => one.Trim())
                .Where(one => one.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (targets.Count == 0)
            {
                Ui.Tell("Add at least one recipient (a user id works best).", true);
                return;
            }

            var text = (MessageBox.Text ?? "").Trim();
            if (text.Length == 0)
            {
                Ui.Tell("Type the message to send.", true);
                return;
            }

            var repeat = 0;
            if (!int.TryParse((RepeatBox.Text ?? "").Trim(), out repeat) || repeat < 0)
            {
                repeat = 0;
            }

            var ignored = StartRun(ids, targets, text, DelaySlider.Value, repeat);
        }

        private async Task StartRun(string[] ids, List<string> targets,
                                    string text, double delay, int repeat)
        {
            StartButton.IsEnabled = false;
            StartButton.Content = "Starting…";
            try
            {
                var reply = Json.Obj(await Ui.Run("dm.spam",
                    Json.New(new object[]
                    {
                        "ids", Ui.ToArrayList(ids),
                        "targets", Ui.ToArrayList(targets),
                        "text", text,
                        "delay", delay,
                        "repeat", repeat
                    }), "could not start the spam DM"));
                if (reply == null)
                {
                    return;
                }
                ApplyStatus(reply);
                await Poll();
            }
            finally
            {
                StartButton.Content = "▶  Start sending";
                if (!_knownRunning)
                {
                    StartButton.IsEnabled = true;
                }
            }
        }

        private void OnStop(object sender, RoutedEventArgs e)
        {
            var ignored = StopRun();
        }

        private async Task StopRun()
        {
            StopButton.IsEnabled = false;
            await Ui.Run("dm.spamStop", Json.New());
            await Poll();
        }

        // -- live progress -----------------------------------------------

        private async Task Poll()
        {
            if (_pollBusy)
            {
                return;
            }
            _pollBusy = true;
            try
            {
                var reply = Json.Obj(await App.Client.Send("dm.spamStatus",
                                                           Json.New()));
                if (reply != null)
                {
                    ApplyStatus(reply);
                }
            }
            catch (Exception)
            {
                // The engine is starting up or shutting down; the next tick
                // will try again rather than filling the corner with errors.
            }
            finally
            {
                _pollBusy = false;
            }
        }

        private void ApplyStatus(Dictionary<string, object> reply)
        {
            var running = Json.GetFlag(reply, "running");
            _knownRunning = running;

            SentCount.Text = Json.GetInt(reply, "sent").ToString();
            FailedCount.Text = Json.GetInt(reply, "failed").ToString();
            RoundCount.Text = Json.GetInt(reply, "rounds").ToString();

            var note = Json.Get(reply, "note", "Not running.");
            var error = Json.Get(reply, "error");
            StatusLine.Text = error.Length == 0 ? note : note + " · " + error;

            Progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            RunningPill.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            StartButton.IsEnabled = !running;
            StopButton.IsEnabled = running;

            if (running)
            {
                var total = Json.GetInt(reply, "targets", 0);
                RunningText.Text = total > 0
                    ? "Running · " + total + " recipient" + (total == 1 ? "" : "s")
                    : "Running";
                if (!_poll.IsEnabled)
                {
                    _poll.Start();
                }
            }
            else
            {
                _poll.Stop();
            }
        }
    }
}
