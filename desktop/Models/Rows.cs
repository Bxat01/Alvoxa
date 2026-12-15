using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// One line in an account list. Everything the row shows is a plain
    /// property so XAML can bind to it; the values are pushed in by the view
    /// after each state event.
    /// </summary>
    public sealed class AccountRow : Notify
    {
        private string _initial = "?";
        private Brush _avatar = RowSync.Idle;
        private Brush _initialInk = RowSync.Offline;
        private string _name = "";
        private string _sub = "";
        private string _detail = "";
        private Brush _detailBrush = RowSync.Offline;
        private Brush _dot = RowSync.Offline;
        private string _badge = "";
        private Visibility _badgeVisible = Visibility.Collapsed;
        private string _toggleLabel = "Connect";
        private bool _selected;
        private string _userId = "";
        private string _avatarHash = "";

        public string Id { get; private set; }

        /// <summary>
        /// The two pieces Discord gives for an account's own picture.  They
        /// change when the account connects, so they must raise a change:
        /// the row itself is reused between snapshots, and a plain property
        /// would leave the picture hidden forever.
        /// </summary>
        public string UserId
        {
            get { return _userId; }
            private set { Set(ref _userId, value ?? ""); }
        }

        public string AvatarHash
        {
            get { return _avatarHash; }
            private set { Set(ref _avatarHash, value ?? ""); }
        }

        public string Initial
        {
            get { return _initial; }
            set { Set(ref _initial, value); }
        }

        public Brush Avatar
        {
            get { return _avatar; }
            set { Set(ref _avatar, value); }
        }

        public Brush InitialInk
        {
            get { return _initialInk; }
            set { Set(ref _initialInk, value); }
        }

        public string Name
        {
            get { return _name; }
            set { Set(ref _name, value); }
        }

        public string Sub
        {
            get { return _sub; }
            set
            {
                if (Set(ref _sub, value))
                {
                    Raise(nameof(SubLine));
                }
            }
        }

        public string Detail
        {
            get { return _detail; }
            set
            {
                if (Set(ref _detail, value))
                {
                    Raise(nameof(SubLine));
                }
            }
        }

        /// <summary>
        /// The second line of the row: the label the user typed, then the
        /// status. They share a line so a narrow list never has the label
        /// running into the status pill on the right.
        /// </summary>
        public string SubLine
        {
            get { return string.IsNullOrEmpty(_sub) ? _detail : _sub + "  ·  " + _detail; }
        }

        public Brush DetailBrush
        {
            get { return _detailBrush; }
            set { Set(ref _detailBrush, value); }
        }

        public Brush Dot
        {
            get { return _dot; }
            set { Set(ref _dot, value); }
        }

        public string Badge
        {
            get { return _badge; }
            set { Set(ref _badge, value); }
        }

        public Visibility BadgeVisible
        {
            get { return _badgeVisible; }
            set { Set(ref _badgeVisible, value); }
        }

        public string ToggleLabel
        {
            get { return _toggleLabel; }
            set { Set(ref _toggleLabel, value); }
        }

        /// <summary>The tick box. Written by the user, so it survives refreshes.</summary>
        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        public AccountRow(string id)
        {
            Id = id;
        }

        public static AccountRow From(AccountState account, bool selected)
        {
            var row = new AccountRow(account.Id);
            row.Copy(account, selected);
            return row;
        }

        /// <summary>Refresh the shown values; <paramref name="selected"/> is applied last.</summary>
        public void Copy(AccountState account, bool selected)
        {
            var trimmed = (account.Name ?? "").Trim();
            var tag = (account.Tag ?? "").Trim();
            var label = trimmed.Length == 0 ? account.Id : trimmed;

            // Once Discord tells us who the account really is, that is what
            // the list should say. The label the user typed stays underneath,
            // unless it was one of the "Account 1" placeholders.
            var display = tag.Length > 0 ? tag : label;
            var labelIsPlaceholder = label.StartsWith("Account ", StringComparison.OrdinalIgnoreCase);

            Initial = Initials.Of(display);
            Avatar = RowSync.Avatar(display);
            InitialInk = RowSync.AvatarInk(display);
            UserId = account.UserId ?? "";
            AvatarHash = account.AvatarHash ?? "";
            Name = display;
            Sub = tag.Length > 0 && !labelIsPlaceholder ? label : "";
            Dot = RowSync.Status(account.Status);

            if (!string.IsNullOrEmpty(account.Error))
            {
                Detail = account.Error;
                DetailBrush = RowSync.Broken;
            }
            else if (!string.IsNullOrEmpty(account.Note))
            {
                Detail = account.Note;
                DetailBrush = RowSync.Online;
            }
            else if (account.InVoice)
            {
                var where = account.VoiceChannelName;
                if (string.IsNullOrEmpty(where))
                {
                    where = "voice";
                }
                Detail = "in " + where + (account.Playing ? "  ·  playing" : string.Empty);
                DetailBrush = RowSync.Online;
            }
            else if (account.LoggedIn)
            {
                Detail = account.AutoRejoin ? "online  ·  rejoin on" : "online";
                DetailBrush = RowSync.Offline;
            }
            else
            {
                Detail = "not connected";
                DetailBrush = RowSync.Offline;
            }

            if (account.InVoice)
            {
                Badge = "IN VOICE";
                BadgeVisible = Visibility.Visible;
            }
            else if (account.LoggedIn)
            {
                Badge = account.Status.ToUpperInvariant();
                BadgeVisible = string.IsNullOrEmpty(account.Status) ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                BadgeVisible = Visibility.Collapsed;
            }

            ToggleLabel = account.LoggedIn ? "Disconnect" : "Connect";
            Selected = selected;
        }

        /// <summary>Take everything a freshly built row has to offer.</summary>
        public void Absorb(AccountRow other)
        {
            Initial = other.Initial;
            Avatar = other.Avatar;
            InitialInk = other.InitialInk;
            UserId = other.UserId;
            AvatarHash = other.AvatarHash;
            Name = other.Name;
            Sub = other.Sub;
            Detail = other.Detail;
            DetailBrush = other.DetailBrush;
            Dot = other.Dot;
            Badge = other.Badge;
            BadgeVisible = other.BadgeVisible;
            ToggleLabel = other.ToggleLabel;
            Selected = other.Selected;
        }
    }

    /// <summary>One line in a server list.</summary>
    public sealed class GuildRow : Notify
    {
        private string _name = "";
        private string _sub = "";
        private bool _selected;
        private bool _weak;

        public string Id { get; private set; }

        public string Name
        {
            get { return _name; }
            set { Set(ref _name, value); }
        }

        public string Sub
        {
            get { return _sub; }
            set { Set(ref _sub, value); }
        }

        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        /// <summary>None of the accounts the caller cares about are in here,
        /// so the row is dimmed.</summary>
        public bool Weak
        {
            get { return _weak; }
            set { Set(ref _weak, value); }
        }

        public GuildRow(string id)
        {
            Id = id;
        }

        public void Absorb(GuildRow other)
        {
            Name = other.Name;
            Sub = other.Sub;
            Selected = other.Selected;
            Weak = other.Weak;
        }
    }

    /// <summary>One line in a channel list.</summary>
    public sealed class ChannelRow : Notify
    {
        private string _name = "";
        private string _guild = "";
        private string _sub = "";
        private string _icon = "\uE8BD";
        private string _kind = "text";
        private string _members = "";
        private bool _selected;
        private bool _voice;
        private bool _header;
        private bool _hidden;
        private bool _locked;
        private bool _canSend = true;
        private string _preview = "";
        private Visibility _visible = Visibility.Visible;
        private Visibility _membersVisible = Visibility.Collapsed;

        /// <summary>The little padlock a channel that is not for everyone gets.</summary>
        public const string LockIcon = "\U0001F512";

        public string Id { get; private set; }
        public string GuildId { get; private set; }

        public string Name
        {
            get { return _name; }
            set
            {
                if (Set(ref _name, value))
                {
                    Raise("HeaderLabel");
                }
            }
        }

        /// <summary>Discord draws a category name in caps; the real name is kept
        /// as Discord spelled it for tooltips and searching.</summary>
        public string HeaderLabel
        {
            get { return (_name ?? "").ToUpperInvariant(); }
        }

        public string Guild
        {
            get { return _guild; }
            set { Set(ref _guild, value); }
        }

        public string Sub
        {
            get { return _sub; }
            set { Set(ref _sub, value); }
        }

        /// <summary>The little glyph in front of the name.</summary>
        public string Icon
        {
            get { return _icon; }
            set { Set(ref _icon, value); }
        }

        /// <summary>text | announcement | voice | stage | forum | media | rules</summary>
        public string Kind
        {
            get { return _kind; }
            set { Set(ref _kind, value); }
        }

        /// <summary>
        /// This account cannot see the channel the way it is set up.  It is
        /// still listed (when hidden channels are being shown) and still
        /// opens, because reading a channel is what an account is for.
        /// </summary>
        public bool Hidden
        {
            get { return _hidden; }
            set
            {
                if (Set(ref _hidden, value))
                {
                    Raise("LockVisible");
                }
            }
        }

        /// <summary>Draw the padlock: a private channel, or one this account cannot read.</summary>
        public bool Locked
        {
            get { return _locked; }
            set
            {
                if (Set(ref _locked, value))
                {
                    Raise("LockVisible");
                }
            }
        }

        public Visibility LockVisible
        {
            get { return _locked || _hidden ? Visibility.Visible : Visibility.Collapsed; }
        }

        /// <summary>False when the account may read the channel but not write in it.</summary>
        public bool CanSend
        {
            get { return _canSend; }
            set { Set(ref _canSend, value); }
        }

        /// <summary>The names of a few people in a voice channel.</summary>
        public string Preview
        {
            get { return _preview; }
            set { Set(ref _preview, value); }
        }

        /// <summary>How many people are sitting in it, for voice channels.</summary>
        public string Members
        {
            get { return _members; }
            set { Set(ref _members, value); }
        }

        public Visibility MembersVisible
        {
            get { return _membersVisible; }
            set { Set(ref _membersVisible, value); }
        }

        /// <summary>Clicking this one sends an account in rather than opening it.</summary>
        public bool IsVoice
        {
            get { return _voice; }
            set
            {
                if (Set(ref _voice, value))
                {
                    Raise("RowVisible");
                    Raise("HeaderVisible");
                }
            }
        }

        /// <summary>A category heading rather than a channel.</summary>
        public bool IsHeader
        {
            get { return _header; }
            set
            {
                if (Set(ref _header, value))
                {
                    Raise("RowVisible");
                    Raise("HeaderVisible");
                }
            }
        }

        /// <summary>
        /// Which category this row belongs to, so a heading can fold the
        /// channels under it the way Discord does.  Empty for channels that
        /// sit at the top of the list with no category.
        /// </summary>
        public string CategoryId { get; set; }

        private bool _collapsed;

        /// <summary>The category above this row is folded.</summary>
        public bool Collapsed
        {
            get { return _collapsed; }
            set
            {
                if (Set(ref _collapsed, value))
                {
                    Raise("RowVisible");
                    Raise("Chevron");
                }
            }
        }

        /// <summary>The little arrow on a category heading.</summary>
        public string Chevron
        {
            get { return _collapsed ? "\u25B8" : "\u25BE"; }
        }

        public Visibility RowVisible
        {
            get
            {
                return _header || _collapsed
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        public Visibility HeaderVisible
        {
            get { return _header ? Visibility.Visible : Visibility.Collapsed; }
        }

        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        /// <summary>Lets the page filter the list without rebuilding it, which
        /// would lose the scroll position every keystroke.</summary>
        public Visibility Visible
        {
            get { return _visible; }
            set { Set(ref _visible, value); }
        }

        public ChannelRow(string id, string guildId)
        {
            Id = id;
            GuildId = guildId;
            People = new System.Collections.ObjectModel.ObservableCollection<VoiceMemberRow>();
        }

        /// <summary>The people sitting in a voice channel, drawn as small
        /// avatars under it the way Discord draws them.</summary>
        public System.Collections.ObjectModel.ObservableCollection<VoiceMemberRow> People { get; private set; }

        private Visibility _peopleVisible = Visibility.Collapsed;

        public Visibility PeopleVisible
        {
            get { return _peopleVisible; }
            set { Set(ref _peopleVisible, value); }
        }

        public void SetPeople(System.Collections.Generic.IEnumerable<VoiceMemberRow> people)
        {
            People.Clear();
            if (people != null)
            {
                foreach (var one in people)
                {
                    People.Add(one);
                }
            }
            PeopleVisible = People.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>A category heading.  It has no id of its own worth using.</summary>
        public static ChannelRow Heading(string category, string guildId)
        {
            return Heading(category, guildId, "");
        }

        /// <summary>A category heading that remembers its id, so it can be folded.</summary>
        public static ChannelRow Heading(string category, string guildId,
                                         string categoryId)
        {
            return new ChannelRow("", guildId)
            {
                Name = category,
                Guild = category,
                IsHeader = true,
                CategoryId = categoryId ?? ""
            };
        }

        public void Absorb(ChannelRow other)
        {
            Name = other.Name;
            Guild = other.Guild;
            Sub = other.Sub;
            Icon = other.Icon;
            Kind = other.Kind;
            Members = other.Members;
            MembersVisible = other.MembersVisible;
            Hidden = other.Hidden;
            Locked = other.Locked;
            CanSend = other.CanSend;
            Preview = other.Preview;
            IsVoice = other.IsVoice;
            IsHeader = other.IsHeader;
            CategoryId = other.CategoryId;
            Selected = other.Selected;
        }
    }

    /// <summary>One member heard through live listen.</summary>
    public sealed class MemberRow : Notify
    {
        private string _name = "";
        private string _note = "";
        private string _action = "Mute locally";
        private Brush _dot = RowSync.Online;
        private bool _selected;
        private bool _isSelf;
        private string _avatar = "";
        private bool _talking;
        private bool _muted;
        private bool _friend;
        private Brush _ring = Theme.Brush("Line2");

        public string Id { get; private set; }

        /// <summary>The member's avatar hash, "" when they have never set one.</summary>
        public string Avatar
        {
            get { return _avatar; }
            set { Set(ref _avatar, value ?? ""); }
        }

        /// <summary>True while their voice is actually coming through.</summary>
        public bool Talking
        {
            get { return _talking; }
            set
            {
                if (Set(ref _talking, value))
                {
                    Ring = value ? RowSync.Online : Theme.Brush("Line2");
                }
            }
        }

        /// <summary>Hide this person from your own speakers.</summary>
        public bool Muted
        {
            get { return _muted; }
            set
            {
                if (Set(ref _muted, value))
                {
                    Raise("MuteLabel");
                    Raise("MutedVisibility");
                }
            }
        }

        /// <summary>True when the listening account already has this person
        /// as a friend, so the button can offer the other direction.</summary>
        public bool Friend
        {
            get { return _friend; }
            set
            {
                if (Set(ref _friend, value))
                {
                    Raise("FriendLabel");
                }
            }
        }

        /// <summary>True for the account doing the listening.</summary>
        public bool IsSelf
        {
            get { return _isSelf; }
            set { Set(ref _isSelf, value); }
        }

        /// <summary>Green while they talk, otherwise the faint tile edge.</summary>
        public Brush Ring
        {
            get { return _ring; }
            set { Set(ref _ring, value); }
        }

        /// <summary>First letter, for the placeholder behind the picture.</summary>
        public string Initial
        {
            get
            {
                var text = (_name ?? "").Trim();
                return text.Length == 0 ? "?" : char.ToUpperInvariant(text[0]).ToString();
            }
        }

        public Brush AvatarWash { get { return RowSync.Avatar(_name); } }
        public Brush AvatarInk { get { return RowSync.AvatarInk(_name); } }

        public string MuteLabel { get { return _muted ? "Unmute" : "Mute"; } }

        public string FriendLabel
        {
            get { return _friend ? "Remove friend" : "Add friend"; }
        }

        public Visibility FriendVisibility
        {
            get { return _isSelf ? Visibility.Collapsed : Visibility.Visible; }
        }

        public Visibility MuteVisibility
        {
            get { return _isSelf ? Visibility.Collapsed : Visibility.Visible; }
        }

        public Visibility MutedVisibility
        {
            get { return _muted ? Visibility.Visible : Visibility.Collapsed; }
        }

        public string Name
        {
            get { return _name; }
            set
            {
                if (Set(ref _name, value))
                {
                    Raise("Initial");
                    Raise("AvatarWash");
                    Raise("AvatarInk");
                }
            }
        }

        public string Note
        {
            get { return _note; }
            set { Set(ref _note, value); }
        }

        public Brush Dot
        {
            get { return _dot; }
            set { Set(ref _dot, value); }
        }

        public string Action
        {
            get { return _action; }
            set { Set(ref _action, value); }
        }

        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        public MemberRow(string id)
        {
            Id = id;
        }

        public static MemberRow From(MemberState member, bool selected)
        {
            var row = new MemberRow(member.Id);
            row.Copy(member, selected);
            return row;
        }

        public void Copy(MemberState member, bool selected)
        {
            Name = member.Name;
            IsSelf = member.Self;
            var bits = new System.Collections.Generic.List<string>();
            if (member.Self)
            {
                bits.Add("this is us");
            }
            if (member.ServerMuted)
            {
                bits.Add("server-muted");
            }
            if (member.SelfMuted)
            {
                bits.Add("self-muted");
            }
            if (member.LocalMuted)
            {
                bits.Add("hidden here");
            }
            if (bits.Count == 0 && !string.IsNullOrEmpty(member.Note))
            {
                bits.Add(member.Note);
            }
            Note = bits.Count == 0 ? " " : string.Join("  ·  ", bits.ToArray());
            Dot = member.LocalMuted ? RowSync.Busy : RowSync.Online;
            Action = member.LocalMuted ? "Show again" : "Mute locally";
            Avatar = member.Avatar;
            Talking = member.Talking;
            Muted = member.LocalMuted;
            Friend = member.Friend;
            Selected = selected;
            Raise("MuteLabel");
            Raise("MuteVisibility");
            Raise("MutedVisibility");
            Raise("FriendLabel");
            Raise("FriendVisibility");
        }

        public void Absorb(MemberRow other)
        {
            Name = other.Name;
            Note = other.Note;
            Dot = other.Dot;
            Action = other.Action;
            Selected = other.Selected;
            IsSelf = other.IsSelf;
            Avatar = other.Avatar;
            Talking = other.Talking;
            Muted = other.Muted;
            Friend = other.Friend;
        }
    }

    /// <summary>One account and its ordered voice-channel route.</summary>
    public sealed class RouteRow : Notify
    {
        private string _initial = "?";
        private Brush _avatar = RowSync.Idle;
        private Brush _initialInk = RowSync.Offline;
        private string _name = "";
        private string _target = "no target yet";
        private Brush _targetBrush = RowSync.Offline;
        private string _status = "Ready";
        private int _currentStep = -1;
        private string _mode = "stay";

        public string Id { get; private set; }
        public List<RouteStep> Steps { get; private set; } = new List<RouteStep>();

        public string Initial
        {
            get { return _initial; }
            set { Set(ref _initial, value); }
        }

        public Brush Avatar
        {
            get { return _avatar; }
            set { Set(ref _avatar, value); }
        }

        public Brush InitialInk
        {
            get { return _initialInk; }
            set { Set(ref _initialInk, value); }
        }

        public string Name
        {
            get { return _name; }
            set { Set(ref _name, value); }
        }

        public string Target
        {
            get { return _target; }
            set { Set(ref _target, value); }
        }

        public Brush TargetBrush
        {
            get { return _targetBrush; }
            set { Set(ref _targetBrush, value); }
        }

        public string Status
        {
            get { return _status; }
            set { Set(ref _status, value ?? ""); }
        }

        public string Mode
        {
            get { return _mode; }
            set { Set(ref _mode, string.IsNullOrEmpty(value) ? "stay" : value); }
        }

        public int CurrentStep
        {
            get { return _currentStep; }
            private set
            {
                if (Set(ref _currentStep, value))
                {
                    Raise(nameof(ProgressText));
                }
            }
        }

        public string ProgressText
        {
            get { return CurrentStep < 0 ? "Not started" : "Step " +
                (CurrentStep + 1) + " of " + Steps.Count; }
        }

        public RouteRow(string id)
        {
            Id = id;
        }

        public static RouteRow From(AccountState account, string target)
        {
            var row = new RouteRow(account.Id);
            row.Copy(account, target);
            return row;
        }

        public void Copy(AccountState account, string target)
        {
            var trimmed = (account.Name ?? "").Trim();
            var tag = (account.Tag ?? "").Trim();
            var label = trimmed.Length == 0 ? account.Id : trimmed;
            var display = tag.Length > 0 ? tag : label;
            Initial = Initials.Of(display);
            Avatar = RowSync.Avatar(display);
            InitialInk = RowSync.AvatarInk(display);
            Name = display;
            if (string.IsNullOrEmpty(target))
            {
                Target = "no target yet";
                TargetBrush = RowSync.Offline;
            }
            else
            {
                Target = target;
                TargetBrush = RowSync.Accent;
            }
        }

        public bool AddStep(string guildId, string guildName,
                            string channelId, string channelName)
        {
            foreach (var step in Steps)
            {
                if (step.GuildId == guildId && step.ChannelId == channelId)
                {
                    return false;
                }
            }

            Steps.Add(new RouteStep(guildId, guildName, channelId, channelName));
            Raise(nameof(ProgressText));
            RefreshTarget();
            Status = "Ready";
            return true;
        }

        public bool RemoveLastStep()
        {
            if (Steps.Count == 0)
            {
                return false;
            }
            Steps.RemoveAt(Steps.Count - 1);
            Raise(nameof(ProgressText));
            if (CurrentStep >= Steps.Count)
            {
                CurrentStep = -1;
            }
            RefreshTarget();
            Status = CurrentStep < 0 ? "Ready" : "At step " + (CurrentStep + 1);
            return true;
        }

        public void UpdateRouteProgress(string note)
        {
            const string prefix = "Route ";
            if (string.IsNullOrEmpty(note) ||
                !note.StartsWith(prefix, StringComparison.Ordinal))
            {
                return;
            }

            var separator = note.IndexOf('/');
            if (separator <= prefix.Length)
            {
                return;
            }
            int step;
            if (!int.TryParse(note.Substring(prefix.Length,
                                             separator - prefix.Length),
                              out step) ||
                step < 1 || step > Steps.Count)
            {
                return;
            }
            CurrentStep = step - 1;
            Status = note;
        }

        public void RefreshTarget()
        {
            if (Steps.Count == 0)
            {
                Target = "no channel assigned";
                TargetBrush = RowSync.Offline;
                return;
            }

            var targets = new List<string>();
            foreach (var step in Steps)
            {
                var channel = step.ChannelName.Length > 0
                    ? "#" + step.ChannelName
                    : step.ChannelId;
                targets.Add(step.GuildName.Length > 0
                    ? channel + " · " + step.GuildName
                    : channel);
            }
            Target = string.Join("  →  ", targets.ToArray());
            TargetBrush = RowSync.Accent;
        }

        public void Absorb(RouteRow other)
        {
            Initial = other.Initial;
            Avatar = other.Avatar;
            InitialInk = other.InitialInk;
            Name = other.Name;
            Target = other.Target;
            TargetBrush = other.TargetBrush;
            Status = other.Status;
            Steps = new List<RouteStep>(other.Steps);
            Mode = other.Mode;
            CurrentStep = other.CurrentStep;
            Raise(nameof(ProgressText));
        }
    }

    public sealed class RouteStep
    {
        public string GuildId { get; private set; }
        public string GuildName { get; private set; }
        public string ChannelId { get; private set; }
        public string ChannelName { get; private set; }

        public RouteStep(string guildId, string guildName,
                         string channelId, string channelName)
        {
            GuildId = guildId ?? "";
            GuildName = guildName ?? "";
            ChannelId = channelId ?? "";
            ChannelName = channelName ?? "";
        }
    }

    /// <summary>A round server tile in the Mini Discord rail.</summary>
    public sealed class GuildTileRow : Notify
    {
        private string _name = "";
        private string _initial = "?";
        private string _sub = "";
        private string _icon = "";
        private bool _selected;
        private bool _here;
        private Visibility _visible = Visibility.Visible;

        public string Id { get; private set; }

        /// <summary>The server's picture hash, empty when it has none.</summary>
        public string Icon
        {
            get { return _icon; }
            set { Set(ref _icon, value ?? ""); }
        }

        /// <summary>Lets a page filter the list while typing instead of
        /// rebuilding it, which would throw the scroll position away.</summary>
        public Visibility Visible
        {
            get { return _visible; }
            set { Set(ref _visible, value); }
        }

        public string Name
        {
            get { return _name; }
            set { Set(ref _name, value); }
        }

        public string Initial
        {
            get { return _initial; }
            set { Set(ref _initial, value); }
        }

        public string Sub
        {
            get { return _sub; }
            set { Set(ref _sub, value); }
        }

        public Brush Avatar { get; set; }
        public Brush InitialInk { get; set; }

        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        /// <summary>At least one picked account is a member of this server.</summary>
        public bool Here
        {
            get { return _here; }
            set { Set(ref _here, value); }
        }

        public GuildTileRow(string id, string name)
        {
            Id = id;
            Name = name ?? "";
            Initial = Initials.Of(Name);
            Avatar = RowSync.Avatar(Name);
            InitialInk = RowSync.AvatarInk(Name);
        }

        public void Absorb(GuildTileRow other)
        {
            Name = other.Name;
            Initial = other.Initial;
            Sub = other.Sub;
            Icon = other.Icon;
            Selected = other.Selected;
        }
    }

    /// <summary>One reaction pill sitting under a message.</summary>
    public sealed class ReactionRow
    {
        public string Emoji { get; private set; }

        /// <summary>The emoji as Discord writes it: a character, or
        /// <c>&lt;:name:id&gt;</c> for a custom one.</summary>
        public string Markup { get; private set; }

        public string Count { get; private set; }
        public bool Mine { get; private set; }

        public ReactionRow(string emoji, string markup, int count, bool mine)
        {
            Emoji = emoji ?? "";
            Markup = string.IsNullOrEmpty(markup) ? Emoji : markup;
            Count = count > 1 ? count.ToString() : "";
            Mine = mine;
        }
    }

    /// <summary>
    /// One message in the Mini Discord list.
    ///
    /// A message is identified by its id and nothing else, so the list keeps
    /// its rows across state events and only the text inside them is pushed
    /// in again - otherwise an edit would scroll the channel back to today.
    /// </summary>
    public sealed class ChatMessageRow : Notify
    {
        private string _author = "";
        private string _initial = "?";
        private string _clock = "";
        private string _body = "";
        private Brush _avatar = RowSync.Idle;
        private Brush _ink = RowSync.Offline;
        private Visibility _edited = Visibility.Collapsed;
        private Visibility _hasReactions = Visibility.Collapsed;
        private Visibility _hasReply = Visibility.Collapsed;
        private string _replySummary = "";
        private bool _self;
        private bool _selected;
        private string _signature = "";
        private string _files = "";

        public string Id { get; private set; }

        /// <summary>Highlighted because it is the message being reacted to.</summary>
        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        /// <summary>For the author's picture.</summary>
        public string AuthorId { get; private set; }
        public string AuthorAvatar { get; private set; }

        /// <summary>When the message was sent, for grouping runs of them.</summary>
        public DateTime When { get; private set; }

        /// <summary>Join/leave notices never group with a real message.</summary>
        public bool IsSystem { get; private set; }

        private bool _grouped;

        /// <summary>True when this is another message in a run by the same
        /// author: Discord then hides the picture and the name, and only the
        /// text is drawn under the first message of the run.</summary>
        public bool Grouped
        {
            get { return _grouped; }
            set
            {
                if (Set(ref _grouped, value))
                {
                    Raise("HeadVisible");
                    Raise("NameVisible");
                }
            }
        }

        public Visibility HeadVisible
        {
            get { return _grouped ? Visibility.Collapsed : Visibility.Visible; }
        }

        public Visibility NameVisible
        {
            get { return _grouped ? Visibility.Collapsed : Visibility.Visible; }
        }

        private static DateTime ParseWhen(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return DateTime.MinValue;
            }
            DateTime when;
            return DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                                     System.Globalization.DateTimeStyles.RoundtripKind,
                                     out when)
                ? when
                : DateTime.MinValue;
        }

        public System.Collections.ObjectModel.ObservableCollection<ReactionRow> Reactions { get; private set; }

        /// <summary>Files on the message: pictures drawn, the rest listed.</summary>
        public System.Collections.ObjectModel.ObservableCollection<AttachmentRow> Attachments { get; private set; }

        public ChatMessageRow(string id)
        {
            Id = id;
            Reactions = new System.Collections.ObjectModel.ObservableCollection<ReactionRow>();
            Attachments = new System.Collections.ObjectModel.ObservableCollection<AttachmentRow>();
        }

        public Visibility HasFiles
        {
            get { return Attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed; }
        }

        public string Author
        {
            get { return _author; }
            set { Set(ref _author, value); }
        }

        public string Initial
        {
            get { return _initial; }
            set { Set(ref _initial, value); }
        }

        public string Clock
        {
            get { return _clock; }
            set { Set(ref _clock, value); }
        }

        public string Body
        {
            get { return _body; }
            set { Set(ref _body, value); }
        }

        public Brush Avatar
        {
            get { return _avatar; }
            set { Set(ref _avatar, value); }
        }

        public Brush Ink
        {
            get { return _ink; }
            set { Set(ref _ink, value); }
        }

        public Visibility Edited
        {
            get { return _edited; }
            set { Set(ref _edited, value); }
        }

        public Visibility HasReactions
        {
            get { return _hasReactions; }
            set { Set(ref _hasReactions, value); }
        }

        public Visibility HasReply
        {
            get { return _hasReply; }
            set { Set(ref _hasReply, value); }
        }

        public string ReplySummary
        {
            get { return _replySummary; }
            set { Set(ref _replySummary, value); }
        }

        public bool Self
        {
            get { return _self; }
            set
            {
                if (Set(ref _self, value))
                {
                    Raise("MineVisible");
                }
            }
        }

        /// <summary>Only the account's own messages can be edited or deleted.</summary>
        public Visibility MineVisible
        {
            get { return _self ? Visibility.Visible : Visibility.Collapsed; }
        }

        public void Copy(ChatMessageState message)
        {
            Author = message.Author.Length > 0 ? message.Author : "unknown";
            Initial = Initials.Of(Author);
            Avatar = RowSync.Avatar(Author);
            Ink = RowSync.AvatarInk(Author);
            AuthorId = message.AuthorId ?? "";
            AuthorAvatar = message.AuthorAvatar ?? "";

            Body = message.Content.Length > 0
                ? message.Content
                : message.Attachments > 0
                    ? "(" + message.Attachments + " attachment" + (message.Attachments == 1 ? "" : "s") + ")"
                    : "(no text)";

            Clock = ClockOf(message.At);
            When = ParseWhen(message.At);
            IsSystem = message.System;
            Edited = message.Edited ? Visibility.Visible : Visibility.Collapsed;
            Self = message.Self;
            if (!string.IsNullOrEmpty(message.ReplyToId))
            {
                var who = message.ReplyAuthor.Length > 0 ? "@" + message.ReplyAuthor : "a message";
                var snippet = (message.ReplyContent ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                if (snippet.Length > 70)
                {
                    snippet = snippet.Substring(0, 67) + "...";
                }
                ReplySummary = snippet.Length > 0
                    ? "↩ " + who + ": " + snippet
                    : "↩ Replying to " + who;
                HasReply = Visibility.Visible;
            }
            else
            {
                ReplySummary = "";
                HasReply = Visibility.Collapsed;
            }

            // The files only change when the message does, so they are rebuilt
            // on a signature rather than on every state tick.
            var files = FilesOf(message);
            if (files != _files)
            {
                _files = files;
                Attachments.Clear();
                foreach (var file in message.Files)
                {
                    Attachments.Add(new AttachmentRow(file));
                }
                Raise("HasFiles");
            }

            // Reactions are a nested list, so they are only rebuilt when the
            // set actually moved - rebuilding every tick would flicker.
            var signature = SignatureOf(message);
            if (signature != _signature)
            {
                _signature = signature;
                Reactions.Clear();
                foreach (var reaction in message.Reactions)
                {
                    Reactions.Add(new ReactionRow(reaction.Emoji, reaction.Markup,
                                                  reaction.Count, reaction.Me));
                }
            }
            HasReactions = Reactions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Absorb(ChatMessageRow other)
        {
            Author = other.Author;
            Initial = other.Initial;
            Clock = other.Clock;
            Body = other.Body;
            Avatar = other.Avatar;
            Ink = other.Ink;
            AuthorId = other.AuthorId;
            AuthorAvatar = other.AuthorAvatar;
            Edited = other.Edited;
            HasReactions = other.HasReactions;
            Self = other.Self;
            When = other.When;
            IsSystem = other.IsSystem;
            _signature = other._signature;
            _files = other._files;

            Reactions.Clear();
            foreach (var reaction in other.Reactions)
            {
                Reactions.Add(reaction);
            }

            Attachments.Clear();
            foreach (var file in other.Attachments)
            {
                Attachments.Add(file);
            }
            Raise("HasFiles");
        }

        private static string FilesOf(ChatMessageState message)
        {
            var text = "";
            foreach (var file in message.Files)
            {
                text += file.Url + "|";
            }
            return text;
        }

        private static string SignatureOf(ChatMessageState message)
        {
            var text = "";
            foreach (var reaction in message.Reactions)
            {
                text += reaction.Markup + reaction.Count + (reaction.Me ? "!" : "") + "|";
            }
            return text;
        }

        /// <summary>An ISO timestamp as the local clock time Discord shows.</summary>
        private static string ClockOf(string iso)
        {
            if (string.IsNullOrEmpty(iso))
            {
                return "";
            }
            System.DateTime when;
            if (!System.DateTime.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
                                          System.Globalization.DateTimeStyles.RoundtripKind, out when))
            {
                return "";
            }
            return when.ToLocalTime().ToString("HH:mm");
        }
    }

    /// <summary>
    /// One file on a message.  A picture is drawn where it was posted; a video
    /// or a sound file cannot be played inside a list, so those are shown as a
    /// card with its name and size, and opened with the system player.
    /// </summary>
    public sealed class AttachmentRow
    {
        public string Name { get; private set; }
        public string Url { get; private set; }
        public string Kind { get; private set; }
        public string Size { get; private set; }

        public AttachmentRow(AttachmentState file)
        {
            Name = string.IsNullOrEmpty(file.Name) ? "file" : file.Name;
            Url = file.Url ?? "";
            Kind = string.IsNullOrEmpty(file.Kind) ? "file" : file.Kind;
            Size = file.SizeText;
        }

        public Visibility PictureVisible
        {
            get { return Kind == "image" ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility CardVisible
        {
            get { return Kind == "image" ? Visibility.Collapsed : Visibility.Visible; }
        }

        public string Icon
        {
            get
            {
                if (Kind == "video")
                {
                    return "\U0001F3AC";
                }
                if (Kind == "audio")
                {
                    return "\U0001F3B5";
                }
                return "\U0001F4C4";
            }
        }

        public string Line
        {
            get { return Name + "  ·  " + Size; }
        }
    }

    /// <summary>
    /// One person in a voice channel: their picture, their name, and whether
    /// they are muted.  Used by the Voice page and by the voice panel in Mini
    /// Discord, so both show the same faces before anyone joins.
    /// </summary>
    public sealed class VoiceMemberRow : Notify
    {
        private string _name = "";
        private string _initial = "?";
        private string _note = "";
        private Brush _avatar = RowSync.Idle;
        private Brush _ink = RowSync.Offline;
        private Visibility _noteVisible = Visibility.Collapsed;

        public string Id { get; private set; }
        public string AvatarHash { get; private set; }

        public VoiceMemberRow(VoiceMemberState member)
        {
            Id = member.Id ?? "";
            AvatarHash = member.AvatarHash ?? "";
            Name = member.Name ?? "";

            var note = "";
            if (member.SelfMute || member.Mute)
            {
                note = "muted";
            }
            if (member.SelfDeaf || member.Deaf)
            {
                note = note.Length == 0 ? "deafened" : note + " · deafened";
            }
            Note = note;
        }

        public string Name
        {
            get { return _name; }
            set
            {
                if (Set(ref _name, value))
                {
                    Initial = Initials.Of(value);
                    Avatar = RowSync.Avatar(value);
                    Ink = RowSync.AvatarInk(value);
                }
            }
        }

        public string Initial
        {
            get { return _initial; }
            private set { Set(ref _initial, value); }
        }

        public Brush Avatar
        {
            get { return _avatar; }
            private set { Set(ref _avatar, value); }
        }

        public Brush Ink
        {
            get { return _ink; }
            private set { Set(ref _ink, value); }
        }

        public string Note
        {
            get { return _note; }
            set
            {
                if (Set(ref _note, value))
                {
                    NoteVisible = value.Length > 0
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            }
        }

        public Visibility NoteVisible
        {
            get { return _noteVisible; }
            private set { Set(ref _noteVisible, value); }
        }
    }

    /// <summary>
    /// One account on the Voice page.
    ///
    /// It carries the little coloured box that sits over the picture: green
    /// when the account is in the server that is picked, amber when it is not
    /// - so sending an account to a channel it cannot even see is a mistake
    /// the page makes hard to commit.
    /// </summary>
    public sealed class VoiceAccountRow : Notify
    {
        private string _name = "";
        private string _initial = "?";
        private string _detail = "";
        private string _chip = "";
        private Brush _avatar = RowSync.Idle;
        private Brush _ink = RowSync.Offline;
        private Brush _chipTint = RowSync.WarnFill;
        private Brush _chipInk = RowSync.WarnInk;
        private Brush _dot = RowSync.Offline;
        private bool _checked;
        private Visibility _chipVisible = Visibility.Visible;
        private Visibility _visible = Visibility.Visible;

        public string Id { get; private set; }
        public string UserId { get; private set; }
        public string AvatarHash { get; private set; }

        /// <summary>How many servers the account is in, or -1 when unknown.</summary>
        public int ServerCount { get; private set; }

        public VoiceAccountRow(AccountState account)
        {
            Id = account.Id ?? "";
            UserId = account.UserId ?? "";
            AvatarHash = account.AvatarHash ?? "";
            ServerCount = account.Guilds == null ? -1 : account.Guilds.Count;
            Detail = !account.LoggedIn
                ? (account.Error.Length > 0 ? account.Error : "not connected")
                : account.InVoice
                    ? ("In " +
                      (string.IsNullOrEmpty(account.VoiceChannelName)
                          ? "voice"
                          : "#" + account.VoiceChannelName) +
                      (account.Playing ? " · playing" : ""))
                    : (account.Tag.Length > 0 ? account.Tag : "connected");
            Dot = account.LoggedIn ? RowSync.Online : RowSync.Offline;
            Name = account.Name.Length > 0 ? account.Name : account.Id;
        }

        public string Name
        {
            get { return _name; }
            set
            {
                if (Set(ref _name, value))
                {
                    Initial = Initials.Of(value);
                    Avatar = RowSync.Avatar(value);
                    Ink = RowSync.AvatarInk(value);
                }
            }
        }

        public string Initial
        {
            get { return _initial; }
            private set { Set(ref _initial, value); }
        }

        public string Detail
        {
            get { return _detail; }
            set { Set(ref _detail, value); }
        }

        public Brush Avatar
        {
            get { return _avatar; }
            private set { Set(ref _avatar, value); }
        }

        public Brush Ink
        {
            get { return _ink; }
            private set { Set(ref _ink, value); }
        }

        public Brush Dot
        {
            get { return _dot; }
            private set { Set(ref _dot, value); }
        }

        /// <summary>The little status dot, refreshed from a fresh snapshot.</summary>
        public void RefreshDot(Brush dot)
        {
            Dot = dot;
        }

        public bool Checked
        {
            get { return _checked; }
            set { Set(ref _checked, value); }
        }

        /// <summary>The line in the little box over the picture.</summary>
        public string Chip
        {
            get { return _chip; }
            private set { Set(ref _chip, value); }
        }

        /// <summary>Hidden while the search box is filtering this account out.</summary>
        public Visibility Visible
        {
            get { return _visible; }
            set { Set(ref _visible, value); }
        }

        public Brush ChipTint
        {
            get { return _chipTint; }
            private set { Set(ref _chipTint, value); }
        }

        public Brush ChipInk
        {
            get { return _chipInk; }
            private set { Set(ref _chipInk, value); }
        }

        public Visibility ChipVisible
        {
            get { return _chipVisible; }
            private set { Set(ref _chipVisible, value); }
        }

        /// <summary>
        /// Say where this account stands with the picked server:
        /// <paramref name="inServer"/> is null while no server is picked.
        /// </summary>
        public void FitInServer(bool? inServer, AccountState account = null,
                                string guildId = "", string channelId = "")
        {
            // Voice wins over the server line: an account that is already
            // sitting somewhere is the thing the user needs to see before
            // pressing Join, so they can skip it or move it deliberately.
            if (account != null && account.InVoice)
            {
                var same = account.VoiceGuildId == guildId &&
                           account.VoiceChannelId == channelId &&
                           channelId.Length > 0;
                var where = string.IsNullOrEmpty(account.VoiceChannelName)
                    ? "voice"
                    : "#" + account.VoiceChannelName;
                Chip = same
                    ? "already in this voice channel"
                    : "in " + where;
                ChipTint = same ? RowSync.GoodFill : RowSync.WarnFill;
                ChipInk = same ? RowSync.GoodInk : RowSync.Accent;
                return;
            }

            if (inServer == null)
            {
                Chip = ServerCount < 0
                    ? "in no server yet"
                    : "in " + ServerCount + " server" + (ServerCount == 1 ? "" : "s");
                ChipTint = RowSync.WarnFill;
                ChipInk = RowSync.WarnInk;
                return;
            }

            if (inServer.Value)
            {
                Chip = "in this server · not in voice";
                ChipTint = RowSync.GoodFill;
                ChipInk = RowSync.GoodInk;
            }
            else
            {
                Chip = "not in this server";
                ChipTint = RowSync.WarnFill;
                ChipInk = RowSync.WarnInk;
            }
        }
    }
}
