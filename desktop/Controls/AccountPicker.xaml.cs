using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// The shared "pick some accounts" list.
    ///
    /// It keeps its own tick boxes so a selection survives the state events
    /// that arrive while you are reading it, and it rebuilds its rows only
    /// when the set of accounts actually changes (otherwise the scrollbar
    /// would jump back to the top roughly once a second).
    /// </summary>
    public partial class AccountPicker : UserControl
    {
        /// <summary>Raised by the per-row buttons: ("connect"|"edit"|"remove", account id).</summary>
        public event Action<string, string> Action;

        /// <summary>Raised whenever the tick boxes change, so a page can react
        /// without waiting for the next state snapshot.</summary>
        public event Action SelectionChanged;

        public static readonly DependencyProperty ShowActionsProperty =
            DependencyProperty.Register(
                "ShowActions",
                typeof(bool),
                typeof(AccountPicker),
                new PropertyMetadata(false));

        /// <summary>Hide the tick boxes when the page uses the list as a
        /// plain "pick one account" rail (the DM page does).  The row is the
        /// click target, exactly like Discord's account switcher.</summary>
        public static readonly DependencyProperty ShowChecksProperty =
            DependencyProperty.Register(
                "ShowChecks",
                typeof(bool),
                typeof(AccountPicker),
                new PropertyMetadata(true));

        private readonly ObservableCollection<AccountRow> _rows = new ObservableCollection<AccountRow>();
        private readonly HashSet<string> _ticked = new HashSet<string>();
        private readonly List<AccountState> _accounts = new List<AccountState>();

        private Func<AccountState, bool> _filter;
        private string _term = "";
        private bool _single;

        public AccountPicker()
        {
            InitializeComponent();
            List.ItemsSource = _rows;
            Search.TextChanged += delegate { _term = Search.Text.Trim().ToLowerInvariant(); Rebuild(); };
            List.SelectionChanged += OnListSelectionChanged;
        }

        /// <summary>One at a time - Live Listen drives a single account.</summary>
        public bool SingleSelect
        {
            get { return _single; }
            set
            {
                _single = value;
                Bulk.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        public bool ShowActions
        {
            get { return (bool)GetValue(ShowActionsProperty); }
            set { SetValue(ShowActionsProperty, value); }
        }

        public bool ShowChecks
        {
            get { return (bool)GetValue(ShowChecksProperty); }
            set { SetValue(ShowChecksProperty, value); }
        }

        public string Placeholder
        {
            get { return Search.Tag as string; }
            set { Search.Tag = value; }
        }

        public string StatusNote
        {
            get { return StatusNoteText.Text; }
            set { StatusNoteText.Text = value ?? ""; }
        }

        public void SetEmptyWording(string message)
        {
            Empty.Text = string.IsNullOrEmpty(message) ? "No accounts to show." : message;
        }

        /// <summary>Drive the list from a fresh state snapshot.</summary>
        public void Apply(EngineState state)
        {
            _accounts.Clear();
            if (state != null)
            {
                _accounts.AddRange(state.Accounts);
            }

            var alive = new HashSet<string>();
            foreach (var account in _accounts)
            {
                alive.Add(account.Id);
            }
            _ticked.RemoveWhere(id => !alive.Contains(id));

            Rebuild();
        }

        /// <summary>Only show accounts the caller is interested in.</summary>
        public void SetFilter(Func<AccountState, bool> filter)
        {
            _filter = filter;
            Rebuild();
        }

        /// <summary>The ticked accounts, in the order they are shown.</summary>
        public List<string> CheckedIds()
        {
            var ids = new List<string>();
            foreach (var row in _rows)
            {
                // Read the durable tick set, not the row: a virtualised list
                // tears its containers down while scrolling, and a two-way
                // check box used to write "false" back into an off-screen row.
                if (_ticked.Contains(row.Id))
                {
                    ids.Add(row.Id);
                }
            }
            return ids;
        }

        public string[] CheckedIdArray()
        {
            return CheckedIds().ToArray();
        }

        /// <summary>The one account, in single-select mode.</summary>
        public string SelectedId
        {
            get
            {
                foreach (var row in _rows)
                {
                    if (_ticked.Contains(row.Id))
                    {
                        return row.Id;
                    }
                }
                return "";
            }
        }

        public int VisibleCount
        {
            get { return _rows.Count; }
        }

        // -- internals ---------------------------------------------------

        private void Rebuild()
        {
            var fresh = new List<AccountRow>();
            foreach (var account in _accounts)
            {
                if (_filter != null && !_filter(account))
                {
                    continue;
                }
                if (_term.Length > 0)
                {
                    var haystack = ((account.Name ?? "") + " " + (account.Tag ?? "") + " " +
                                    (account.VoiceChannelName ?? "")).ToLowerInvariant();
                    if (haystack.IndexOf(_term, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                }
                fresh.Add(AccountRow.From(account, _ticked.Contains(account.Id)));
            }

            RowSync.Apply(_rows, fresh, row => row.Id, (current, next) => current.Absorb(next));
            UpdateCount();
        }

        private void UpdateCount()
        {
            var picked = 0;
            foreach (var row in _rows)
            {
                if (_ticked.Contains(row.Id))
                {
                    picked++;
                }
            }
            CountText.Text = picked == 0 ? "nothing picked" : picked + " picked";
            Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>User clicked one tick box. Only a real click reaches
        /// here, so scrolling can never silently untick an account.</summary>
        private void RowToggled(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null)
            {
                return;
            }
            var box = sender as CheckBox;
            var wanted = box == null || box.IsChecked == true;
            SetRowSelected(row, wanted);
        }

        /// <summary>
        /// The whole row is a click target, not just the little box.  Account
        /// lists are long and the check box is a small hit area, so clicking
        /// the name, picture or blank space toggles the same tick.  Buttons
        /// and the check box itself keep their own behaviour.
        /// </summary>
        private void RowClicked(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<ButtonBase>(source) != null ||
                FindAncestor<ScrollBar>(source) != null)
            {
                return;
            }
            var item = FindAncestor<ListBoxItem>(source);
            var row = item == null ? null : item.DataContext as AccountRow;
            if (row == null)
            {
                return;
            }

            if (_single)
            {
                // A single-select rail must always keep one account picked;
                // clicking the selected row again leaves it selected.
                if (!_ticked.Contains(row.Id))
                {
                    SetRowSelected(row, true);
                }
            }
            else
            {
                SetRowSelected(row, !_ticked.Contains(row.Id));
            }
            e.Handled = true;
        }

        private void SetRowSelected(AccountRow row, bool wanted)
        {
            if (_single && wanted)
            {
                foreach (var other in _rows)
                {
                    if (!ReferenceEquals(other, row))
                    {
                        other.Selected = false;
                        _ticked.Remove(other.Id);
                    }
                }
            }
            row.Selected = wanted;
            if (wanted)
            {
                _ticked.Add(row.Id);
            }
            else
            {
                _ticked.Remove(row.Id);
            }
            UpdateCount();
            Notify();
        }

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                var match = node as T;
                if (match != null)
                {
                    return match;
                }
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : (node is ContentElement
                        ? ContentOperations.GetParent((ContentElement)node)
                        : null);
            }
            return null;
        }

        private void Notify()
        {
            var handler = SelectionChanged;
            if (handler != null)
            {
                handler();
            }
        }

        private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_single)
            {
                return;
            }
            var row = List.SelectedItem as AccountRow;
            if (row != null && !_ticked.Contains(row.Id))
            {
                foreach (var other in _rows)
                {
                    if (!ReferenceEquals(other, row))
                    {
                        other.Selected = false;
                        _ticked.Remove(other.Id);
                    }
                }
                row.Selected = true;
                _ticked.Add(row.Id);
                UpdateCount();
                Notify();
            }
        }

        private void SelectAll(object sender, RoutedEventArgs e)
        {
            TickAll();
        }

        /// <summary>Tick every account currently on screen - used by the
        /// pages that want to offer "all of them" without a second list.</summary>
        public void TickAll()
        {
            foreach (var row in _rows)
            {
                // The tick has to be recorded here as well as on the row.  The
                // list is virtualised: a row that is scrolled out of view has no
                // check box, so its Checked event never fires and the selection
                // was quietly lost on the next state push - that is why "All"
                // only covered what happened to be visible.
                _ticked.Add(row.Id);
                row.Selected = true;
            }
            UpdateCount();
            Notify();
        }

        public void SetTicked(IEnumerable<string> ids)
        {
            var wanted = new HashSet<string>(ids ?? new string[0]);
            _ticked.Clear();
            foreach (var row in _rows)
            {
                var selected = wanted.Contains(row.Id);
                if (selected)
                {
                    _ticked.Add(row.Id);
                }
                row.Selected = selected;
            }
            UpdateCount();
            Notify();
        }

        /// <summary>Pick exactly one account by id - used by the DM account
        /// rail and the switch-accounts popup, where the row is the click
        /// target and there is no check box to drive.</summary>
        public void SelectOnly(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return;
            }
            _ticked.Clear();
            _ticked.Add(id);
            foreach (var row in _rows)
            {
                row.Selected = row.Id == id;
            }
            UpdateCount();
            Notify();
        }

        /// <summary>
        /// Tick the first account, for the pages that drive one account and
        /// would otherwise open with an empty selection and a dead button.
        /// </summary>
        public void SelectFirst()
        {
            if (SelectedId.Length > 0 || _rows.Count == 0)
            {
                return;
            }
            _rows[0].Selected = true;
            _ticked.Add(_rows[0].Id);
            UpdateCount();
            Notify();
        }

        /// <summary>
        /// Select the first online account already in voice, falling back to
        /// the first online account. Shared playback uses this on first open
        /// so an arbitrary offline account is not silently selected.
        /// </summary>
        public void SelectPreferredVoiceAccount(bool replace = false)
        {
            if (_rows.Count == 0)
            {
                return;
            }

            AccountState preferred = null;
            foreach (var account in _accounts)
            {
                if (account.LoggedIn && account.InVoice)
                {
                    preferred = account;
                    break;
                }
            }
            if (preferred == null)
            {
                foreach (var account in _accounts)
                {
                    if (account.LoggedIn)
                    {
                        preferred = account;
                        break;
                    }
                }
            }

            AccountRow row = null;
            if (preferred != null)
            {
                foreach (var candidate in _rows)
                {
                    if (candidate.Id == preferred.Id)
                    {
                        row = candidate;
                        break;
                    }
                }
            }
            if (row == null)
            {
                row = _rows[0];
            }
            if (SelectedId.Length == 0 || (replace && SelectedId != row.Id))
            {
                SelectOnly(row.Id);
            }
        }

        private void SelectNone(object sender, RoutedEventArgs e)
        {
            foreach (var row in _rows)
            {
                row.Selected = false;
            }
            _ticked.Clear();
            UpdateCount();
            Notify();
        }

        private void RowConnect(object sender, RoutedEventArgs e)
        {
            Raise("connect", sender);
        }

        private void RowEdit(object sender, RoutedEventArgs e)
        {
            Raise("edit", sender);
        }

        private void RowRemove(object sender, RoutedEventArgs e)
        {
            Raise("remove", sender);
        }

        private void Raise(string what, object sender)
        {
            var row = RowOf(sender);
            var handler = Action;
            if (row != null && handler != null)
            {
                handler(what, row.Id);
            }
        }

        private static AccountRow RowOf(object sender)
        {
            var element = sender as FrameworkElement;
            return element == null ? null : element.DataContext as AccountRow;
        }
    }
}
