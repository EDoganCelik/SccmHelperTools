using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SccmTool.Core;

namespace SccmTool.App
{
    public partial class DistPointsView : UserControl
    {
        // sağ tıklanan hücre (menü açılmadan önce yakalanır)
        private DataGridColumn _col;
        private object _item;

        public DistPointsView()
        {
            InitializeComponent();
            AddHandler(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler(OnRightDown), true);
        }

        /// <summary>Sağ tık: hücreyi hatırla; satır seçili değilse onu seç (menü tıklanan satıra uygulanır).</summary>
        private void OnRightDown(object sender, MouseButtonEventArgs e)
        {
            _col = null;
            _item = null;
            DataGridCell cell = null;
            var d = e.OriginalSource as DependencyObject;
            while (d != null && !(d is DataGrid))
            {
                if (cell == null) cell = d as DataGridCell;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            var grid = d as DataGrid;
            if (grid == null || cell == null) return;
            _col = cell.Column;
            _item = cell.DataContext;
            var row = DataGridRow.GetRowContainingElement(cell);
            if (row != null && !row.IsSelected)
            {
                grid.UnselectAll();
                row.IsSelected = true;
            }
        }

        private static T Target<T>(object sender) where T : class
        {
            var mi = sender as MenuItem;
            var cm = mi != null ? mi.Parent as ContextMenu : null;
            return cm != null ? cm.PlacementTarget as T : null;
        }

        private static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        private static string CellText(DataGridColumn c, object item)
        {
            try
            {
                var v = c.OnCopyingCellClipboardContent(item);
                if (v is bool) return (bool)v ? "Evet" : "Hayır";
                return Clean(Convert.ToString(v, CultureInfo.CurrentCulture));
            }
            catch { return ""; }
        }

        /// <summary>Görünen ve kopyalanabilir sütunlar, ekrandaki sırayla.</summary>
        private static List<DataGridColumn> Columns(DataGrid g)
        {
            return g.Columns.Where(c => c.Visibility == Visibility.Visible && (!(c is DataGridTemplateColumn) || c.ClipboardContentBinding != null))
                    .OrderBy(c => c.DisplayIndex).ToList();
        }

        /// <summary>Seçili satırlar ekrandaki sırayla; seçim yoksa tüm satırlar.</summary>
        private static List<object> Rows(DataGrid g, bool all)
        {
            var items = g.Items.Cast<object>().Where(i => i != CollectionView.NewItemPlaceholder).ToList();
            if (all || g.SelectedItems.Count == 0) return items;
            var sel = new HashSet<object>(g.SelectedItems.Cast<object>());
            return items.Where(sel.Contains).ToList();
        }

        private static void Put(string text, string what)
        {
            Ui.CopyText(text);
            var h = AppHost.Current;
            if (h != null) h.Status(what + " panoya kopyalandı.");
        }

        private void CopyCell_Click(object sender, RoutedEventArgs e)
        {
            var g = Target<DataGrid>(sender);
            if (g == null) return;
            var col = _col ?? g.CurrentColumn;
            var item = _item ?? g.SelectedItem;
            if (col == null || item == null) { Ui.Info("Kopyalanacak hücreye sağ tıklayın."); return; }
            Put(CellText(col, item), "Hücre");
        }

        private void CopyColumn_Click(object sender, RoutedEventArgs e)
        {
            var g = Target<DataGrid>(sender);
            if (g == null) return;
            var col = _col ?? g.CurrentColumn;
            if (col == null) { Ui.Info("Kopyalanacak sütundaki bir hücreye sağ tıklayın."); return; }
            var rows = Rows(g, false);
            Put(string.Join("\r\n", rows.Select(r => CellText(col, r)).Where(t => t.Length > 0)), rows.Count + " satırın '" + col.Header + "' değeri");
        }

        private void CopyRows_Click(object sender, RoutedEventArgs e) { CopyTable(Target<DataGrid>(sender), false); }
        private void CopyAll_Click(object sender, RoutedEventArgs e) { CopyTable(Target<DataGrid>(sender), true); }

        /// <summary>Sekmeyle ayrılmış, başlıklı metin (Excel'e yapıştırılabilir); hücreler formül enjeksiyonuna karşı korunur.</summary>
        private static void CopyTable(DataGrid g, bool all)
        {
            if (g == null) return;
            var cols = Columns(g);
            var rows = Rows(g, all);
            if (rows.Count == 0) { Ui.Info("Kopyalanacak satır yok."); return; }
            var lines = new List<string> { string.Join("\t", cols.Select(c => Clean(Convert.ToString(c.Header, CultureInfo.CurrentCulture)))) };
            lines.AddRange(rows.Select(r => string.Join("\t", cols.Select(c => CellSanitizer.Protect(CellText(c, r))))));
            Put(string.Join("\r\n", lines), rows.Count + " satır");
        }

        private void CopyListSelected_Click(object sender, RoutedEventArgs e)
        {
            var lb = Target<ListBox>(sender);
            if (lb == null) return;
            var sel = new HashSet<object>(lb.SelectedItems.Cast<object>());
            var lines = lb.Items.Cast<object>().Where(i => sel.Count == 0 || sel.Contains(i)).Select(i => Convert.ToString(i, CultureInfo.CurrentCulture)).ToList();
            Put(string.Join("\r\n", lines), lines.Count + " satır");
        }

        private void CopyListAll_Click(object sender, RoutedEventArgs e)
        {
            var lb = Target<ListBox>(sender);
            if (lb == null) return;
            var lines = lb.Items.Cast<object>().Select(i => Convert.ToString(i, CultureInfo.CurrentCulture)).ToList();
            Put(string.Join("\r\n", lines), lines.Count + " satır");
        }
    }
}
