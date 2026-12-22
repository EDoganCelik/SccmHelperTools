using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using SccmTool.Core;

namespace SccmTool.App
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // App.config'teki <defaultProxy enabled="false"/> ile ayni: tek exe dagitiminda .config olmasa da
            // sistem proxy'si / otomatik proxy kesfi (WPAD) kullanilmaz. Uygulama HTTP kullanmaz; bu ek bir emniyettir.
            System.Net.WebRequest.DefaultWebProxy = null;
            // Tarih/sayi bicimleri Turkce; WQL / ID karsilastirmalari kod tarafinda InvariantCulture / OrdinalIgnoreCase ile yapilir.
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
            AppLife.Started();
            DispatcherUnhandledException += OnUiException;
            TaskScheduler.UnobservedTaskException += (s, a) => { DiagLog.Write("Gözlenmemiş görev hatası", a.Exception); a.SetObserved(); };
            // Arka plan iş parçacığında yakalanmamış hata uygulamayı kapatır: en azından nedeni günlüğe kalsın
            AppDomain.CurrentDomain.UnhandledException += (s, a) =>
            {
                DiagLog.Write("Yakalanmamış hata (uygulama kapanıyor: " + a.IsTerminating + ")", a.ExceptionObject as Exception);
                AppLife.Write("ÇÖKTÜ: yakalanmamış hata (" + (a.ExceptionObject != null ? a.ExceptionObject.GetType().Name : "?") + ") · ayrıntı: SccmTool_Hata günlüğü");
            };
            // Windows oturumu kapanırken / bilgisayar kapanırken: kapanışın nedeni günlükte görünsün
            SessionEnding += (s, a) => AppLife.Write("Windows oturumu sonlanıyor (" + (a.ReasonSessionEnding == ReasonSessionEnding.Shutdown ? "bilgisayar kapanıyor" : "oturum kapatılıyor") + ")");
            // Sanal makine / uzak masaüstü / ekran kilidi sonrası grafik sürücüsü kaynaklı çizim hatalarına (donma, UCEERR_RENDERTHREADFAILURE)
            // karşı: yazılımsal çizim. Bu uygulamanın ekranları için performans farkı yoktur.
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            // Simgeler: Windows'un kendi simge yazi tipi (Win11: Segoe Fluent Icons, Win10: Segoe MDL2 Assets)
            if (Fonts.SystemFontFamilies.Any(f => f.Source == "Segoe Fluent Icons")) Resources["IconFont"] = new FontFamily("Segoe Fluent Icons");

            var host = AppHost.Init();
            // iş sonucu işlenirken hata: ayrıntı JobRunner tarafından zaten günlüğe yazıldı; burada yalnız şeritte gösterilir
            host.Jobs.CallbackError += (title, ex) => AppErrors.Report("Beklenmeyen hata: " + title + " — " + ex.Message, ex, false);
            ApplyTheme(host.S.Ui.Theme);
            host.Targets = new TargetsViewModel();
            var main = new MainViewModel();
            var w = new MainWindow { DataContext = main };
            MainWindow = w;
            w.Show();

            if (host.Settings.LoadError.Length > 0) Ui.Warn(host.Settings.LoadError, "Ayarlar");
            if (host.Settings.MigrationNotes.Count > 0) host.Status("Eski ayarlar aktarıldı: " + string.Join("; ", host.Settings.MigrationNotes));
            if (!string.IsNullOrWhiteSpace(host.S.SmsServer)) host.Connect(host.S.SmsServer, true);   // sessiz otomatik baglanti
            host.LoadAd();                                                                              // AD verisi arka planda
        }

        /// <summary>
        /// Arayüzde yakalanmamış hata: İLETİŞİM KUTUSU AÇILMAZ. Ayrıntı SccmTool_Hata günlüğüne, tek satır yaşam günlüğüne yazılır,
        /// ana penceredeki hata şeridinde gösterilir; uygulama çalışmaya devam eder. (Ekran kilitliyken tekrarlayan bir hata
        /// üst üste pencere açıp arayüzü kilitleyemez.)
        /// </summary>
        private void OnUiException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs a)
        {
            a.Handled = true;
            string tag = AppErrors.IsRenderFailure(a.Exception) ? "ÇİZİM HATASI (WPF render iş parçacığı): " : "Beklenmeyen hata: ";
            AppErrors.Report(tag + a.Exception.Message + " (" + a.Exception.GetType().Name + ")", a.Exception);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppLife.Stopped(e.ApplicationExitCode);
            var h = AppHost.Current;
            if (h != null)
            {
                try { h.Poller.Dispose(); } catch { }
                try { h.Audit.Flush(3000); h.Audit.Dispose(); } catch { }
            }
            base.OnExit(e);
        }

        public static void ApplyTheme(string theme)
        {
            var app = Current;
            if (app == null) return;
            string name = theme == "Dark" ? "Dark" : "Light";
            var dict = new ResourceDictionary { Source = new Uri("pack://application:,,,/SccmTool;component/Themes/" + name + ".xaml", UriKind.Absolute) };
            var md = app.Resources.MergedDictionaries;
            if (md.Count > 0) md[0] = dict; else md.Insert(0, dict);
        }
    }

    /// <summary>
    /// Yaşam günlüğü (Masaüstü\ServiceStatus\SccmTool_Yasam_yyyyMM.log): başlama / kapanma, ekran kilidi, uyku, oturum kapanışı,
    /// arayüz donması ve 15 dakikada bir bellek / tanıtıcı özeti. Uygulama "kapanmış" bulunduğunda nedenini ayırt etmek için:
    ///  - son satır "Kapandı" ise uygulama normal kapanmıştır;
    ///  - "ÇÖKTÜ" ya da SccmTool_Hata günlüğünde aynı zamanda kayıt varsa uygulama içi hatadır;
    ///  - hiçbiri yoksa ve son satır bir "Çalışıyor" özetiyse süreç DIŞARIDAN sonlandırılmıştır (görev yöneticisi, güvenlik yazılımı,
    ///    oturumun zorla kapatılması) ya da .NET'in yakalayamadığı bir çöküş olmuştur: yığın taşması (0xc00000fd) hiçbir koşulda
    ///    yakalanamaz, günlüğe yazılamaz; Olay Görüntüleyicisi'nde Application Error 1000 olarak görünür.
    /// Kimlik bilgisi, hedef cihaz ya da AD verisi YAZILMAZ.
    /// </summary>
    public static class AppLife
    {
        private static readonly object Gate = new object();
        private static Thread _watch;
        private static volatile bool _stop;
        private static readonly DateTime StartedAt = DateTime.Now;
        private static readonly int Pid = System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>Kilit / kilit açma / uzak masaüstü bağlantısı (SessionGuard arayüzü duraklatır ve geri yükler).</summary>
        public static event Action<Microsoft.Win32.SessionSwitchReason> SessionChanged;

        public static string FileFor(DateTime t) { return System.IO.Path.Combine(DataDir.Path, "SccmTool_Yasam_" + t.ToString("yyyyMM", CultureInfo.InvariantCulture) + ".log"); }

        public static void Write(string text)
        {
            try
            {
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] [PID " + Pid + "] " + text + "\r\n";
                lock (Gate) System.IO.File.AppendAllText(FileFor(DateTime.Now), line, new System.Text.UTF8Encoding(true));
            }
            catch { }
        }

        public static void Started()
        {
            var asm = typeof(App).Assembly.GetName();
            string built = "?";   // hangi derlemenin çalıştığı günlükten görülsün
            try { built = System.IO.File.GetLastWriteTime(typeof(App).Assembly.Location).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture); } catch { }
            Write("Başladı · sürüm " + asm.Version + " (dosya " + built + ") · " + ScreenText() + " · kullanıcı " + Environment.UserDomainName + "\\" + Environment.UserName +
                  " · oturum " + System.Diagnostics.Process.GetCurrentProcess().SessionId + " · " + (Environment.Is64BitProcess ? "64" : "32") + " bit · .NET " + Environment.Version);
            try
            {
                Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplay;
            }
            catch { }
            _watch = new Thread(WatchLoop) { IsBackground = true, Name = "SccmTool.Yasam", Priority = ThreadPriority.BelowNormal };
            _watch.Start();
        }

        public static void Stopped(int code)
        {
            _stop = true;
            try
            {
                Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplay;
            }
            catch { }
            Write("Kapandı (normal çıkış, kod " + code + ") · çalışma süresi " + Span(DateTime.Now - StartedAt) + " · " + Snapshot());
        }

        private static void OnSessionSwitch(object s, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            string r;
            switch (e.Reason)
            {
                case Microsoft.Win32.SessionSwitchReason.SessionLock: r = "Ekran kilitlendi"; break;
                case Microsoft.Win32.SessionSwitchReason.SessionUnlock: r = "Ekran kilidi açıldı"; break;
                case Microsoft.Win32.SessionSwitchReason.RemoteConnect: r = "Uzak masaüstü bağlandı"; break;
                case Microsoft.Win32.SessionSwitchReason.RemoteDisconnect: r = "Uzak masaüstü bağlantısı kesildi"; break;
                case Microsoft.Win32.SessionSwitchReason.ConsoleConnect: r = "Konsol oturumu bağlandı"; break;
                case Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect: r = "Konsol oturumu ayrıldı"; break;
                case Microsoft.Win32.SessionSwitchReason.SessionLogoff: r = "Oturum kapatılıyor"; break;
                default: r = "Oturum değişti (" + e.Reason + ")"; break;
            }
            Write(r + " · " + Snapshot());
            var h = SessionChanged;
            if (h != null) { try { h(e.Reason); } catch (Exception ex) { DiagLog.Write("Oturum değişimi işlenemedi", ex); } }
        }

        private static string _lastScreen = "";
        private static void OnDisplay(object s, EventArgs e)
        {
            string t = ScreenText();
            if (t == _lastScreen) return;
            _lastScreen = t;
            Write("Ekran düzeni değişti: " + t);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        /// <summary>Birincil ekran, tüm masaüstü alanı ve monitör sayısı.</summary>
        public static string ScreenText()
        {
            try
            {
                return "ekran " + GetSystemMetrics(0) + "x" + GetSystemMetrics(1) + ", toplam " + GetSystemMetrics(78) + "x" + GetSystemMetrics(79) + ", " +
                       GetSystemMetrics(80) + " monitör" + (GetSystemMetrics(0x1000) != 0 ? ", uzak oturum" : "");
            }
            catch { return "ekran ?"; }
        }

        private static void OnPower(object s, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            Write(e.Mode == Microsoft.Win32.PowerModes.Suspend ? "Bilgisayar uykuya / hazırda beklemeye geçiyor" :
                  e.Mode == Microsoft.Win32.PowerModes.Resume ? "Bilgisayar uyandı" : "Güç durumu değişti (" + e.Mode + ")");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

        /// <summary>Bellek / tanıtıcı özeti: sızıntı varsa saatler içinde büyüyen değer günlükte görünür.</summary>
        private static string Snapshot()
        {
            try
            {
                using (var p = System.Diagnostics.Process.GetCurrentProcess())
                {
                    p.Refresh();
                    uint gdi = 0, user = 0;
                    try { gdi = GetGuiResources(p.Handle, 0); user = GetGuiResources(p.Handle, 1); } catch { }
                    return "bellek " + (p.PrivateMemorySize64 / (1024 * 1024)) + " MB (yönetilen " + (GC.GetTotalMemory(false) / (1024 * 1024)) + " MB) · tanıtıcı " + p.HandleCount +
                           " · GDI " + gdi + " · USER " + user + " · iş parçacığı " + p.Threads.Count;
                }
            }
            catch { return "özet alınamadı"; }
        }

        private static string Span(TimeSpan t) { return ((int)t.TotalHours) + " sa " + t.Minutes + " dk"; }

        /// <summary>
        /// Arka planda: 30 sn'de bir arayüz iş parçacığının yanıt verip vermediği yoklanır (60 sn+ yanıt yoksa "donma" yazılır,
        /// düzelince süresi yazılır); 15 dk'da bir "Çalışıyor" özeti.
        /// </summary>
        private static void WatchLoop()
        {
            var disp = Current();
            DateTime lastBeat = DateTime.Now;
            DateTime? frozenSince = null;
            while (!_stop)
            {
                Thread.Sleep(TimeSpan.FromSeconds(30));
                if (_stop) break;
                if (disp != null)
                {
                    var done = new ManualResetEventSlim(false);
                    try { disp.BeginInvoke(new Action(done.Set), System.Windows.Threading.DispatcherPriority.Normal); } catch { }
                    bool ok = done.Wait(TimeSpan.FromSeconds(60));
                    if (!ok && frozenSince == null)
                    {
                        frozenSince = DateTime.Now.AddSeconds(-60);
                        Write("DONMA: arayüz 60 sn'dir yanıt vermiyor · " + Snapshot());
                    }
                    else if (ok && frozenSince != null)
                    {
                        Write("Arayüz yeniden yanıt veriyor (donma süresi " + Span(DateTime.Now - frozenSince.Value) + ")");
                        frozenSince = null;
                    }
                    if (!ok) { done.Wait(); }   // donmuşsa düzelene kadar bekle (tek yoklama asılı kalır)
                }
                if ((DateTime.Now - lastBeat).TotalMinutes >= 15)
                {
                    lastBeat = DateTime.Now;
                    Write("Çalışıyor · " + Span(DateTime.Now - StartedAt) + " · " + Snapshot());
                }
            }
        }

        private static System.Windows.Threading.Dispatcher Current()
        {
            var app = Application.Current;
            return app != null ? app.Dispatcher : null;
        }
    }

    public sealed class InverseBoolToVisConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool && (bool)value ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return !(value is Visibility && (Visibility)value == Visibility.Visible);
        }
    }

    public sealed class StateToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var app = Application.Current;
            string s = Convert0(value);
            string key = s == "ok" ? "OkBg" : s == "warn" ? "WarnBg" : s == "fail" ? "FailBg" : null;
            return key != null ? app.TryFindResource(key) : null;
        }

        private static string Convert0(object v) { return (System.Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").ToLowerInvariant(); }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
    }
}
