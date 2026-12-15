using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Alvoxa
{
    /// <summary>
    /// One card on the Routing blueprint.  Accounts and servers are the two
    /// kinds; a server owns the voice-channel ports an account can be wired
    /// to.  The view keeps the visual elements here so a drag can repaint the
    /// wires without walking the visual tree again.
    /// </summary>
    public sealed class BlueprintNode
    {
        public string Id = "";
        public string Kind = "account";       // account | server
        public string AccountId = "";
        public string GuildId = "";
        public string GuildName = "";
        public string GuildIcon = "";

        public double X;
        public double Y;
        public double Width = 252;
        public double Height = 210;

        public FrameworkElement View;
        public Border Header;
        public Border Shell;
        public TextBlock Status;
        public Ellipse OutputPort;
        public Ellipse OutputDot;
        public AvatarImage Picture;
        public StackPanel Body;
        public StackPanel ChannelPanel;
        public ScrollViewer ChannelScroll;
        public CheckBox JoinableBox;
        public TextBlock ChannelSummary;
        public ComboBox ModeBox;
        public TextBox IntervalBox;
        public TextBox RepeatBox;
        public TextBox SoundBox;
        public Grid SoundRow;
        public TextBlock Explain;
        public TextBlock RouteSummary;
        public TextBlock Check;

        /// <summary>Only show the channels this account may actually connect to.</summary>
        public bool JoinableOnly;

        /// <summary>The logic this card had before the last change, so an undo
        /// entry can be corrected to the value the user is undoing <em>to</em>.</summary>
        public string LastMode = "stay";

        /// <summary>Guards against two loads of the same server at once.</summary>
        public bool Loading;

        public List<BlueprintChannel> Channels = new List<BlueprintChannel>();
        public List<BlueprintWire> Wires = new List<BlueprintWire>();

        // -- logic box (Kind == "box") ---------------------------------
        //
        // A logic box is a third-party card that sits on the blueprint and
        // changes how the accounts dropped on it start their routes:
        //   together - all at once, in step
        //   random   - each account begins at a different channel on its route
        //   stagger  - one after another, BoxDelay seconds apart
        //   music    - the account plays its own track from the Music page
        public string BoxMode = "random";
        public double BoxDelay = 3.0;
        public List<string> Members = new List<string>();

        /// <summary>When set, the box rules every account wired into this
        /// server, instead of only the speakers dropped on it by hand.</summary>
        public string BoxGuildId = "";
        public string BoxGuildName = "";

        public ComboBox BoxModeBox;
        public TextBox BoxDelayBox;
        public StackPanel MemberPanel;
        public TextBlock BoxSummary;
        public TextBlock BoxTargetText;

        public string Mode
        {
            get
            {
                var item = ModeBox == null ? null : ModeBox.SelectedItem as ComboBoxItem;
                return item == null ? "stay" : (string)item.Tag;
            }
        }

        public double Interval
        {
            get
            {
                double value;
                return IntervalBox != null &&
                       double.TryParse(IntervalBox.Text, out value) &&
                       !double.IsNaN(value) && !double.IsInfinity(value)
                    ? value
                    : 5.0;
            }
        }

        public int Repeat
        {
            get
            {
                int value;
                return RepeatBox != null && int.TryParse(RepeatBox.Text, out value)
                    ? value
                    : 1;
            }
        }

        public string Sound
        {
            get { return SoundBox == null ? "" : SoundBox.Text.Trim(); }
        }
    }

    /// <summary>A voice channel inside a server node, with its input port.</summary>
    public sealed class BlueprintChannel
    {
        public string GuildId = "";
        public string GuildName = "";
        public string ChannelId = "";
        public string ChannelName = "";

        /// <summary>True when the account may connect, false when it may not,
        /// null when the engine could not tell.</summary>
        public bool? CanJoin;

        public int Members;
        public int Limit;

        public Ellipse InputPort;
        public Border Row;
        public TextBlock OrderBadge;
        public TextBlock Detail;

        public bool Joinable
        {
            get
            {
                if (CanJoin == false)
                {
                    return false;
                }
                return !(Limit > 0 && Members >= Limit);
            }
        }
    }

    /// <summary>One drawn line: an account output feeding a channel input.</summary>
    public sealed class BlueprintWire
    {
        public BlueprintNode From;
        public BlueprintChannel To;

        /// <summary>The visible curve.</summary>
        public Path Line;

        /// <summary>A fat transparent copy so the thin line is easy to click.</summary>
        public Path Hit;

        /// <summary>The draggable points that bend the line.</summary>
        public List<Ellipse> Handles = new List<Ellipse>();

        /// <summary>Kept for older saves; the first bend point.</summary>
        public Ellipse Handle;

        public int Order;

        /// <summary>curve | straight | elbow</summary>
        public string Style = "curve";

        /// <summary>Absolute board positions of the extra bend points, in
        /// order from the account to the channel.  Empty means "one natural
        /// curve"; one point is the classic single-handle bend.</summary>
        public List<Point> Bends = new List<Point>();

        /// <summary>How far the middle of the line is pulled away from its
        /// natural shape, in board pixels (legacy single-bend form).</summary>
        public double BendX;
        public double BendY;
    }

    /// <summary>Identifies one handle of one wire for the drag handlers.</summary>
    public sealed class WireHandleRef
    {
        public BlueprintWire Wire;
        public int Index;
    }
}
