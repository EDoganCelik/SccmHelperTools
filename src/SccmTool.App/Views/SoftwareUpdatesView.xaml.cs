using System.Linq;
using System.Windows.Controls;
using SccmTool.Core;

namespace SccmTool.App
{
    public partial class SoftwareUpdatesView : UserControl
    {
        public SoftwareUpdatesView() { InitializeComponent(); }

        /// <summary>Güncelleme seçimi değişince sağdaki SUG üyelik kutuları yenilenir.</summary>
        private void SuGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var vm = suGrid.DataContext as SugCatalogViewModel;
            if (vm != null) vm.SetSelection(suGrid.SelectedItems.OfType<SuRow>().ToList());
        }
    }
}
