using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// Live Listen: one account's voice channel is decoded and played out of
    /// the speakers, so you can hear who is talking without being there.
    /// </summary>
    public partial class ListenView : UserControl, IPage
    {
        private const int MeterSegments = 8;

        private readonly ObservableCollection<MemberRow> _members = new ObservableCollection<MemberRow>();
        private readonly List<Border> _segments = new List<Border>();

        private bool _syncing;
        private string _listenAccountId = "";
        private System.Windows.Threading.DispatcherTimer _settle;
        private string _pendingGain = "";

        // False until the constructor has finished - a Slider raises
        // ValueChanged while the XAML is still being read, and the debounce
        // timer is not there yet.
        private bool _ready;

        public ListenView()
        {
            InitializeComponent();

            Members.ItemsSource = _members;

            for (var i = 0; i < MeterSegments; i++)
            {
                var block = new Border
                {
                    Width = 16,
                    Height = 14,
                    Margin = new Thickness(0, 0, 4, 0),
                    CornerRadius = new CornerRadius(3),
                    Background = Theme.Brush("Bg3")
                };
                _segments.Add(block);
                MeterRow.Children.Add(block);
            }

            _settle = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _settle.Tick += OnSettle;
            _ready = true;
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }

            Picker.Apply(state);
            Picker.SetFilter(account => account.InVoice);
            if (Picker.VisibleCount == 1 && Picker.SelectedId.Length == 0)
            {
                Picker.SelectFirst();
            }

            var listen = state.Listen;

            _syncing = true;
            try
            {
                // Only follow the engine when the user is not dragging.
                if (_settle != null && !_settle.IsEnabled)
                {
                    if (_pendingGain != "volume")
                    {
                        VolumeSlider.Value = listen.Volume;
                    }
                    if (_pendingGain != "boost")
                    {
                        BoostSlider.Value = listen.Boost;
                    }
                }
            }
            finally
            {
                _syncing = false;
            }

            VolumeLabel.Text = "Volume  " + (int)Math.Round(VolumeSlider.Value) + "%";
            BoostLabel.Text = "Boost  " + (int)Math.Round(BoostSlider.Value) + "%";
            VolumeSlider.IsEnabled = true;
            BoostSlider.IsEnabled = true;

            PaintMeter(listen.Meter);
            ToggleButton.Content = listen.Active ? "Stop listening" : "Start listening";

            Subtitle.Text = listen.AccountName.Length > 0
                ? "Listening through " + listen.AccountName +
                  (listen.ChannelName.Length > 0 ? " in #" + listen.ChannelName : "") + "."
                : Picker.VisibleCount == 1
                    ? "The only account in voice is selected automatically."
                    : "Pick one account that is already sitting in a voice channel.";

            StatusText.Text = Describe(listen);
            DetailText.Text = Detail(listen);

            if (!listen.Available)
            {
                ToggleButton.IsEnabled = false;
                StatusText.Text = listen.Error.Length > 0 ? listen.Error : "Live listen is not available.";
            }
            else
            {
                ToggleButton.IsEnabled = true;
            }

            SyncMembers(listen);
            _listenAccountId = listen.AccountId.Length > 0
                ? listen.AccountId
                : Picker.SelectedId;
        }

        private static string Describe(ListenState listen)
        {
            if (listen.Active)
            {
                return listen.Message.Length > 0 ? listen.Message : "Listening.";
            }
            if (listen.Attaching)
            {
                return "Attaching to the channel…";
            }
            return listen.Message.Length > 0 ? listen.Message : "Not listening.";
        }

        private static string Detail(ListenState listen)
        {
            if (!listen.Active)
            {
                return "";
            }

            var parts = new List<string>();
            if (listen.Speakers > 0)
            {
                parts.Add(listen.Speakers == 1 ? "1 voice" : listen.Speakers + " voices");
            }
            parts.Add(listen.Decoded + " frames");
            if (listen.Muted > 0)
            {
                parts.Add(listen.Muted + " muted");
            }
            if (listen.DecryptFail > 0)
            {
                parts.Add(listen.DecryptFail + " undecryptable");
            }
            if (!listen.SpeakerOk && listen.SpeakerError.Length > 0)
            {
                parts.Add(listen.SpeakerError);
            }
            if (listen.Recording)
            {
                parts.Add("recording");
            }
            if (listen.Rebinds > 0)
            {
                parts.Add(listen.Rebinds == 1
                    ? "reconnected once"
                    : "reconnected " + listen.Rebinds + " times");
            }
            return string.Join("  ·  ", parts.ToArray());
        }

        private void PaintMeter(int level)
        {
            if (level < 0)
            {
                level = 0;
            }
            if (level > MeterSegments)
            {
                level = MeterSegments;
            }

            for (var i = 0; i < _segments.Count; i++)
            {
                _segments[i].Background = i < level
                    ? (i >= MeterSegments - 2
                        ? Theme.Brush("Bad")
                        : i >= MeterSegments - 4
                            ? Theme.Brush("Warn")
                            : Theme.Brush("Ok"))
                    : Theme.Brush("Bg3");
            }
        }

        private void SyncMembers(ListenState listen)
        {
            var fresh = new List<MemberRow>();
            foreach (var member in listen.Members)
            {
                fresh.Add(MemberRow.From(member, member.LocalMuted));
            }
            RowSync.Apply(_members, fresh, row => row.Id, (current, next) => current.Absorb(next));

            MembersHint.Text = _members.Count == 0
                ? "Nobody in the channel yet."
                : "A green ring means they are talking. Mute only affects your own speakers.";
        }

        // -- controls ----------------------------------------------------

        private async void OnToggle(object sender, RoutedEventArgs e)
        {
            var active = ToggleButton.Content as string == "Stop listening";
            if (active)
            {
                var reply = await Ui.Run("listen.stop", Json.New(), "could not stop");
                if (reply != null)
                {
                    Ui.Tell(Json.Get(reply, "message", "Stopped listening."));
                }
                return;
            }

            var id = Picker.SelectedId;
            if (id.Length == 0)
            {
                Ui.Tell("Pick the account to listen through.", true);
                return;
            }

            var start = await Ui.Run("listen.start", Json.New(new object[] { "id", id }), "could not start");
            if (start != null)
            {
                Ui.Tell(Json.Get(start, "message", "Listening…"));
            }
        }

        private async void OnTone(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("listen.tone", Json.New(), "could not play the tone");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Playing a test tone…"));
            }
        }

        private async void OnRecord(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("listen.record",
                                     Json.New(new object[] { "seconds", 10 }),
                                     "could not record");
            if (reply == null)
            {
                return;
            }
            if (!Json.GetFlag(reply, "ok"))
            {
                Ui.Tell(Json.Get(reply, "message", "Could not record."), true);
                return;
            }
            Ui.Tell(Json.Get(reply, "message", "Saving 10 seconds…"));
        }

        private async void OnMuteClicked(object sender, RoutedEventArgs e)
        {
            var button = sender as FrameworkElement;
            var row = button == null ? null : button.DataContext as MemberRow;
            if (row == null || row.IsSelf)
            {
                return;
            }

            var reply = await Ui.Run("listen.member",
                                     Json.New(new object[] { "user_id", row.Id }),
                                     "could not change that member");
            if (reply != null)
            {
                // The engine answers with the new state, but the row only
                // learns about it on the next tick - flip it now so the
                // button does not sit there looking un-pressed.
                row.Muted = !row.Muted;
            }
        }

        private async void OnFriendClicked(object sender, RoutedEventArgs e)
        {
            var button = sender as FrameworkElement;
            var row = button == null ? null : button.DataContext as MemberRow;
            if (row == null || row.IsSelf)
            {
                return;
            }
            var accountId = _listenAccountId.Length > 0
                ? _listenAccountId
                : Picker.SelectedId;
            if (accountId.Length == 0)
            {
                Ui.Tell("Start listening first, so there is an account to act with.", true);
                return;
            }

            if (row.Friend)
            {
                if (!Ui.Ask("Remove friend",
                        "Remove " + row.Name + " from this account's friends?",
                        "Remove", "Keep"))
                {
                    return;
                }
                var removed = await Ui.Run("friends.removeAll",
                    Json.New(new object[]
                    {
                        "ids", Ui.ToArrayList(new[] { accountId }),
                        "user_id", row.Id
                    }), "could not remove the friend");
                if (removed != null)
                {
                    row.Friend = false;
                    Ui.Tell(row.Name + " is no longer a friend.");
                }
                return;
            }

            var added = await Ui.Run("friends.add",
                Json.New(new object[]
                {
                    "ids", Ui.ToArrayList(new[] { accountId }),
                    "user", row.Id
                }), "could not send the friend request");
            if (added != null)
            {
                // A request was just sent, not accepted.  The row keeps its
                // "Add friend" wording until Discord reports a real friend;
                // saying "remove" here would be untrue.
                row.Note = "friend request sent";
                Ui.Tell("Friend request sent to " + row.Name + ".");
            }
        }

        // -- gain --------------------------------------------------------

        private void OnGainMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready || _syncing)
            {
                return;
            }
            VolumeLabel.Text = "Volume  " + (int)Math.Round(VolumeSlider.Value) + "%";
            BoostLabel.Text = "Boost  " + (int)Math.Round(BoostSlider.Value) + "%";

            _pendingGain = "both";
            _settle.Stop();
            _settle.Start();
        }

        private async void OnSettle(object sender, EventArgs e)
        {
            _settle.Stop();
            _pendingGain = "";

            await Ui.Run("listen.gain", Json.New(new object[]
            {
                "volume", (int)Math.Round(VolumeSlider.Value),
                "boost", (int)Math.Round(BoostSlider.Value)
            }), "could not change the gain");
        }
    }
}
