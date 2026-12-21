using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>
    /// İki scriptteki tüm tablo davranışları tek kontrolde: durum çipleri, filtre, sıralama, kolon göster/gizle,
    /// kopyalama (Ctrl+C hücreler, Ctrl+Shift+C satırlar + başlık), sağ tık menüsü, çift tık / Enter -> Cihaz Kartı.
    /// </summary>
    public partial class ResultGrid : UserControl
    {
        public static readonly DependencyProperty ViewProperty = DependencyProperty.Register(
            "View", typeof(ResultView), typeof(ResultGrid), new PropertyMetadata(null, (d, e) => ((ResultGrid)d).OnViewChanged()));

        private static readonly BooleanToVisibilityConverter BoolToVis = new BooleanToVisibilityConverter();
        private DataGridColumn _menuColumn;
        private ResultRow _menuRow;

        public ResultView View
        {
            get { return (ResultView)GetValue(ViewProperty); }
            set { SetValue(ViewProperty, value); }
        }

        public ResultGrid()
        {
            InitializeComponent();
            Data.Sorting += OnSorting;
            Data.SelectedCellsChanged += (s, e) => PushSelection();
            Data.MouseDoubleClick += OnDoubleClick;
            Data.PreviewKeyDown += OnKeyDown;
            Data.PreviewMouseRightButtonDown += OnRightDown;
            Data.ContextMenuOpening += OnMenuOpening;
            // Model (ResultView) ekrandan uzun yaşar: kontrol ekrandan kalkınca model olayından ayrılmazsa her ekran geçişinde
            // bir tablo kontrolü bellekte kalır. Abonelik yalnız kontrol yüklüyken tutulur.
            Loaded += (s, e) => { Hook(View); OnModelSelectionChanged(this, EventArgs.Empty); };   // ayrıyken model seçimi boşaldıysa grid de bırakır
            Unloaded += (s, e) => Hook(null);
        }

        private void Hook(ResultView v)
        {
            if (ReferenceEquals(_hooked, v)) return;
            if (_hooked != null) _hooked.SelectionChanged -= OnModelSelectionChanged;
            _hooked = v;
            if (v != null) v.SelectionChanged += OnModelSelectionChanged;
        }

        private ResultView _hooked;
        private bool _syncing;

        /// <summary>Model seçimi boşalttıysa (tablo temizlendi / satır silindi / süzgeç) grid'deki seçim ve odak satırı da bırakılır.</summary>
        private void OnModelSelectionChanged(object sender, EventArgs e)
        {
            if (_syncing || View == null || View.SelectedRows.Count > 0 || Data.SelectedCells.Count == 0) return;
            _syncing = true;
            try { Data.UnselectAllCells(); Data.CurrentCell = new DataGridCellInfo(); }
            finally { _syncing = false; }
        }

        private void OnViewChanged()
        {
            var v = View;
            Hook(IsLoaded ? v : null);   // yüklenmemişse Loaded'da bağlanır
            Root.DataContext = v;
            Data.Columns.Clear();
            Data.ItemsSource = null;
            ColumnsList.ItemsSource = null;
            if (v == null) return;
            foreach (var c in v.Columns)
            {
                var col = new DataGridTextColumn
                {
                    Header = c.Header,
                    Binding = new Binding("[" + c.Key + "]") { Mode = BindingMode.OneWay },
                    Width = new DataGridLength(c.Width),
                    SortMemberPath = c.Key,
                    CanUserSort = true
                };
                var es = new Style(typeof(TextBlock));
                es.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                es.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("[" + c.Key + "]") { Mode = BindingMode.OneWay }));
                col.ElementStyle = es;
                BindingOperations.SetBinding(col, DataGridColumn.VisibilityProperty, new Binding("IsVisible") { Source = c, Converter = BoolToVis });
                Data.Columns.Add(col);
            }
            Data.ItemsSource = v.View;
            ColumnsList.ItemsSource = v.Columns.Where(c => !c.Hidden).ToList();
        }

        private void Columns_Click(object sender, RoutedEventArgs e) { ColumnsPopup.IsOpen = true; }

        private void OnSorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            if (View == null) return;
            var dir = e.Column.SortDirection != ListSortDirection.Ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
            foreach (var c in Data.Columns) if (!ReferenceEquals(c, e.Column)) c.SortDirection = null;
            e.Column.SortDirection = dir;
            View.Sort(e.Column.SortMemberPath, dir);
        }

        private void PushSelection()
        {
            if (View == null || _syncing) return;
            var rows = new List<ResultRow>();
            var seen = new HashSet<ResultRow>();
            foreach (var ci in Data.SelectedCells)
            {
                var r = ci.Item as ResultRow;
                if (r != null && seen.Add(r)) rows.Add(r);
            }
            View.SelectedRows = rows;
        }

        private ResultRow CurrentRow()
        {
            var r = Data.CurrentItem as ResultRow;
            if (r != null) return r;
            return View != null && View.SelectedRows.Count > 0 ? View.SelectedRows[0] : null;
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var dep = e.OriginalSource as DependencyObject;
            var row = FindParent<DataGridRow>(dep);
            if (row == null) return;
            var r = row.Item as ResultRow;
            if (r != null) OpenCard(r);
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                var r = CurrentRow();
                if (r != null) OpenCard(r);
                e.Handled = true;
            }
            else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                CopyRows(true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Data.UnselectAllCells();
            }
        }

        private void OnRightDown(object sender, MouseButtonEventArgs e)
        {
            var dep = e.OriginalSource as DependencyObject;
            var cell = FindParent<DataGridCell>(dep);
            _menuColumn = cell != null ? cell.Column : null;
            _menuRow = cell != null ? cell.DataContext as ResultRow : null;
            if (cell != null && !cell.IsSelected)
            {
                Data.UnselectAllCells();
                cell.IsSelected = true;
                try { Data.CurrentCell = new DataGridCellInfo(cell); } catch { }
            }
        }

        private void OpenCard(ResultRow r)
        {
            string host = HostName.IsValid(r.Hostname) ? r.Hostname : r["SourceHost"];
            if (HostName.IsValid(host) && AppHost.Current.Main != null) AppHost.Current.Main.OpenCard(host);
        }

        private List<DataGridColumn> VisibleColumns()
        {
            return Data.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).ToList();
        }

        private void CopyRows(bool header)
        {
            if (View == null) return;
            var cols = VisibleColumns();
            var keys = cols.Select(c => c.SortMemberPath).ToList();
            var sb = new StringBuilder();
            if (header) sb.AppendLine(string.Join("\t", cols.Select(c => Convert.ToString(c.Header))));
            var sel = new HashSet<ResultRow>(View.SelectedRows);
            foreach (var r in View.View.Cast<ResultRow>().Where(sel.Contains))
                sb.AppendLine(string.Join("\t", keys.Select(k => r[k].Replace("\t", " ").Replace("\r", " ").Replace("\n", " "))));
            Ui.CopyText(sb.ToString());
        }

        private void OnMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var menu = Data.ContextMenu;
            if (menu == null) { menu = new ContextMenu(); Data.ContextMenu = menu; }
            menu.Items.Clear();
            var v = View;
            if (v == null) { e.Handled = true; return; }
            var entries = new List<MenuEntry>();
            var hosts = v.SelectedHosts;
            entries.Add(new MenuEntry { Header = "Cihaz Kartı (çift tık / Enter)", Bold = true, Execute = () => { var r = _menuRow ?? CurrentRow(); if (r != null) OpenCard(r); } });
            entries.Add(new MenuEntry { Header = "Hücre değerini göster", Execute = ShowCell });
            entries.Add(MenuEntry.Sep());
            entries.Add(new MenuEntry { Header = "Seçili hücreleri kopyala (Ctrl+C)", Execute = () => ApplicationCommands.Copy.Execute(null, Data) });
            entries.Add(new MenuEntry { Header = "Seçili satırları kopyala (başlıkla, Ctrl+Shift+C)", Execute = () => CopyRows(true) });
            entries.Add(new MenuEntry { Header = "Bu sütunu kopyala", Execute = CopyColumn });
            entries.Add(new MenuEntry { Header = "Hostname listesini kopyala", Execute = () => Ui.CopyText(string.Join(Environment.NewLine, hosts.Count > 0 ? hosts : v.View.Cast<ResultRow>().Select(r => r.Hostname).Where(HostName.IsValid).Distinct(StringComparer.OrdinalIgnoreCase))) });
            entries.Add(MenuEntry.Sep());
            entries.Add(new MenuEntry { Header = "Seçilileri Hedeflere ekle", Execute = () => AppHost.Current.Targets.AddHosts(hosts) });
            entries.Add(new MenuEntry { Header = "Hedefleri bu seçimle değiştir", Execute = () => AppHost.Current.Targets.ReplaceHosts(hosts) });
            if (v.ContextMenuBuilder != null)
            {
                var extra = v.ContextMenuBuilder();
                if (extra != null && extra.Count > 0) { entries.Add(MenuEntry.Sep()); entries.AddRange(extra); }
            }
            if (AppHost.Current.Main != null)
            {
                var g = AppHost.Current.Main.GlobalMenu(v);
                if (g.Count > 0) { entries.Add(MenuEntry.Sep()); entries.AddRange(g); }
            }
            foreach (var m in entries) menu.Items.Add(Build(m));
        }

        private static object Build(MenuEntry m)
        {
            if (m.Separator) return new Separator();
            var mi = new MenuItem { Header = m.Header };
            if (m.Bold) mi.FontWeight = FontWeights.SemiBold;
            if (m.Children != null)
            {
                foreach (var c in m.Children) mi.Items.Add(Build(c));
                if (m.Children.Count == 0) mi.IsEnabled = false;
            }
            else if (m.Execute != null)
            {
                var a = m.Execute;
                mi.Click += (s, e) =>
                {
                    try { a(); } catch (Exception ex) { Ui.ErrorEx("Beklenmeyen hata", ex); }
                };
            }
            else mi.IsEnabled = false;
            return mi;
        }

        private void ShowCell()
        {
            var r = _menuRow ?? CurrentRow();
            var col = _menuColumn ?? (Data.CurrentCell.Column);
            if (r == null || col == null) return;
            Ui.ShowText(Convert.ToString(col.Header) + ": " + r.Hostname, r[col.SortMemberPath]);
        }

        private void CopyColumn()
        {
            var col = _menuColumn ?? Data.CurrentCell.Column;
            if (col == null || View == null) return;
            var sel = new HashSet<ResultRow>(View.SelectedRows);
            var rows = View.View.Cast<ResultRow>().Where(r => sel.Count <= 1 || sel.Contains(r));
            Ui.CopyText(string.Join(Environment.NewLine, rows.Select(r => r[col.SortMemberPath])));
        }

        private static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T))
            {
                if (d is Visual || d is System.Windows.Media.Media3D.Visual3D) d = VisualTreeHelper.GetParent(d);
                else d = LogicalTreeHelper.GetParent(d);
            }
            return d as T;
        }
    }
}
