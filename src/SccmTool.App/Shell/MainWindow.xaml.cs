using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace SccmTool.App
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            // Son kapanıştaki pencere boyutu / ekranı kaplama durumu (yoksa varsayılan)
            var ui0 = AppHost.Current != null ? AppHost.Current.S.Ui : null;
            if (ui0 != null && ui0.WindowWidth >= MinWidth && ui0.WindowHeight >= MinHeight) { Width = ui0.WindowWidth; Height = ui0.WindowHeight; }
            // Ekran (calisma alani) kucukse pencere ekrana sigdirilir; tasma olmasin.
            var wa = SystemParameters.WorkArea;
            if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
            if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
            if (wa.Width < 1280 || wa.Height < 760 || (ui0 != null && ui0.WindowMaximized)) WindowState = WindowState.Maximized;
            Loaded += (s, e) => RestorePanelWidths();
            SizeChanged += (s, e) => ClampLater();
            // Kart / Hedefler açıldığında ortadaki ekran çok daralırsa panel küçültülür
            CardPanel.IsVisibleChanged += (s, e) => ClampLater();
            TargetsPanel.IsVisibleChanged += (s, e) => ClampLater();
            DataContextChanged += (s, e) =>
            {
                var vm = e.NewValue as MainViewModel;
                if (vm == null) return;
                vm.PropertyChanged += (o, a) =>
                {
                    if (a.PropertyName == "PaletteOpen" && vm.PaletteOpen)
                        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { PaletteBox.Focus(); Keyboard.Focus(PaletteBox); }));
                };
            };
        }

        private MainViewModel Vm { get { return DataContext as MainViewModel; } }

        private SessionGuard _guard;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            WindowGuard.Attach(this);
            _guard = new SessionGuard(this, () =>
            {
                ClampLater();
                if (Vm != null) Vm.RefreshShellLists();
            });
        }

        // ---------- yan paneller: sol kenardan sürükleyerek genişlik (kaydedilir) ----------

        private const double DefaultTargetsWidth = 275, DefaultCardWidth = 470, MinPanelWidth = 200, MinContentWidth = 420;

        private void RestorePanelWidths()
        {
            var ui = AppHost.Current != null ? AppHost.Current.S.Ui : null;
            TargetsPanel.Width = ui != null && ui.TargetsWidth >= MinPanelWidth ? ui.TargetsWidth : DefaultTargetsWidth;
            CardPanel.Width = ui != null && ui.CardWidth >= MinPanelWidth ? ui.CardWidth : DefaultCardWidth;
            ClampLater();
        }

        private void ClampLater()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { ClampPanel(TargetsPanel); ClampPanel(CardPanel); }));
        }

        /// <summary>Panel, ortadaki ekrana en az MinContentWidth bırakacak kadar genişleyebilir.</summary>
        private double MaxWidthFor(FrameworkElement panel)
        {
            double current = panel.Visibility == Visibility.Visible ? panel.ActualWidth : 0;
            double free = ScreenHost.ActualWidth - MinContentWidth;   // ekranın bırakabileceği alan
            return Math.Max(MinPanelWidth, current + free);
        }

        private void ClampPanel(FrameworkElement panel)
        {
            if (panel == null || double.IsNaN(panel.Width) || ActualWidth <= 0 || panel.Visibility != Visibility.Visible || ScreenHost.ActualWidth <= 0) return;
            double w = Math.Min(Math.Max(panel.Width, MinPanelWidth), MaxWidthFor(panel));
            if (Math.Abs(w - panel.Width) > 0.5) panel.Width = w;
        }

        private FrameworkElement PanelOf(object grip) { return ReferenceEquals(grip, CardGrip) ? (FrameworkElement)CardPanel : TargetsPanel; }

        private void PanelGrip_DragDelta(object sender, DragDeltaEventArgs e)
        {
            var panel = PanelOf(sender);
            // tutamak panelin SOL kenarında: sola çekmek genişletir
            panel.Width = Math.Min(Math.Max(panel.Width - e.HorizontalChange, MinPanelWidth), MaxWidthFor(panel));
        }

        private void PanelGrip_DragCompleted(object sender, DragCompletedEventArgs e) { SavePanelWidths(); }

        private void PanelGrip_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;
            var panel = PanelOf(sender);
            panel.Width = ReferenceEquals(panel, CardPanel) ? DefaultCardWidth : DefaultTargetsWidth;
            ClampPanel(panel);
            SavePanelWidths();
            e.Handled = true;
        }

        private void SavePanelWidths()
        {
            var h = AppHost.Current;
            if (h == null) return;
            h.S.Ui.TargetsWidth = Math.Round(TargetsPanel.Width);
            h.S.Ui.CardWidth = Math.Round(CardPanel.Width);
            h.SaveSettings();
        }

        private void Scrim_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (Vm != null) Vm.PaletteOpen = false;
        }

        private void Palette_MouseDown(object sender, MouseButtonEventArgs e) { e.Handled = true; }

        private void PaletteBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            int i = vm.PaletteItems.IndexOf(vm.SelectedPaletteItem);
            if (e.Key == Key.Down) { if (i < vm.PaletteItems.Count - 1) vm.SelectedPaletteItem = vm.PaletteItems[i + 1]; PaletteList.ScrollIntoView(vm.SelectedPaletteItem); e.Handled = true; }
            else if (e.Key == Key.Up) { if (i > 0) vm.SelectedPaletteItem = vm.PaletteItems[i - 1]; PaletteList.ScrollIntoView(vm.SelectedPaletteItem); e.Handled = true; }
            else if (e.Key == Key.Enter) { vm.PaletteExecuteCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape) { vm.PaletteOpen = false; e.Handled = true; }
        }

        private void PaletteList_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm != null) Vm.PaletteExecuteCommand.Execute(null);
        }

        /// <summary>Pencere boyutu ve ekranı kaplama durumu bir sonraki açılış için kaydedilir.</summary>
        private void SaveWindowBounds(AppHost h)
        {
            try
            {
                var rb = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                h.S.Ui.WindowMaximized = (_guard != null ? _guard.EffectiveState : WindowState) == WindowState.Maximized;
                if (!rb.IsEmpty && rb.Width >= MinWidth && rb.Height >= MinHeight)
                {
                    h.S.Ui.WindowWidth = Math.Round(rb.Width);
                    h.S.Ui.WindowHeight = Math.Round(rb.Height);
                }
                h.SaveSettings();
            }
            catch (Exception ex) { SccmTool.Core.DiagLog.Write("Pencere boyutu kaydedilemedi", ex); }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            var h = AppHost.Current;
            if (h != null)
            {
                int running = h.Jobs.RunningCount;
                int waiting = h.Poller.Count;
                if ((running > 0 || waiting > 0) &&
                    !Ui.Confirm(running + " iş çalışıyor" + (waiting > 0 ? ", " + waiting + " script sonucu bekleniyor" : "") +
                                ".\nKapatılırsa bekleyen işler durdurulur (gönderilmiş işlemler geri alınamaz). Kapatılsın mı?", "Çıkış", true))
                {
                    e.Cancel = true;
                    return;
                }
                // uygulama içi zamanlayıcı: kapanınca zamanlanmış DP görevleri / redist döngüsü çalışmaz
                string pend = h.Main != null && h.Main.DistPoints != null ? h.Main.DistPoints.PendingWorkText : "";
                if (pend.Length > 0 && running == 0 &&
                    !Ui.Confirm(pend + "\n\nUygulama kapanırsa bunlar çalışmaz (zamanı gelen görevler 'kaçırıldı' olarak işaretlenir). Kapatılsın mı?", "Çıkış", true))
                {
                    e.Cancel = true;
                    return;
                }
                foreach (var j in h.Jobs.Jobs.Where(x => x.IsRunning).ToList()) { try { j.Cancel(); } catch { } }
                SaveWindowBounds(h);
            }
            base.OnClosing(e);
        }
    }
}
