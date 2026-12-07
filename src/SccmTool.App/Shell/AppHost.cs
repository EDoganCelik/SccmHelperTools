using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>Uygulama geneli servisler (tek örnek). Yalnız arayüz iş parçacığından kullanılır.</summary>
    public sealed class AppHost
    {
        public static AppHost Current { get; private set; }

        public SettingsStore Settings { get; private set; }
        public AuditLog Audit { get; private set; }
        public DispatcherSink Sink { get; private set; }
        public JobRunner Jobs { get; private set; }
        public HostReachService Reach { get; private set; }
        public AdCacheService Ad { get; private set; }
        public ScriptResultPoller Poller { get; private set; }
        public DeviceStore Store { get; private set; }
        public TargetsViewModel Targets { get; set; }
        public MainViewModel Main { get; set; }

        private SmsSite _site;
        public SmsSite Site { get { return _site; } }
        public bool Connected { get { return _site != null; } }
        public bool Connecting { get; private set; }
        public string SiteStatus { get; private set; }
        public event EventHandler SiteChanged;
        public event EventHandler AdChanged;
        public event EventHandler SettingsApplied;

        private AppHost() { SiteStatus = "Bağlı değil"; }

        public static AppHost Init()
        {
            var h = new AppHost();
            Current = h;
            h.Settings = new SettingsStore();
            h.Settings.Load();
            h.Audit = new AuditLog();
            h.Sink = new DispatcherSink();
            h.Jobs = new JobRunner(h.Sink, 10);   // SABIT en fazla 10 eszamanli hedef (tum ekranlar ortak)
            h.Reach = new HostReachService();
            h.Ad = new AdCacheService();
            h.Store = new DeviceStore();
            h.Poller = new ScriptResultPoller(h.Sink, h.Jobs, h.Reach);
            h.Ad.Progress += (s, t) => h.Sink.Post(() => { var e = h.AdChanged; if (e != null) e(h, EventArgs.Empty); });
            h.ApplySettings();
            return h;
        }

        public AppSettings S { get { return Settings.Current; } }

        public void ApplySettings()
        {
            var s = Settings.Current;
            Reach.PingOnly = new PingOnlyMatcher(s.PingOnly);
            Reach.Options = new ReachOptions
            {
                PingCount = s.Timeouts.PingCount, PingTimeoutMs = s.Timeouts.PingTimeoutMs,
                TcpTimeoutMs = s.Timeouts.TcpTimeoutMs, NetBiosTimeoutMs = s.Timeouts.NetBiosTimeoutMs
            };
            WmiConnector.Timeout = TimeSpan.FromSeconds(s.Timeouts.WmiTimeoutSec);
            WmiConnector.ProviderTimeout = TimeSpan.FromSeconds(s.Timeouts.ProviderTimeoutSec);
            Jobs.DefaultPerHostTimeout = TimeSpan.FromSeconds(s.Timeouts.PerHostTimeoutSec);
            var h = SettingsApplied;
            if (h != null) h(this, EventArgs.Empty);
        }

        public void SaveSettings()
        {
            try { Settings.Save(); }
            catch (Exception ex) { Ui.Error("Ayarlar kaydedilemedi: " + ex.Message); }
        }

        public List<TsStateRule> StateRules { get { return Settings.Current.StateRules(); } }

        public void Log(string module, string host, string action, OpState state, string text) { Audit.Write(module, host, action, state, text); }
        public void Log(string module, string host, string action, string state, string text) { Audit.Write(module, host, action, state, text); }

        public void Status(string text)
        {
            if (Main != null) Main.StatusText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text;
        }

        // ---------- SMS Provider baglantisi (arka planda; UI donmaz) ----------

        public void Connect(string server, bool quiet)
        {
            server = (server ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(server, "^[A-Za-z0-9][A-Za-z0-9._-]*$"))
            {
                if (!quiet) Ui.Warn("Geçerli bir SMS Provider adı girin.");
                return;
            }
            if (Connecting) return;
            Connecting = true;
            SiteStatus = "Bağlanılıyor...";
            RaiseSite();
            Jobs.StartSingle("SMS Provider bağlantısı (" + server + ")", "Bağlantı", ct => SiteLocator.Locate(server), (site, err, cancelled) =>
            {
                Connecting = false;
                if (err == null && !cancelled && !string.IsNullOrEmpty(site))
                {
                    _site = new SmsSite(server, site);
                    SiteStatus = "Site: " + site + " · bağlı";
                    if (!string.Equals(Settings.Current.SmsServer, server, StringComparison.OrdinalIgnoreCase))
                    {
                        Settings.Current.SmsServer = server;
                        SaveSettings();
                    }
                    Log("Bağlantı", "-", "SMS Provider baglanti", OpState.Ok, server + " site " + site);
                    Status("SMS Provider'a bağlanıldı: " + server + " (site " + site + ")");
                }
                else
                {
                    _site = null;
                    SiteStatus = "Bağlanılamadı";
                    if (!quiet) Ui.Error("SMS Provider'a bağlanılamadı (" + server + "):\n" + (err ?? "iptal edildi"));
                    Status("SMS Provider'a bağlanılamadı: " + server);
                }
                RaiseSite();
            });
        }

        public void Disconnect()
        {
            _site = null;
            SiteStatus = "Bağlı değil";
            RaiseSite();
        }

        private void RaiseSite()
        {
            var h = SiteChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        public bool RequireConnection()
        {
            if (Connected) return true;
            Ui.Warn("Önce SMS Provider'a bağlanın (üst çubuk > Bağlan ya da Ayarlar > SCCM).");
            return false;
        }

        // ---------- AD verisi (arka planda; ana ekran kilitlenmez) ----------

        public void LoadAd()
        {
            var src = Settings.Current.AdCacheSources.ToList();
            if (src.Count == 0) { RaiseAd(); return; }
            if (Ad.IsLoading) return;
            Jobs.StartSingle("AD verisi yükleme (" + src.Count + " OU)", "AD Verisi", ct => Ad.Reload(src, ct), (res, err, cancelled) =>
            {
                RaiseAd();
                if (res == null) { Status("AD verisi yüklenemedi: " + (err ?? "iptal")); return; }
                string msg = string.Format(CultureInfo.CurrentCulture, "AD verisi: {0}/{1} OU başarılı, {2:N0} makine ({3} sn) | {4}",
                    res.Results.Count(r => r.Ok), src.Count, Ad.Count, res.Seconds, string.Join(" | ", res.Results.Select(r => r.Text)));
                Status(msg);
                var st = !res.AnyOk ? OpState.Fail : res.Errors.Count > 0 ? OpState.Warn : OpState.Ok;
                Log("AD Verisi", "-", "AD verisi yukleme", st, msg);
                if (res.Errors.Count > 0 || res.FatalError.Length > 0)
                    Ui.Warn("Bazı OU'lar alınamadı (önceki verileri korundu):\n\n" + string.Join("\n\n", res.Errors) + (res.FatalError.Length > 0 ? "\n\n" + res.FatalError : ""), "AD Verisi");
            });
            RaiseAd();
        }

        private void RaiseAd()
        {
            var h = AdChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        public string AdSummary
        {
            get
            {
                if (Ad.IsLoading) return "AD yükleniyor: " + Ad.ProgressText;
                if (Ad.HasData) return string.Format(CultureInfo.CurrentCulture, "AD: {0:N0} makine · {1:HH:mm}", Ad.Count, Ad.LoadedAt);
                if (Settings.Current.AdCacheSources.Count == 0) return "AD: domain / OU tanımlı değil";
                return "AD verisi yok";
            }
        }
    }
}
