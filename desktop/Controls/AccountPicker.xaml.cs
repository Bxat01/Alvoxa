using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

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
                if (row.Selected)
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
                    if (row.Selected)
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
                if (row.Selected)
                {
                    picked++;
                }
            }
            CountText.Text = picked == 0 ? "nothing picked" : picked + " picked";
            Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RowChecked(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null)
            {
                return;
            }
            if (_single)
            {
                foreach (var other in _rows)
                {
                    if (!ReferenceEquals(other, row))
                    {
                        other.Selected = false;
                    }
                }
                _ticked.Clear();
            }
            _ticked.Add(row.Id);
            UpdateCount();
            Notify();
        }

        private void RowUnchecked(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null)
            {
                return;
            }
            _ticked.Remove(row.Id);
            UpdateCount();
            Notify();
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
            if (row != null && !row.Selected)
            {
                row.Selected = true;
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
                row.Selected = true;
            }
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
