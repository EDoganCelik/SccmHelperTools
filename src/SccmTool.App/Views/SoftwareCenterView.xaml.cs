using System.ComponentModel;
using System.Linq;
using System.Windows.Controls;

namespace SccmTool.App
{
    public partial class SoftwareCenterView : UserControl
    {
        public SoftwareCenterView() { InitializeComponent(); }

        private void ScGrid_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null) return;
            grid.Sorting -= ScGrid_Sorting;   // sekme değişiminde Loaded tekrar gelir: çift bağlanmasın
            grid.Sorting += ScGrid_Sorting;
        }

        /// <summary>
        /// Sütun başlığına tıklayınca sıralar (artan / azalan). Gruplu tablolarda grup düzeni (öğe adı) korunur,
        /// satırlar grup İÇİNDE seçilen sütuna göre sıralanır; eşitlikte cihaz adına göre.
        /// Sıralama görünüm üzerinde kalır, 10 sn'lik yenilemede kaybolmaz.
        /// </summary>
        private void ScGrid_Sorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            var grid = sender as DataGrid;
            var col = e.Column;
            if (grid == null || col == null || string.IsNullOrEmpty(col.SortMemberPath)) return;

            var dir = col.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            foreach (var c in grid.Columns) if (!ReferenceEquals(c, col)) c.SortDirection = null;

            var items = grid.Items;
            using (items.DeferRefresh())
            {
                items.SortDescriptions.Clear();
                if (items.GroupDescriptions != null && items.GroupDescriptions.Count > 0)
                {
                    items.SortDescriptions.Add(new SortDescription("GroupTitle", ListSortDirection.Ascending));
                    items.SortDescriptions.Add(new SortDescription("GroupKey", ListSortDirection.Ascending));
                }
                items.SortDescriptions.Add(new SortDescription(col.SortMemberPath, dir));
                if (col.SortMemberPath != "Host") items.SortDescriptions.Add(new SortDescription("Host", ListSortDirection.Ascending));
            }
            col.SortDirection = dir;
        }
    }
}
