using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    public partial class FollowMeView : UserControl, IPage
    {
        private EngineState _state;
        private string _oauthUrl = "";
        private bool _targetsLoaded;
        private bool _loadingStatus;

        public FollowMeView()
        {
            InitializeComponent();
        }

        public void Refresh(EngineState state)
        {
            _state = state;
            if (state == null) return;
            CreatorStatus.Text = Json.Get(state.FollowMe, "bot_status",
                "Not connected");
            TargetsPicker.Apply(state);
            if (!_targetsLoaded && TargetsPicker.CheckedIds().Count == 0)
                TargetsPicker.TickAll();
            var selected = MasterId();
            MasterBox.Items.Clear();
            foreach (var account in state.Accounts.Where(one => one.LoggedIn))
                MasterBox.Items.Add(new ComboBoxItem {
                    Content = account.Name, Tag = account.Id
                });
            if (selected != null)
            {
                foreach (ComboBoxItem item in MasterBox.Items)
                    if ((string)item.Tag == selected) MasterBox.SelectedItem = item;
            }
            if (MasterBox.SelectedItem == null && MasterBox.Items.Count > 0)
                MasterBox.SelectedIndex = 0;
            if (!FollowToggle.IsLoaded)
                LoadStatus();
        }

        private async void LoadStatus()
        {
            var reply = await Ui.Run("followMe.config", Json.New(new object[] { "status", true }));
            if (reply == null) return;
            _loadingStatus = true;
            BotIdBox.Text = Json.Get(reply, "bot_id");
            CreatorChannelBox.Text = Json.Get(reply, "creator_channel_id");
            CreatorUserBox.Text = Json.Get(reply, "creator_user_id");
            CreatorToggle.IsChecked = Json.GetFlag(reply, "creator_enabled");
            FollowToggle.IsChecked = Json.GetFlag(reply, "enabled");
            _oauthUrl = Json.Get(reply, "oauth_url");
            var ids = Json.Arr(reply, "target_ids");
            if (ids.Count > 0)
            {
                _targetsLoaded = true;
                TargetsPicker.SetTicked(ids.Select(Convert.ToString));
            }
            _loadingStatus = false;
        }

        private string MasterId()
        {
            var item = MasterBox.SelectedItem as ComboBoxItem;
            return item == null ? "" : Convert.ToString(item.Tag);
        }

        private async void OnSave(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("followMe.config", Json.New(new object[] {
                "bot_id", BotIdBox.Text.Trim(),
                "bot_token", BotTokenBox.Password.Trim(),
                "client_secret", ClientSecretBox.Password.Trim(),
                "master_id", MasterId(),
                "enabled", FollowToggle.IsChecked == true,
                "target_ids", TargetsPicker.CheckedIdArray(),
                "creator_channel_id", CreatorChannelBox.Text.Trim(),
                "creator_user_id", CreatorUserBox.Text.Trim(),
                "creator_enabled", CreatorToggle.IsChecked == true
            }), "could not save Follow Me");
            if (reply != null)
                ApplyConfig(reply);
        }

        private async void OnFollowChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingStatus) return;
            await SaveConfig(FollowToggle.IsChecked == true);
        }

        private async void OnCreatorChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingStatus) return;
            await SaveConfig(FollowToggle.IsChecked == true);
        }

        private async Task SaveConfig(bool enabled)
        {
            var reply = await Ui.Run("followMe.config", Json.New(new object[] {
                "bot_id", BotIdBox.Text.Trim(),
                "bot_token", BotTokenBox.Password.Trim(),
                "client_secret", ClientSecretBox.Password.Trim(),
                "master_id", MasterId(),
                "enabled", enabled,
                "target_ids", TargetsPicker.CheckedIdArray(),
                "creator_channel_id", CreatorChannelBox.Text.Trim(),
                "creator_user_id", CreatorUserBox.Text.Trim(),
                "creator_enabled", CreatorToggle.IsChecked == true
            }), "could not update Follow Me");
            if (reply != null) ApplyConfig(reply);
        }

        private void ApplyConfig(object reply)
        {
            var map = reply as System.Collections.Generic.Dictionary<string, object>;
            if (map == null) return;
            _oauthUrl = Json.Get(map, "oauth_url");
            var configured = Json.GetFlag(map, "configured");
            Ui.Tell(configured ? "Authorized bot configuration saved."
                               : "Enter the Bot ID and token.");
        }

        private void OnAuthorize(object sender, RoutedEventArgs e)
        {
            if (_oauthUrl.Length == 0)
            {
                Ui.Tell("Save the Bot ID first.", true);
                return;
            }
            Process.Start(new ProcessStartInfo(_oauthUrl) { UseShellExecute = true });
        }

        private async void OnJoin(object sender, RoutedEventArgs e)
            => await Action("join");
        private async void OnLeave(object sender, RoutedEventArgs e)
            => await Action("leave");
        private async void OnCopy(object sender, RoutedEventArgs e)
            => await Action("copy");
        private async void OnMute(object sender, RoutedEventArgs e)
            => await Action("mute");
        private async void OnUnmute(object sender, RoutedEventArgs e)
            => await Action("unmute");
        private async void OnDeaf(object sender, RoutedEventArgs e)
            => await Action("deaf");
        private async void OnUndeaf(object sender, RoutedEventArgs e)
            => await Action("undeaf");

        private async Task Action(string action)
        {
            await Ui.Run("followMe.action", Json.New(new object[] {
                "action", action, "master_id", MasterId()
            }), "Follow Me action failed");
        }
    }
}
