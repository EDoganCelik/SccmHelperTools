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
            // Görev Zamanlayıcı'dan: "SccmTool.exe --dp-task <id>" -> pencere açmadan zamanlanmış DP eklemeyi yap ve çık
            if (e.Args.Length >= 2 && string.Equals(e.Args[0], DpTaskScheduler.Arg, StringComparison.OrdinalIgnoreCase))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                System.Net.WebRequest.DefaultWebProxy = null;
                int code = DpHeadless.Run(e.Args[1]);
                Shutdown(code);
                return;
            }
            // App.config'teki <defaultProxy enabled="false"/> ile ayni: tek exe dagitiminda .config olmasa da
            // sistem proxy'si / otomatik proxy kesfi (WPAD) kullanilmaz. Uygulama HTTP kullanmaz; bu ek bir emniyettir.
            System.Net.WebRequest.DefaultWebProxy = null;
            // Tarih/sayi bicimleri Turkce; WQL / ID karsilastirmalari kod tarafinda InvariantCulture / OrdinalIgnoreCase ile yapilir.
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
            DispatcherUnhandledException += (s, a) =>
            {
                DiagLog.Write("Arayüzde yakalanmamış hata", a.Exception);
                Ui.Error("Beklenmeyen hata: " + a.Exception.Message + "\n\n" + a.Exception.GetType().Name +
                         "\n\nAyrıntı tanılama günlüğüne yazıldı:\n" + DiagLog.FileFor(DateTime.Now));
                a.Handled = true;
            };
            TaskScheduler.UnobservedTaskException += (s, a) => { DiagLog.Write("Gözlenmemiş görev hatası", a.Exception); a.SetObserved(); };
            // Arka plan iş parçacığında yakalanmamış hata uygulamayı kapatır: en azından nedeni günlüğe kalsın
            AppDomain.CurrentDomain.UnhandledException += (s, a) => DiagLog.Write("Yakalanmamış hata (uygulama kapanıyor: " + a.IsTerminating + ")", a.ExceptionObject as Exception);

            // Simgeler: Windows'un kendi simge yazi tipi (Win11: Segoe Fluent Icons, Win10: Segoe MDL2 Assets)
            if (Fonts.SystemFontFamilies.Any(f => f.Source == "Segoe Fluent Icons")) Resources["IconFont"] = new FontFamily("Segoe Fluent Icons");

            var host = AppHost.Init();
            host.Jobs.CallbackError += (title, ex) => host.Status("Beklenmeyen hata: " + title + " — " + ex.Message + " (ayrıntı: SccmTool_Hata günlüğü)");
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

        protected override void OnExit(ExitEventArgs e)
        {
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
