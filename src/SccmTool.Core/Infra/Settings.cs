using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace SccmTool.Core
{
    [DataContract]
    public sealed class UiSettings
    {
        [DataMember(Order = 1)] public string Theme { get; set; }
        /// <summary>Ekran -> gizli kolonlar (virgüllü).</summary>
        [DataMember(Order = 2)] public Dictionary<string, string> GridLayouts { get; set; }
        [DataMember(Order = 3)] public bool NavCollapsed { get; set; }
        [DataMember(Order = 4)] public bool TargetsCollapsed { get; set; }
        /// <summary>Hedefler paneli genişliği (0 = varsayılan 275).</summary>
        [DataMember(Order = 5)] public double TargetsWidth { get; set; }
        /// <summary>Cihaz Kartı genişliği (0 = varsayılan 470).</summary>
        [DataMember(Order = 6)] public double CardWidth { get; set; }
        /// <summary>Sol menüde gizlenen ekranlar (ekran başlığı). Ana Menü ve Ayarlar gizlenemez.</summary>
        [DataMember(Order = 7)] public List<string> HiddenScreens { get; set; }
        /// <summary>Son pencere boyutu (0 = varsayılan) ve ekranı kaplıyor muydu.</summary>
        [DataMember(Order = 8)] public double WindowWidth { get; set; }
        [DataMember(Order = 9)] public double WindowHeight { get; set; }
        [DataMember(Order = 10)] public bool WindowMaximized { get; set; }
    }

    /// <summary>Cihaz Kontrolü'nün dosya / registry kutuları (şablonla birlikte saklanır).</summary>
    [DataContract]
    public sealed class CheckExtras
    {
        [DataMember(Order = 1)] public string FilePath { get; set; }
        [DataMember(Order = 2)] public string RegPath { get; set; }
        [DataMember(Order = 3)] public string RegValue { get; set; }

        public CheckExtras Normalized()
        {
            return new CheckExtras { FilePath = (FilePath ?? "").Trim(), RegPath = (RegPath ?? "").Trim(), RegValue = (RegValue ?? "").Trim() };
        }

        public bool IsEmpty { get { var n = Normalized(); return n.FilePath.Length == 0 && n.RegPath.Length == 0 && n.RegValue.Length == 0; } }

        public bool SameAs(CheckExtras o)
        {
            var a = Normalized(); var b = (o ?? new CheckExtras()).Normalized();
            return string.Equals(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase) && string.Equals(a.RegPath, b.RegPath, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(a.RegValue, b.RegValue, StringComparison.OrdinalIgnoreCase);
        }
    }

    [DataContract]
    public sealed class TimeoutSettings
    {
        [DataMember(Order = 1)] public int PingCount { get; set; }
        [DataMember(Order = 2)] public int PingTimeoutMs { get; set; }
        [DataMember(Order = 3)] public int TcpTimeoutMs { get; set; }
        [DataMember(Order = 4)] public int NetBiosTimeoutMs { get; set; }
        [DataMember(Order = 5)] public int WmiTimeoutSec { get; set; }
        [DataMember(Order = 6)] public int PerHostTimeoutSec { get; set; }
        [DataMember(Order = 7)] public int ProviderTimeoutSec { get; set; }
    }

    /// <summary>Birleşik ayar dosyası (SccmToolSettings.json).</summary>
    [DataContract]
    public sealed class AppSettings
    {
        [DataMember(Order = 1)] public string SmsServer { get; set; }
        [DataMember(Order = 2)] public string PingOnly { get; set; }
        [DataMember(Order = 3)] public List<string> Services { get; set; }
        [DataMember(Order = 4)] public int MaxBatch { get; set; }
        [DataMember(Order = 5)] public int ScriptTimeoutSec { get; set; }
        [DataMember(Order = 6)] public int PolicyWaitSec { get; set; }
        [DataMember(Order = 7)] public string ActiveTs { get; set; }
        [DataMember(Order = 8)] public List<AdSource> AdCacheSources { get; set; }
        [DataMember(Order = 9)] public List<TsDefinition> TsDefs { get; set; }
        [DataMember(Order = 10)] public List<CollectionDef> Collections { get; set; }
        [DataMember(Order = 11)] public List<string[]> TsStateMap { get; set; }
        [DataMember(Order = 12)] public string ParserFolder { get; set; }
        [DataMember(Order = 13)] public bool ParserCheck { get; set; }
        [DataMember(Order = 14)] public string LastScriptGuid { get; set; }
        [DataMember(Order = 15)] public Dictionary<string, List<string>> SavedTargetLists { get; set; }
        [DataMember(Order = 16)] public UiSettings Ui { get; set; }
        [DataMember(Order = 17)] public TimeoutSettings Timeouts { get; set; }
        [DataMember(Order = 18)] public bool RequestRefresh { get; set; }
        [DataMember(Order = 19)] public string RuleNameTemplate { get; set; }
        [DataMember(Order = 20)] public bool MigratedLegacy { get; set; }
        [DataMember(Order = 21)] public string DefaultProfile { get; set; }
        [DataMember(Order = 22)] public List<string> ParserColumns { get; set; }
        [DataMember(Order = 23)] public bool ShowAdDuplicates { get; set; }
        [DataMember(Order = 24)] public int ReflectionPollSec { get; set; }
        [DataMember(Order = 25)] public int ReflectionMaxMin { get; set; }
        /// <summary>true: son açılış / son kapanma OKUNMAZ (varsayılan: okunur).</summary>
        [DataMember(Order = 26)] public bool SkipPowerInfo { get; set; }
        /// <summary>Update Parser'ın çalıştıracağı SCCM script'i (SMS_Scripts.ScriptGuid). Boş: SCCM Script ekranındaki seçim.</summary>
        [DataMember(Order = 27)] public string ParserScriptGuid { get; set; }
        /// <summary>Yalnız gösterim için (SCCM'de ad değişirse ilk sorguda güncellenir).</summary>
        [DataMember(Order = 28)] public string ParserScriptName { get; set; }
        /// <summary>Hazır servis şablonları (Cihaz Kontrolü'nde seçilir): ad -> servis adları.</summary>
        [DataMember(Order = 29)] public Dictionary<string, List<string>> ServiceSets { get; set; }
        /// <summary>Cihaz Kontrolü: dosya yolu / registry yolu / registry değer adı (boş: o kontrol yapılmaz).</summary>
        [DataMember(Order = 30)] public CheckExtras CheckExtras { get; set; }
        /// <summary>Şablon adı -> o şablonun dosya / registry kutuları (servisler ServiceSets'te).</summary>
        [DataMember(Order = 31)] public Dictionary<string, CheckExtras> TemplateExtras { get; set; }
        /// <summary>Dağıtım Noktaları ekranı: redist paketleri / bekleme / döngü ve zamanlanmış DP ekleme görevleri.</summary>
        [DataMember(Order = 32)] public DpSettings Dp { get; set; }
        /// <summary>Software Update ekranı: son çalıştırılan aramanın süzgeçleri.</summary>
        [DataMember(Order = 33)] public SuSettings Su { get; set; }

        /// <summary>Servis listesini ',' / ';' ile ayırır; boşlar ve tekrarlar (büyük/küçük harf duyarsız) atılır.</summary>
        public static List<string> ParseServiceList(string text)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return (text ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim())
                .Where(x => x.Length > 0 && seen.Add(x)).ToList();
        }

        public AppSettings() { EnsureDefaults(); }

        /// <summary>DataContract seri çözme kurucu çalıştırmaz: eksik alanlar burada varsayılan alır.</summary>
        public void EnsureDefaults()
        {
            if (SmsServer == null) SmsServer = "";
            if (PingOnly == null) PingOnly = "";
            if (Services == null || Services.Count == 0) Services = new List<string> { "CcmExec", "BITS", "wuauserv" };
            if (MaxBatch < 1 || MaxBatch > 5000) MaxBatch = 200;
            if (ScriptTimeoutSec < 30 || ScriptTimeoutSec > 900) ScriptTimeoutSec = 90;
            if (PolicyWaitSec < 10 || PolicyWaitSec > 900) PolicyWaitSec = 90;
            if (ActiveTs == null) ActiveTs = "";
            if (AdCacheSources == null) AdCacheSources = new List<AdSource>();
            if (TsDefs == null) TsDefs = new List<TsDefinition>();
            if (Collections == null) Collections = new List<CollectionDef>();
            if (TsStateMap == null || TsStateMap.Count == 0) TsStateMap = TsStateMapper.DefaultMap().Select(r => new[] { r.Pattern, r.Value }).ToList();
            if (string.IsNullOrEmpty(ParserFolder)) ParserFolder = "%USERPROFILE%\\Desktop\\SCCM-Raporlari";
            if (LastScriptGuid == null) LastScriptGuid = "";
            if (ParserScriptGuid == null) ParserScriptGuid = "";
            if (ParserScriptName == null) ParserScriptName = "";
            if (ServiceSets == null)
                ServiceSets = new Dictionary<string, List<string>>
                {
                    { "Varsayilan (SCCM istemci)", new List<string> { "CcmExec", "BITS", "wuauserv" } },
                    { "Guncelleme", new List<string> { "CcmExec", "wuauserv", "BITS", "CryptSvc" } }
                };
            foreach (var k in ServiceSets.Keys.ToList())
                if (string.IsNullOrWhiteSpace(k) || ServiceSets[k] == null || ServiceSets[k].Count == 0) ServiceSets.Remove(k);
            if (Dp == null) Dp = new DpSettings();
            Dp.Normalize();
            if (Su == null) Su = new SuSettings();
            Su.Normalize();
            if (CheckExtras == null) CheckExtras = new CheckExtras();
            CheckExtras = CheckExtras.Normalized();
            if (TemplateExtras == null) TemplateExtras = new Dictionary<string, CheckExtras>();
            foreach (var k in TemplateExtras.Keys.ToList())
                if (!ServiceSets.ContainsKey(k) || TemplateExtras[k] == null || TemplateExtras[k].IsEmpty) TemplateExtras.Remove(k);
            if (SavedTargetLists == null) SavedTargetLists = new Dictionary<string, List<string>>();
            if (Ui == null) Ui = new UiSettings();
            if (string.IsNullOrEmpty(Ui.Theme)) Ui.Theme = "Light";
            if (Ui.GridLayouts == null) Ui.GridLayouts = new Dictionary<string, string>();
            if (Ui.HiddenScreens == null) Ui.HiddenScreens = new List<string>();
            if (Timeouts == null) Timeouts = new TimeoutSettings();
            if (Timeouts.PingCount < 1 || Timeouts.PingCount > 10) Timeouts.PingCount = 2;
            if (Timeouts.PingTimeoutMs < 100) Timeouts.PingTimeoutMs = 1000;
            if (Timeouts.TcpTimeoutMs < 100) Timeouts.TcpTimeoutMs = 1500;
            if (Timeouts.NetBiosTimeoutMs < 100) Timeouts.NetBiosTimeoutMs = 1000;
            if (Timeouts.WmiTimeoutSec < 3) Timeouts.WmiTimeoutSec = 15;
            if (Timeouts.PerHostTimeoutSec < 30) Timeouts.PerHostTimeoutSec = 120;
            if (Timeouts.ProviderTimeoutSec < 15) Timeouts.ProviderTimeoutSec = 120;
            if (string.IsNullOrWhiteSpace(RuleNameTemplate)) RuleNameTemplate = "{Host}";
            if (string.IsNullOrEmpty(DefaultProfile)) DefaultProfile = "Standard";
            if (ParserColumns == null || ParserColumns.Count == 0) ParserColumns = ParserSchema.DefaultColumns.ToList();
            if (ReflectionPollSec < 10) ReflectionPollSec = 30;
            if (ReflectionMaxMin < 1) ReflectionMaxMin = 15;
        }

        public List<TsStateRule> StateRules()
        {
            return TsStateMap.Where(a => a != null && a.Length >= 2 && !string.IsNullOrEmpty(a[0])).Select(a => new TsStateRule(a[0], a[1])).ToList();
        }
    }

    [DataContract]
    internal sealed class LegacyClientSettings
    {
        [DataMember] public string SmsServer { get; set; }
        [DataMember] public string Services { get; set; }
        [DataMember] public int? Timeout { get; set; }
        [DataMember] public string ParserFolder { get; set; }
        [DataMember] public string PingOnly { get; set; }
        [DataMember] public bool? ParserCheck { get; set; }
        [DataMember] public string LastScriptGuid { get; set; }
        [DataMember] public List<AdSource> AdCacheSources { get; set; }
    }

    [DataContract]
    internal sealed class LegacyTsSettings
    {
        [DataMember] public string SmsServer { get; set; }
        [DataMember] public string PingOnly { get; set; }
        [DataMember] public int? MaxBatch { get; set; }
        [DataMember] public string ActiveTs { get; set; }
        [DataMember] public List<AdSource> AdCacheSources { get; set; }
        [DataMember] public List<TsDefinition> TsDefs { get; set; }
        [DataMember] public List<CollectionDef> Collections { get; set; }
    }

    /// <summary>Tek JSON dosyası; atomik yazma. Okunamazsa varsayılanlarla açılır ve kullanıcıya bildirilir.</summary>
    public sealed class SettingsStore
    {
        public AppSettings Current { get; private set; }
        public string LoadError { get; private set; }
        public List<string> MigrationNotes { get; private set; }
        public event EventHandler Saved;

        public SettingsStore() { Current = new AppSettings(); LoadError = ""; MigrationNotes = new List<string>(); }

        public static string FilePath { get { return Path.Combine(DataDir.Path, "SccmToolSettings.json"); } }

        public void Load()
        {
            LoadError = "";
            bool exists = File.Exists(FilePath);
            if (exists)
            {
                try { Current = JsonStore.Read<AppSettings>(FilePath) ?? new AppSettings(); }
                catch (Exception ex) { LoadError = "Ayar dosyasi okunamadi, varsayilanlarla acildi: " + ex.Message; Current = new AppSettings(); }
            }
            else Current = new AppSettings();
            Current.EnsureDefaults();
            if (!Current.MigratedLegacy)
            {
                MigrateLegacy();
                Current.MigratedLegacy = true;
                if (LoadError.Length == 0) { try { Save(); } catch { } }
            }
        }

        public void Save()
        {
            Current.EnsureDefaults();
            JsonStore.Write(FilePath, Current);
            var h = Saved;
            if (h != null) h(this, EventArgs.Empty);
        }

        /// <summary>ClientToolSettings.json + TsToolSettings.json ilk açılışta BİR KEZ okunup aktarılır (silinmez).</summary>
        private void MigrateLegacy()
        {
            var s = Current;
            string cf = Path.Combine(DataDir.Path, "ClientToolSettings.json");
            string tf = Path.Combine(DataDir.Path, "TsToolSettings.json");
            if (File.Exists(tf))
            {
                try
                {
                    var t = JsonStore.Read<LegacyTsSettings>(tf);
                    if (t != null)
                    {
                        if (string.IsNullOrEmpty(s.SmsServer) && !string.IsNullOrEmpty(t.SmsServer)) s.SmsServer = t.SmsServer;
                        if (string.IsNullOrEmpty(s.PingOnly) && !string.IsNullOrEmpty(t.PingOnly)) s.PingOnly = t.PingOnly;
                        if (t.MaxBatch.HasValue && t.MaxBatch.Value >= 1 && t.MaxBatch.Value <= 5000) s.MaxBatch = t.MaxBatch.Value;
                        if (!string.IsNullOrEmpty(t.ActiveTs)) s.ActiveTs = t.ActiveTs;
                        MergeSources(s, t.AdCacheSources);
                        if (t.TsDefs != null && s.TsDefs.Count == 0) s.TsDefs = t.TsDefs.Where(x => x != null && !string.IsNullOrEmpty(x.Name) && !string.IsNullOrEmpty(x.PackageId)).ToList();
                        if (t.Collections != null && s.Collections.Count == 0) s.Collections = t.Collections.Where(x => x != null && !string.IsNullOrEmpty(x.Id)).ToList();
                        MigrationNotes.Add("TsToolSettings.json aktarildi");
                    }
                }
                catch (Exception ex) { MigrationNotes.Add("TsToolSettings.json okunamadi: " + ex.Message); }
            }
            if (File.Exists(cf))
            {
                try
                {
                    var c = JsonStore.Read<LegacyClientSettings>(cf);
                    if (c != null)
                    {
                        if (string.IsNullOrEmpty(s.SmsServer) && !string.IsNullOrEmpty(c.SmsServer)) s.SmsServer = c.SmsServer;
                        if (string.IsNullOrEmpty(s.PingOnly) && !string.IsNullOrEmpty(c.PingOnly)) s.PingOnly = c.PingOnly;
                        if (!string.IsNullOrWhiteSpace(c.Services))
                            s.Services = c.Services.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                        if (c.Timeout.HasValue && c.Timeout.Value >= 30 && c.Timeout.Value <= 900) s.ScriptTimeoutSec = c.Timeout.Value;
                        if (!string.IsNullOrEmpty(c.ParserFolder)) s.ParserFolder = c.ParserFolder;
                        if (c.ParserCheck.HasValue) s.ParserCheck = c.ParserCheck.Value;
                        if (!string.IsNullOrEmpty(c.LastScriptGuid)) s.LastScriptGuid = c.LastScriptGuid;
                        MergeSources(s, c.AdCacheSources);
                        MigrationNotes.Add("ClientToolSettings.json aktarildi");
                    }
                }
                catch (Exception ex) { MigrationNotes.Add("ClientToolSettings.json okunamadi: " + ex.Message); }
            }
            else if (!File.Exists(tf)) s.ParserCheck = true;
        }

        private static void MergeSources(AppSettings s, List<AdSource> src)
        {
            if (src == null) return;
            var keys = new HashSet<string>(s.AdCacheSources.Select(x => x.Key));
            foreach (var x in src)
                if (x != null && !string.IsNullOrEmpty(x.Domain) && !string.IsNullOrEmpty(x.OU) && keys.Add(x.Key)) s.AdCacheSources.Add(x);
        }
    }
}
