using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>
    /// Uygulama içi hata bildirimi: iletişim kutusu açılmaz. Her hata SccmTool_Hata_yyyyMM.log'a (ayrıntılı) ve
    /// SccmTool_Yasam_yyyyMM.log'a (tek satır) yazılır; ana penceredeki hata şeridinde gösterilir. Herhangi bir iş parçacığından çağrılabilir.
    /// </summary>
    public static class AppErrors
    {
        private static readonly object Gate = new object();
        private static readonly List<string> Pending = new List<string>();

        // Aynı hata her çizimde / her zamanlayıcı turunda tekrarlarsa günlük dosyası şişmesin, arayüz boğulmasın:
        // aynı metin 60 sn içinde yalnız sayılır; tüm hatalar için dakikada en fazla 20 kayıt.
        private const int RepeatSeconds = 60;
        private const int MaxPerMinute = 20;
        private sealed class Seen { public DateTime Last; public DateTime LastShown; public int Repeats; }
        private static readonly Dictionary<string, Seen> Recent = new Dictionary<string, Seen>(StringComparer.Ordinal);
        private static DateTime _windowStart = DateTime.MinValue;
        private static int _windowCount;
        private static int _dropped;

        // Hata bildirilirken yeni bir hata oluşursa (ör. şerit güncellenirken) iç içe çağrı zinciri kurulmasın.
        [ThreadStatic] private static bool _inReport;

        /// <param name="diag">false: ayrıntı (yığın izi) zaten başka yerde SccmTool_Hata günlüğüne yazıldı.</param>
        public static void Report(string text, Exception ex, bool diag = true)
        {
            if (_inReport) return;
            _inReport = true;
            try { ReportCore(text, ex, diag); }
            catch { }
            finally { _inReport = false; }
        }

        private static void ReportCore(string text, Exception ex, bool diag)
        {
            string t = (text ?? "").Trim();
            int repeats, dropped;
            bool showOnly;
            bool admit = Admit(t, out repeats, out dropped, out showOnly);
            if (dropped > 0)
            {
                string d = "Önceki dakikada " + dropped + " hata daha oluştu; günlük şişmesin diye ayrı ayrı yazılmadı.";
                DiagLog.Write(d, "(sınır: dakikada " + MaxPerMinute + " kayıt)");
                AppLife.Write(d);
            }
            if (!admit && !showOnly) return;
            if (admit)
            {
                if (repeats > 0) t += " (bu hata son kayıttan beri " + repeats + " kez daha tekrarlandı)";
                if (diag) DiagLog.Write("Hata: " + t, ex != null ? ex.ToString() : "(ayrıntı yok)");
                AppLife.Write("Hata: " + OneLine(t, 300));
            }
            else t += " (tekrar · günlükte ilk kaydı var)";   // kullanıcı aynı işlemi yeniden denediğinde şerit yine güncellenir
            var app = Application.Current;
            Action show = () =>
            {
                var h = AppHost.Current;
                if (h != null && h.Main != null) h.Main.ShowError(t);
                else lock (Gate) Pending.Add(t);   // ana pencere henüz yok (açılış): pencere kurulunca gösterilir
            };
            try
            {
                if (app == null) { lock (Gate) Pending.Add(t); }
                else if (app.Dispatcher.CheckAccess()) show();
                else app.Dispatcher.BeginInvoke(show);
            }
            catch { }
        }

        private static bool Admit(string t, out int repeats, out int dropped, out bool showOnly)
        {
            repeats = 0; dropped = 0; showOnly = false;
            var now = DateTime.Now;
            string key = t.Length > 300 ? t.Substring(0, 300) : t;
            lock (Gate)
            {
                if ((now - _windowStart).TotalSeconds >= 60)
                {
                    dropped = _dropped; _dropped = 0;
                    _windowStart = now; _windowCount = 0;
                    if (Recent.Count > 200)
                        foreach (var k in Recent.Where(kv => (now - kv.Value.Last).TotalSeconds >= RepeatSeconds).Select(kv => kv.Key).ToList()) Recent.Remove(k);
                }
                Seen s;
                if (Recent.TryGetValue(key, out s) && (now - s.Last).TotalSeconds < RepeatSeconds)
                {
                    s.Repeats++;
                    if ((now - s.LastShown).TotalSeconds >= 2) { s.LastShown = now; showOnly = true; }   // şerit en çok 2 sn'de bir
                    return false;
                }
                if (_windowCount >= MaxPerMinute) { _dropped++; return false; }
                _windowCount++;
                repeats = s != null ? s.Repeats : 0;
                Recent[key] = new Seen { Last = now, LastShown = now };
                return true;
            }
        }

        /// <summary>WPF çizim (render) iş parçacığı hatası: ekran kilidi / uzak masaüstü / sürücü sonrası görülür, pencere donuk kalır.</summary>
        public static bool IsRenderFailure(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e.HResult == unchecked((int)0x88980406)) return true;   // UCEERR_RENDERTHREADFAILURE
                string m = e.Message ?? "";
                if (m.IndexOf("UCEERR_RENDERTHREADFAILURE", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("0x88980406", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>Ana pencere kurulmadan önce gelen hatalar.</summary>
        public static List<string> TakePending()
        {
            lock (Gate) { var l = Pending.ToList(); Pending.Clear(); return l; }
        }

        public static string OneLine(string s, int max)
        {
            string x = (s ?? "").Replace("\r\n", " · ").Replace('\n', ' ').Replace('\r', ' ');
            return x.Length > max ? x.Substring(0, max) + "…" : x;
        }
    }

    /// <summary>Mesaj kutuları, dosya diyalogları ve küçük pencereler (tek yerde).</summary>
    public static class Ui
    {
        public static Window Owner
        {
            get
            {
                var app = Application.Current;
                if (app == null) return null;
                foreach (Window w in app.Windows) if (w.IsActive) return w;
                return app.MainWindow;
            }
        }

        // ---------- iç içe modal pencere sınırı ----------

        private static int _modalDepth;
        private const int MaxModalDepth = 3;
        /// <summary>Açık bir onay / ileti / dosya penceresi var mı.</summary>
        internal static bool ModalOpen { get { return _modalDepth > 0; } }

        /// <summary>
        /// Her modal pencere (MessageBox, ShowDialog) aynı yığın üzerinde yeni bir mesaj döngüsü açar; zamanlayıcılar ve kuyruktaki
        /// işler bu döngünün İÇİNDE çalışmaya devam eder. Kullanıcı eylemi dışında açılan pencereler kimse kapatmazsa iç içe birikip
        /// yığını tüketir (0xC00000FD). Derinlik sınırı bunu yapısal olarak önler: sınırda pencere açılmaz, ileti durum çubuğuna ve
        /// yaşam günlüğüne yazılır, işlem "vazgeç" sayılır. Olağan kullanımda en fazla 2 pencere iç içe açılır.
        /// </summary>
        internal static T Modal<T>(string what, Func<T> show, T declined)
        {
            if (_modalDepth >= MaxModalDepth)
            {
                string t = "Pencere açılmadı (iç içe " + _modalDepth + " pencere zaten açık): " + AppErrors.OneLine(what, 200);
                try { AppLife.Write(t); var h = AppHost.Current; if (h != null) h.Status(t); } catch { }
                return declined;
            }
            _modalDepth++;
            try { return show(); }
            finally { _modalDepth--; }
        }

        private static MessageBoxResult Show(string msg, string title, MessageBoxButton b, MessageBoxImage i, MessageBoxResult def = MessageBoxResult.None)
        {
            var o = Owner;
            return Modal(title + ": " + msg, () => o != null ? MessageBox.Show(o, msg, title, b, i, def) : MessageBox.Show(msg, title, b, i, def), MessageBoxResult.None);
        }

        public static void Info(string msg, string title = "Bilgi") { Show(msg, title, MessageBoxButton.OK, MessageBoxImage.Information); }
        public static void Warn(string msg, string title = "Uyarı") { Show(msg, title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        /// <summary>
        /// Hata iletisi AYRI PENCERE AÇMAZ: ana penceredeki kırmızı hata şeridinde gösterilir, Masaüstü\ServiceStatus altındaki
        /// SccmTool_Hata günlüğüne ve yaşam günlüğüne yazılır.
        /// </summary>
        public static void Error(string msg, string title = "Hata") { AppErrors.Report(title == "Hata" ? msg : title + ": " + msg, null); }

        /// <summary>Beklenmeyen hata: ayrıntı (yığın izi) günlüğe, kısa metin hata şeridine.</summary>
        public static void ErrorEx(string context, Exception ex) { AppErrors.Report(context + ": " + (ex != null ? ex.Message : ""), ex); }

        /// <summary>Varsayılan düğme HAYIR.</summary>
        public static bool Confirm(string msg, string title = "Onay", bool warning = false)
        {
            return Show(msg, title, MessageBoxButton.YesNo, warning ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        public static string SaveFile(string filter, string defaultName, string initialDir = null)
        {
            var d = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = defaultName, AddExtension = true, OverwritePrompt = true };
            if (!string.IsNullOrEmpty(initialDir))
            {
                try { if (!Directory.Exists(initialDir)) Directory.CreateDirectory(initialDir); } catch { }
                if (Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
            }
            var o = Owner;
            bool? r = Modal("Dosya kaydet", () => o != null ? d.ShowDialog(o) : d.ShowDialog(), (bool?)false);
            return r == true ? d.FileName : null;
        }

        public static string OpenFile(string filter, string initialDir = null)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = true };
            if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
            var o = Owner;
            bool? r = Modal("Dosya aç", () => o != null ? d.ShowDialog(o) : d.ShowDialog(), (bool?)false);
            return r == true ? d.FileName : null;
        }

        public static void OpenFolder(string path)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Error("Klasör açılamadı: " + ex.Message); }
        }

        /// <summary>Yerel dosyayı ilişkili programla açar (ör. .xlsx -> Excel). İnternet erişimi yoktur.</summary>
        public static void OpenLocalFile(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Info("Dosya oluşturuldu ancak otomatik açılamadı:\n" + path + "\n\n" + ex.Message); }
        }

        public static void CopyText(string text)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetText(text ?? ""); return; }
                catch { System.Threading.Thread.Sleep(80); }
            }
        }

        public static string ExportStamp() { return DateTime.Now.ToString("dd-MM-HH-mm"); }

        public static FontFamily MonoFont { get { return new FontFamily("Consolas, Courier New"); } }

        /// <summary>Uzun/ham metin penceresi (salt okunur, eş aralıklı yazı).</summary>
        public static void ShowText(string title, string text)
        {
            var w = NewWindow(title, 900, 560);
            var grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tb = new TextBox
            {
                Text = text ?? "", IsReadOnly = true, FontFamily = MonoFont, FontSize = 12, TextWrapping = TextWrapping.NoWrap,
                AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            grid.Children.Add(tb);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var copy = new Button { Content = "Panoya kopyala", Margin = new Thickness(0, 0, 8, 0), MinWidth = 120 };
            copy.Click += (s, e) => CopyText(tb.Text);
            var close = new Button { Content = "Kapat", IsCancel = true, MinWidth = 90 };
            close.Click += (s, e) => w.Close();
            bar.Children.Add(copy); bar.Children.Add(close);
            Grid.SetRow(bar, 1);
            grid.Children.Add(bar);
            w.Content = grid;
            Modal(title, () => w.ShowDialog(), (bool?)false);
        }

        public static string Prompt(string title, string label, string def = "")
        {
            var w = NewWindow(title, 460, 190);
            w.ResizeMode = ResizeMode.NoResize;
            w.SizeToContent = SizeToContent.Height;   // çok satırlı açıklamada butonlar kesilmesin
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });
            var tb = new TextBox { Text = def ?? "" };
            sp.Children.Add(tb);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            string result = null;
            var ok = new Button { Content = "Tamam", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += (s, e) => { result = tb.Text; w.DialogResult = true; };
            var cancel = new Button { Content = "Vazgeç", IsCancel = true, MinWidth = 90 };
            bar.Children.Add(ok); bar.Children.Add(cancel);
            sp.Children.Add(bar);
            w.Content = sp;
            w.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            return Modal(title, () => w.ShowDialog(), (bool?)false) == true ? result : null;
        }

        public static Window NewWindow(string title, double width, double height)
        {
            var w = new Window
            {
                Title = title, Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, Owner = Owner
            };
            w.SetResourceReference(Window.BackgroundProperty, "WindowBg");
            w.SetResourceReference(Window.ForegroundProperty, "TextFg");
            w.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            if (Application.Current != null && Application.Current.MainWindow != null) w.Icon = Application.Current.MainWindow.Icon;
            return w;
        }
    }

    public sealed class ConfirmResult
    {
        public bool DryRun;
    }

    /// <summary>
    /// Yazma işlemleri için TEK onay bileşeni: üst sınır, önizleme, uyarı (+ zorunlu onay kutusu), GERÇEK / DRY-RUN.
    /// Varsayılan düğme VAZGEÇ.
    /// </summary>
    public static class ConfirmDialog
    {
        public static ConfirmResult Show(string op, string target, IList<string> hosts, string hostSource, string extra,
            string warning = null, string ackText = null, bool allowDryRun = true)
        {
            int max = AppHost.Current.Settings.Current.MaxBatch;
            if (hosts != null && hosts.Count > max)
            {
                Ui.Warn("Tek seferde en fazla " + max + " cihaz (Ayarlar > 'Tek seferde en fazla'). Seçilen: " + hosts.Count + ".\nİşlem yapılmadı.", "Üst sınır aşıldı");
                return null;
            }
            var w = Ui.NewWindow("Onay — " + op, 620, 470);
            w.SizeToContent = SizeToContent.Height;
            w.MinHeight = 260;
            var root = new StackPanel { Margin = new Thickness(18) };
            Func<string, string, UIElement> line = (k, v) =>
            {
                var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var a = new TextBlock { Text = k, FontWeight = FontWeights.SemiBold };
                var b = new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(b, 1);
                g.Children.Add(a); g.Children.Add(b);
                return g;
            };
            root.Children.Add(line("İşlem", op));
            if (!string.IsNullOrEmpty(target)) root.Children.Add(line("Hedef", target));
            if (hosts != null)
            {
                root.Children.Add(line("Cihaz", hosts.Count + (string.IsNullOrEmpty(hostSource) ? "" : "  (" + hostSource + ")")));
                root.Children.Add(line("Önizleme", HostName.Preview(hosts)));
                if (hosts.Count > 12)
                {
                    var exp = new Expander { Header = "Tümünü göster", Margin = new Thickness(86, 0, 0, 0) };
                    exp.Content = new TextBox
                    {
                        Text = string.Join(Environment.NewLine, hosts), IsReadOnly = true, MaxHeight = 160,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Ui.MonoFont
                    };
                    root.Children.Add(exp);
                }
            }
            if (!string.IsNullOrEmpty(extra))
                root.Children.Add(new TextBlock { Text = extra, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
            root.Children.Add(new TextBlock
            {
                Text = "Gönderilmiş TS tetikleme / koleksiyon değişikliği / script geri alınamaz; iptal yalnızca bekleyen işleri durdurur.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Opacity = 0.75
            });
            CheckBox ack = null;
            if (!string.IsNullOrEmpty(warning))
            {
                var wb = new Border { Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10), CornerRadius = new CornerRadius(6) };
                wb.SetResourceReference(Border.BackgroundProperty, "WarnBg");
                var wsp = new StackPanel();
                var wt = new TextBlock { Text = "⚠ " + warning, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
                wt.SetResourceReference(TextBlock.ForegroundProperty, "WarnFg");
                wsp.Children.Add(wt);
                if (!string.IsNullOrEmpty(ackText))
                {
                    ack = new CheckBox { Content = ackText, Margin = new Thickness(0, 8, 0, 0) };
                    ack.SetResourceReference(CheckBox.ForegroundProperty, "WarnFg");
                    wsp.Children.Add(ack);
                }
                wb.Child = wsp;
                root.Children.Add(wb);
            }
            bool dryDefault = AppHost.Current.Main != null && AppHost.Current.Main.DryRun;
            var rbReal = new RadioButton { Content = "GERÇEK UYGULAMA", GroupName = "mode", IsChecked = !dryDefault, Margin = new Thickness(0, 0, 18, 0) };
            var rbDry = new RadioButton { Content = "DRY-RUN (hiçbir şey yazılmaz)", GroupName = "mode", IsChecked = dryDefault };
            if (allowDryRun)
            {
                var mode = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
                mode.Children.Add(new TextBlock { Text = "Mod", FontWeight = FontWeights.SemiBold, Width = 86 });
                mode.Children.Add(rbReal); mode.Children.Add(rbDry);
                root.Children.Add(mode);
            }
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var cancel = new Button { Content = "Vazgeç", IsCancel = true, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
            var apply = new Button { Content = "Uygula", MinWidth = 100 };
            apply.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
            if (ack != null)
            {
                apply.IsEnabled = false;
                ack.Checked += (s, e) => apply.IsEnabled = true;
                ack.Unchecked += (s, e) => apply.IsEnabled = false;
            }
            bool ok = false;
            apply.Click += (s, e) => { ok = true; w.DialogResult = true; };
            bar.Children.Add(cancel); bar.Children.Add(apply);
            root.Children.Add(bar);
            w.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            w.Loaded += (s, e) => cancel.Focus();
            Ui.Modal(op, () => w.ShowDialog(), (bool?)false);   // sınırda açılmazsa ok=false: işlem yapılmaz
            if (!ok) return null;
            return new ConfirmResult { DryRun = allowDryRun && rbDry.IsChecked == true };
        }
    }
}
