using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    // ==================== Istemci Eylemleri ====================

    public sealed class ActionCard
    {
        public CcmAction Action { get; set; }
        public string Name { get { return Action.Name; } }
        public string Description { get { return Action.Description; } }
        public string Glyph { get { return Action.Glyph; } }
        public bool NeedsConfirm { get { return Action.IsSpecial; } }
        public ICommand Command { get; set; }
    }

    public sealed class ClientActionsViewModel : HostScreenViewModel
    {
        public override string Title { get { return "İstemci Eylemleri"; } }
        public override string Glyph { get { return ""; } }
        public List<ActionCard> Cards { get; private set; }

        public ClientActionsViewModel()
        {
            InitResults(new ResultView("ClientActions", Cols.Make("Hostname", "DNS_Durumu", "Online_mi", "IP", "Son_Islem", "Islem_Sonucu", "Hata_Not")));
            Cards = CcmActionCatalog.All.Select(a => new ActionCard { Action = a, Command = new RelayCommand(() => Run(a), () => !IsBusy) }).ToList();
        }

        public void Run(CcmAction a)
        {
            if (!EnsureIdle()) return;
            var t = GetTargets();
            if (t == null) return;
            var job = HostOps.RunClientAction(a, t.Hosts, t.Source, Results, Module);
            if (job == null) return;
            Track(job);
            RememberOp("İstemci eylemi (" + a.Name + ")", t.Hosts, hs => { var j = HostOps.RunClientAction(a, hs, "tekrar - hata alan cihazlar", Results, Module); if (j != null) Track(j); }, a.IsSpecial);
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            return Cards.Select(c => new PaletteCommand { Text = "Eylem: " + c.Name, Screen = Title, Execute = () => Run(c.Action) });
        }
    }

    // ==================== AD Verisi ====================

    public sealed class AdSourceRow : ObservableObject
    {
        private string _d = "", _o = "", _s = "";
        public string Domain { get { return _d; } set { SetProperty(ref _d, value ?? ""); } }
        public string OU { get { return _o; } set { SetProperty(ref _o, value ?? ""); } }
        /// <summary>İsteğe bağlı ADWS sunucusu (DC). Boşsa DNS SRV kayıtlarından bulunur.</summary>
        public string Server { get { return _s; } set { SetProperty(ref _s, value ?? ""); } }
    }

    public sealed class AdStatusRow
    {
        public string Domain { get; set; }
        public string OU { get; set; }
        public string Result { get; set; }
        public string Count { get; set; }
        public string Seconds { get; set; }
    }

    public sealed class AdDataViewModel : ScreenViewModel
    {
        private string _lookupHost = "";
        private string _lookupText = "";

        public override string Title { get { return "AD Verisi"; } }
        public override string Glyph { get { return ""; } }
        public ObservableCollection<AdSourceRow> Sources { get; private set; }
        public ObservableCollection<AdStatusRow> Status { get; private set; }
        public ICommand SaveCommand { get; private set; }
        public ICommand SaveLoadCommand { get; private set; }
        public ICommand LookupCommand { get; private set; }

        public AdDataViewModel()
        {
            Sources = new ObservableCollection<AdSourceRow>(H.S.AdCacheSources.Select(s => new AdSourceRow { Domain = s.Domain, OU = s.OU, Server = s.Server ?? "" }));
            Status = new ObservableCollection<AdStatusRow>();
            SaveCommand = new RelayCommand(() => Save(false));
            SaveLoadCommand = new RelayCommand(() => Save(true), () => !H.Ad.IsLoading);
            LookupCommand = new RelayCommand(Lookup);
            H.AdChanged += (s, e) => Refresh();
        }

        public string Summary { get { return H.AdSummary; } }
        public string Progress { get { return H.Ad.IsLoading ? "Yükleniyor: " + H.Ad.ProgressText : ""; } }
        public bool ShowDuplicates { get { return H.S.ShowAdDuplicates; } set { H.S.ShowAdDuplicates = value; H.SaveSettings(); OnPropertyChanged(); } }
        public string LookupHost { get { return _lookupHost; } set { SetProperty(ref _lookupHost, value ?? ""); } }
        public string LookupText { get { return _lookupText; } private set { SetProperty(ref _lookupText, value); } }

        public void Refresh()
        {
            OnPropertyChanged("Summary"); OnPropertyChanged("Progress");
            Status.Clear();
            foreach (var s in H.Ad.LastStatus)
                Status.Add(new AdStatusRow { Domain = s.Domain, OU = s.OU, Result = s.Ok ? "Başarılı" : "HATA: " + s.Error, Count = s.Ok ? s.Count.ToString("N0", CultureInfo.CurrentCulture) : "-", Seconds = s.Seconds.ToString(CultureInfo.InvariantCulture) });
        }

        public override void OnActivated() { Refresh(); }

        /// <summary>Get-AdSourcesFromGrid doğrulaması + kaydet (+ yükle).</summary>
        private void Save(bool load)
        {
            var list = new List<AdSource>();
            var errs = new List<string>();
            var seen = NameMap.Set();
            int n = 0;
            foreach (var r in Sources)
            {
                n++;
                string d = r.Domain.Trim(), o = r.OU.Trim(), sv = r.Server.Trim();
                if (d.Length == 0 && o.Length == 0 && sv.Length == 0) continue;
                if (!Regex.IsMatch(d, "^[A-Za-z0-9][A-Za-z0-9.-]*$")) { errs.Add("Satır " + n + ": geçerli bir domain adı girin (örnek: domain1.local)."); continue; }
                if (!Regex.IsMatch(o, "DC=", RegexOptions.IgnoreCase)) { errs.Add("Satır " + n + ": OU, DistinguishedName olmalı (örnek: OU=Workstations,DC=domain1,DC=local)."); continue; }
                if (sv.Length > 0 && !Regex.IsMatch(sv, "^[A-Za-z0-9][A-Za-z0-9.-]*$")) { errs.Add("Satır " + n + ": ADWS sunucusu bir bilgisayar adı olmalı (örnek: dc01.domain1.local) ya da boş bırakılmalı."); continue; }
                if (!seen.Add(d + "|" + o)) { errs.Add("Satır " + n + ": aynı domain / OU birden fazla kez girilmiş."); continue; }
                list.Add(new AdSource { Domain = d, OU = o, Server = sv });
            }
            if (errs.Count > 0) { Ui.Warn(string.Join("\n", errs)); return; }
            if (load && list.Count == 0) { Ui.Warn("Önce en az bir domain / OU satırı girin."); return; }
            H.S.AdCacheSources = list;
            H.SaveSettings();
            H.Status("AD domain / OU listesi kaydedildi (" + list.Count + ").");
            if (load) H.LoadAd();
            Refresh();
        }

        private void Lookup()
        {
            if (!HostName.IsValid(_lookupHost)) { LookupText = "Geçerli bir ad girin."; return; }
            var a = H.Ad.Lookup(_lookupHost);
            LookupText = "AD_Durumu: " + a.Status + "   AD_LastLogon: " + a.LastLogon + (a.Detail.Length > 0 ? "   (" + a.Detail + ")" : "") +
                         (a.Domains.Count > 1 ? "   · AD'de " + a.Domains.Count + " kayıt: " + string.Join(", ", a.Domains) : "");
        }
    }

    // ==================== Islem Kayitlari ====================

    public sealed class AuditRow
    {
        public string Time { get; set; }
        public string User { get; set; }
        public string Module { get; set; }
        public string Host { get; set; }
        public string Action { get; set; }
        public string State { get; set; }
        public string Text { get; set; }
        public static AuditRow From(AuditEntry e)
        {
            return new AuditRow { Time = e.Time, User = e.User, Module = e.Module, Host = e.Host, Action = e.Action, State = e.State, Text = e.Text };
        }
    }

    public sealed class AuditLogViewModel : ScreenViewModel
    {
        private string _file;
        private string _filter = "";
        private string _info = "";
        private readonly ObservableCollection<AuditRow> _rows = new ObservableCollection<AuditRow>();

        public override string Title { get { return "İşlem Kayıtları"; } }
        public override string Glyph { get { return ""; } }
        public ObservableCollection<string> Files { get; private set; }
        public ICollectionView Rows { get; private set; }
        public ICommand RefreshCommand { get; private set; }
        public ICommand OpenFolderCommand { get; private set; }
        public ICommand ExportCommand { get; private set; }

        public AuditLogViewModel()
        {
            Files = new ObservableCollection<string>();
            Rows = CollectionViewSource.GetDefaultView(_rows);
            Rows.Filter = o => Pass((AuditRow)o);
            RefreshCommand = new RelayCommand(() => { ReloadFiles(); Load(); });
            OpenFolderCommand = new RelayCommand(() => Ui.OpenFolder(DataDir.Path));
            ExportCommand = new RelayCommand(Export);
        }

        public string SelectedFile { get { return _file; } set { if (SetProperty(ref _file, value)) Load(); } }
        public string Filter { get { return _filter; } set { if (SetProperty(ref _filter, value ?? "")) { Rows.Refresh(); UpdateInfo(); } } }
        public string Info { get { return _info; } private set { SetProperty(ref _info, value); } }

        public override void OnActivated()
        {
            AppHost.Current.Audit.Flush(1500);
            ReloadFiles();
            Load();
        }

        private void ReloadFiles()
        {
            string keep = _file;
            Files.Clear();
            foreach (var f in AuditLog.ListFiles()) Files.Add(f);
            _file = Files.Contains(keep) ? keep : Files.FirstOrDefault();
            OnPropertyChanged("SelectedFile");
        }

        private void Load()
        {
            _rows.Clear();
            if (string.IsNullOrEmpty(_file)) { UpdateInfo(); return; }
            foreach (var e in AuditLog.ReadFile(System.IO.Path.Combine(DataDir.Path, _file))) _rows.Add(AuditRow.From(e));
            UpdateInfo();
        }

        private bool Pass(AuditRow r)
        {
            if (_filter.Length == 0) return true;
            foreach (var v in new[] { r.Time, r.User, r.Module, r.Host, r.Action, r.State, r.Text })
                if ((v ?? "").IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private void UpdateInfo() { Info = Rows.Cast<object>().Count() + " / " + _rows.Count + " kayıt"; }

        private void Export()
        {
            var rows = Rows.Cast<AuditRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak veri yok."); return; }
            string p = Ui.SaveFile("CSV Dosyası (*.csv)|*.csv", "IslemKayitlari_" + Ui.ExportStamp() + ".csv");
            if (p == null) return;
            try
            {
                CsvWriter.Write(p, new[] { "Zaman", "Kullanici", "Modul", "Hostname", "Islem", "Durum", "Aciklama" },
                    rows.Select(r => new[] { r.Time, r.User, r.Module, r.Host, r.Action, r.State, r.Text }.Select(CellSanitizer.Protect).ToArray()));
                Ui.Info("Dışa aktarıldı: " + p);
            }
            catch (Exception ex) { Ui.Error("CSV yazılamadı: " + ex.Message); }
        }
    }

    // ==================== Ayarlar ====================

    public sealed class StateRuleRow : ObservableObject
    {
        private string _p = "", _v = "";
        public string Pattern { get { return _p; } set { SetProperty(ref _p, value ?? ""); } }
        public string Value { get { return _v; } set { SetProperty(ref _v, value ?? ""); } }
    }

    /// <summary>Ayarlar > Menü ekranları: bir ekranın sol menüde görünüp görünmeyeceği (anında kaydedilir).</summary>
    public sealed class ScreenToggle : ObservableObject
    {
        private bool _visible;
        public ScreenViewModel Screen { get; set; }
        public string Title { get { return Screen.Title; } }
        public bool IsVisible
        {
            get { return _visible; }
            set { if (SetProperty(ref _visible, value) && AppHost.Current.Main != null) AppHost.Current.Main.SetScreenHidden(Screen, !value); }
        }
        internal void Init(bool visible) { _visible = visible; OnPropertyChanged("IsVisible"); }
    }

    public sealed class SettingsViewModel : ScreenViewModel
    {
        public ObservableCollection<ScreenToggle> ScreenToggles { get; private set; }
        public override string Title { get { return "Ayarlar"; } }
        public override string Glyph { get { return ""; } }

        public ObservableCollection<StateRuleRow> StateRules { get; private set; }
        public ICommand SaveCommand { get; private set; }
        public ICommand ConnectCommand { get; private set; }
        public ICommand DisconnectCommand { get; private set; }
        public ICommand ResetStateMapCommand { get; private set; }
        public ICommand OpenDataDirCommand { get; private set; }
        public List<string> Themes { get; private set; }

        public string SmsServer { get; set; }
        public string PingOnly { get; set; }
        public string Services { get; set; }
        public int MaxBatch { get; set; }
        public int ScriptTimeoutSec { get; set; }
        public int PolicyWaitSec { get; set; }
        public int PingCount { get; set; }
        public int PingTimeoutMs { get; set; }
        public int TcpTimeoutMs { get; set; }
        public int NetBiosTimeoutMs { get; set; }
        public int WmiTimeoutSec { get; set; }
        public int PerHostTimeoutSec { get; set; }
        public int ProviderTimeoutSec { get; set; }
        public string ParserFolder { get; set; }
        public string ParserColumns { get; set; }
        public string RuleNameTemplate { get; set; }
        public int ReflectionPollSec { get; set; }
        public int ReflectionMaxMin { get; set; }
        public string Theme { get; set; }
        public bool ReadPowerInfo { get; set; }
        /// <summary>Servis şablonları: her satır "Ad = servis1, servis2".</summary>
        public string ServiceSetsText { get; set; }

        // ---- Update Parser script'i (SCCM'den okunur) ----
        private readonly List<CmScript> _catalog = new List<CmScript>();
        private bool _catalogLoaded;
        private bool _filling;
        private CmScript _parserScript;
        private string _parserScriptInfo = "";
        private static readonly CmScript UseScreenSelection = new CmScript { Guid = "", Name = "(SCCM Script ekranındaki seçimi kullan)" };
        public ObservableCollection<CmScript> ParserScripts { get; private set; }
        public ICommand RefreshParserScriptsCommand { get; private set; }

        public CmScript ParserScript
        {
            get { return _parserScript; }
            set
            {
                // WPF, liste yenilenirken / ekran değişirken açılır kutudan null gönderir: yok sayılır
                // (yoksa kayıtlı seçim sessizce silinirdi). "SCCM Script ekranındaki seçim" ayrı bir öğedir, null değildir.
                if (value == null || _filling) return;
                if (!SetProperty(ref _parserScript, value)) return;
                UpdateParserScriptInfo();
                PersistParserScript(value);
            }
        }

        public string ParserScriptInfo { get { return _parserScriptInfo; } private set { SetProperty(ref _parserScriptInfo, value); } }

        public SettingsViewModel()
        {
            ParserScripts = new ObservableCollection<CmScript>();
            ScreenToggles = new ObservableCollection<ScreenToggle>();
            RefreshParserScriptsCommand = new RelayCommand(RefreshParserScripts, () => H.Connected);
            StateRules = new ObservableCollection<StateRuleRow>();
            Themes = new List<string> { "Light", "Dark" };
            SaveCommand = new RelayCommand(Save);
            ConnectCommand = new RelayCommand(() => { Save(); H.Connect(SmsServer, false); }, () => !H.Connecting);
            DisconnectCommand = new RelayCommand(() => H.Disconnect(), () => H.Connected);
            ResetStateMapCommand = new RelayCommand(() =>
            {
                StateRules.Clear();
                foreach (var r in TsStateMapper.DefaultMap()) StateRules.Add(new StateRuleRow { Pattern = r.Pattern, Value = r.Value });
            });
            OpenDataDirCommand = new RelayCommand(() => Ui.OpenFolder(DataDir.Path));
            Load();
            H.SiteChanged += (s, e) =>
            {
                OnPropertyChanged("SiteStatus");
                _catalogLoaded = false;
                if (H.Connected && H.Main != null && ReferenceEquals(H.Main.CurrentScreen, this)) RefreshParserScripts();
            };
        }

        public string SiteStatus { get { return H.SiteStatus; } }
        public string DataDirPath { get { return DataDir.Path; } }
        public string SettingsPath { get { return SettingsStore.FilePath; } }

        public void Load()
        {
            var s = H.S;
            SmsServer = s.SmsServer; PingOnly = s.PingOnly; Services = string.Join(", ", s.Services);
            MaxBatch = s.MaxBatch; ScriptTimeoutSec = s.ScriptTimeoutSec; PolicyWaitSec = s.PolicyWaitSec;
            PingCount = s.Timeouts.PingCount; PingTimeoutMs = s.Timeouts.PingTimeoutMs; TcpTimeoutMs = s.Timeouts.TcpTimeoutMs;
            NetBiosTimeoutMs = s.Timeouts.NetBiosTimeoutMs; WmiTimeoutSec = s.Timeouts.WmiTimeoutSec; PerHostTimeoutSec = s.Timeouts.PerHostTimeoutSec;
            ProviderTimeoutSec = s.Timeouts.ProviderTimeoutSec;
            ParserFolder = s.ParserFolder; ParserColumns = string.Join(";", s.ParserColumns); RuleNameTemplate = s.RuleNameTemplate;
            ReflectionPollSec = s.ReflectionPollSec; ReflectionMaxMin = s.ReflectionMaxMin; Theme = s.Ui.Theme;
            ReadPowerInfo = !s.SkipPowerInfo;
            ServiceSetsText = string.Join("\r\n", s.ServiceSets.OrderBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase).Select(kv => kv.Key + " = " + string.Join(", ", kv.Value)));
            FillParserScripts(s.ParserScriptGuid);
            StateRules.Clear();
            foreach (var r in s.StateRules()) StateRules.Add(new StateRuleRow { Pattern = r.Pattern, Value = r.Value });
            OnPropertyChanged(null);
        }

        public override void OnActivated()
        {
            Load();
            FillScreenToggles();
            if (H.Connected && !_catalogLoaded) RefreshParserScripts();
        }

        private void FillScreenToggles()
        {
            var m = H.Main;
            if (m == null) return;
            ScreenToggles.Clear();
            foreach (var s in m.Screens.Where(m.CanHide))
            {
                var t = new ScreenToggle { Screen = s };
                t.Init(!m.IsHidden(s));
                ScreenToggles.Add(t);
            }
        }

        /// <summary>SCCM'deki script kataloğunu (SMS_Scripts, SADECE OKUR) okur; seçim korunur.</summary>
        private void RefreshParserScripts()
        {
            if (!H.RequireConnection()) return;
            var site = H.Site;
            string keep = H.S.ParserScriptGuid;   // her zaman kayıttan
            ParserScriptInfo = "SCCM'den script listesi okunuyor...";
            H.Jobs.StartSingle("SCCM script kataloğu (Ayarlar)", Module, ct => ScriptCatalog.List(site), (list, err, c) =>
            {
                if (list == null) { ParserScriptInfo = "Script listesi alınamadı: " + err; return; }
                _catalog.Clear();
                _catalog.AddRange(list);
                _catalogLoaded = true;
                FillParserScripts(keep);
            });
        }

        private void FillParserScripts(string guid)
        {
            guid = guid ?? "";
            CmScript extra = null;
            var sel = guid.Length == 0 ? UseScreenSelection : _catalog.FirstOrDefault(x => string.Equals(x.Guid, guid, StringComparison.OrdinalIgnoreCase));
            if (sel == null)
            {
                // Katalog henüz okunmadı (ya da script SCCM'de yok): KAYITTAKİ seçim gösterilir, kaybolmaz
                extra = sel = new CmScript { Guid = guid, Name = string.IsNullOrEmpty(H.S.ParserScriptName) ? guid : H.S.ParserScriptName, ApprovalText = _catalogLoaded ? "SCCM'de BULUNAMADI" : "kayıtlı", Approval = _catalogLoaded ? -1 : 3 };
            }
            _filling = true;
            try
            {
                ParserScripts.Clear();
                ParserScripts.Add(UseScreenSelection);
                foreach (var x in _catalog) ParserScripts.Add(x);
                if (extra != null) ParserScripts.Add(extra);
                _parserScript = sel ?? UseScreenSelection;
            }
            finally { _filling = false; }
            OnPropertyChanged("ParserScript");
            UpdateParserScriptInfo();
            // SCCM'de adı değişmişse kayıttaki gösterim adı güncellenir
            if (_catalogLoaded && sel != null && sel.Guid.Length > 0 && string.Equals(sel.Guid, H.S.ParserScriptGuid, StringComparison.OrdinalIgnoreCase) &&
                sel.Name != H.S.ParserScriptName && sel.IsApproved)
            {
                H.S.ParserScriptName = sel.Name;
                H.SaveSettings();
            }
        }

        /// <summary>Seçim ANINDA ayarlara yazılır (Kaydet beklenmez); onaysız / bulunamayan script kaydedilmez.</summary>
        private void PersistParserScript(CmScript v)
        {
            string g = v.Guid ?? "";
            if (string.Equals(g, H.S.ParserScriptGuid, StringComparison.OrdinalIgnoreCase)) return;
            if (g.Length > 0 && !v.IsApproved)
            {
                Ui.Warn("'" + v.Name + "' SCCM'de onaylı değil; Update Parser script'i olarak kaydedilmedi.");
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() => FillParserScripts(H.S.ParserScriptGuid)));
                return;
            }
            H.S.ParserScriptGuid = g;
            H.S.ParserScriptName = g.Length == 0 ? "" : v.Name;
            H.SaveSettings();
            H.Log(Module, "-", "Parser script'i degisti", OpState.Ok, g.Length == 0 ? "SCCM Script ekranindaki secim" : v.Name + " (" + g + ")");
            H.Status("Update Parser script'i kaydedildi: " + (g.Length == 0 ? "SCCM Script ekranındaki seçim" : v.Name));
        }

        private void UpdateParserScriptInfo()
        {
            var p = _parserScript;
            string list = _catalogLoaded ? _catalog.Count + " script (" + _catalog.Count(x => x.IsApproved) + " onaylı) SCCM'den okundu." : (H.Connected ? "Liste okunmadı." : "SCCM bağlantısı yok; liste bağlanınca okunur.");
            if (p == null || p.Guid.Length == 0) ParserScriptInfo = list + " Parser, SCCM Script ekranında seçili script'i kullanır.";
            else ParserScriptInfo = list + " Yazar: " + Or(p.Author) + (p.IsApproved ? "" : "  — ONAYSIZ / bulunamadı: Parser bu script'i çalıştıramaz");
        }

        private static string Or(string v) { return string.IsNullOrEmpty(v) ? "-" : v; }

        private void Save()
        {
            var s = H.S;
            var errs = new List<string>();
            foreach (var r in StateRules.Where(x => x.Pattern.Length > 0))
            {
                try { new Regex(r.Pattern); } catch { errs.Add("TS eşleme deseni geçersiz: " + r.Pattern); }
                if (!TsStateMapper.States.Contains(r.Value)) errs.Add("TS eşleme değeri '" + r.Value + "' geçersiz (" + string.Join(" / ", TsStateMapper.States) + ").");
            }
            if (!string.IsNullOrWhiteSpace(SmsServer) && !Regex.IsMatch(SmsServer.Trim(), "^[A-Za-z0-9][A-Za-z0-9._-]*$")) errs.Add("SMS Provider adı geçersiz.");
            var cols = (ParserColumns ?? "").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (cols.Count < 2 || cols[0] != "Hostname") errs.Add("Parser şeması en az 2 kolon olmalı ve ilk kolon 'Hostname' olmalı.");
            var sets = new Dictionary<string, List<string>>();
            int ln = 0;
            foreach (var raw in (ServiceSetsText ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                ln++;
                var line = raw.Trim();
                if (line.Length == 0) continue;
                int eq = line.IndexOf('=');
                string name = eq > 0 ? line.Substring(0, eq).Trim() : "";
                var list = eq > 0 ? AppSettings.ParseServiceList(line.Substring(eq + 1)) : new List<string>();
                if (name.Length == 0 || name.Length > 60 || list.Count == 0) { errs.Add("Servis şablonu satır " + ln + " geçersiz (biçim: Ad = servis1, servis2)."); continue; }
                if (sets.Keys.Any(k => string.Equals(k, name, StringComparison.CurrentCultureIgnoreCase))) { errs.Add("Servis şablonu adı tekrar ediyor: " + name); continue; }
                sets[name] = list;
            }
            if (errs.Count > 0) { Ui.Warn(string.Join("\n", errs)); return; }
            // Parser script'i burada YAZILMAZ: seçildiği anda kaydedilir (PersistParserScript).
            s.ServiceSets = sets;
            foreach (var k in s.TemplateExtras.Keys.ToList()) if (!sets.ContainsKey(k)) s.TemplateExtras.Remove(k);   // silinen / yeniden adlandırılan şablonun dosya-registry kısmı
            bool parserChanged = !cols.SequenceEqual(s.ParserColumns);
            s.SmsServer = (SmsServer ?? "").Trim();
            s.PingOnly = (PingOnly ?? "").Trim();
            var svc = AppSettings.ParseServiceList(Services);
            if (svc.Count > 0) s.Services = svc;
            s.MaxBatch = MaxBatch; s.ScriptTimeoutSec = ScriptTimeoutSec; s.PolicyWaitSec = PolicyWaitSec;
            s.Timeouts.PingCount = PingCount; s.Timeouts.PingTimeoutMs = PingTimeoutMs; s.Timeouts.TcpTimeoutMs = TcpTimeoutMs;
            s.Timeouts.NetBiosTimeoutMs = NetBiosTimeoutMs; s.Timeouts.WmiTimeoutSec = WmiTimeoutSec; s.Timeouts.PerHostTimeoutSec = PerHostTimeoutSec;
            s.Timeouts.ProviderTimeoutSec = ProviderTimeoutSec;
            s.ParserFolder = ParserFolder; s.ParserColumns = cols; s.RuleNameTemplate = RuleNameTemplate;
            s.ReflectionPollSec = ReflectionPollSec; s.ReflectionMaxMin = ReflectionMaxMin;
            s.SkipPowerInfo = !ReadPowerInfo;
            s.TsStateMap = StateRules.Where(x => x.Pattern.Length > 0).Select(x => new[] { x.Pattern, x.Value }).ToList();
            bool themeChanged = s.Ui.Theme != Theme;
            s.Ui.Theme = Theme;
            H.SaveSettings();
            H.ApplySettings();
            if (themeChanged) App.ApplyTheme(Theme);
            Load();
            H.Status("Ayarlar kaydedildi.");
            if (parserChanged) Ui.Info("Parser şeması değişti; yeni kolonlar uygulama yeniden açıldığında geçerli olur.");
        }
    }

    // ==================== Ana Menu ====================

    /// <summary>
    /// Ana Menü kartları için ekran bilgisi (XAML: {Binding Show[DeviceCheck]} / {Binding Open[DeviceCheck]}).
    /// Anahtar ekran sınıfının adının başıdır. Gizlenen ekranın kartı da gizlenir; kısayol metni görünen sıraya göre yazılır.
    /// </summary>
    public sealed class ScreenMap
    {
        private readonly bool _openText;
        public ScreenMap(bool openText) { _openText = openText; }

        public object this[string key]
        {
            get
            {
                var m = AppHost.Current.Main;
                var vm = m == null || m.Screens == null ? null : m.Screens.FirstOrDefault(x => x.GetType().Name.StartsWith(key ?? "-", StringComparison.Ordinal));
                if (!_openText) return vm != null && !m.IsHidden(vm) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                var nav = m == null || vm == null || m.NavItems == null ? null : m.NavItems.FirstOrDefault(n => ReferenceEquals(n.Screen, vm));
                return nav != null && nav.Shortcut.Length > 0 ? "Aç  (" + nav.Shortcut + ")" : "Aç";
            }
        }
    }

    public sealed class HomeViewModel : ScreenViewModel
    {
        /// <summary>Kart görünürlüğü (gizlenen ekranın kartı da gizlenir).</summary>
        public ScreenMap Show { get { return new ScreenMap(false); } }
        /// <summary>"Aç (Ctrl+N)" düğme metni: kısayol, menüde görünen sıraya göre.</summary>
        public ScreenMap Open { get { return new ScreenMap(true); } }
        private readonly DispatcherTimer _timer;
        public override string Title { get { return "Ana Menü"; } }
        public override string Glyph { get { return ""; } }
        public ObservableCollection<AuditRow> Recent { get; private set; }
        public ICommand ConnectCommand { get; private set; }
        public ICommand GoCommand { get; private set; }

        public HomeViewModel()
        {
            Recent = new ObservableCollection<AuditRow>();
            ConnectCommand = new RelayCommand(() => H.Connect(H.S.SmsServer, false), () => !H.Connecting);
            GoCommand = new RelayCommand(p => { var n = p as string; var vm = H.Main.Screens.FirstOrDefault(x => x.GetType().Name.StartsWith(n ?? "-", StringComparison.Ordinal)); if (vm != null) H.Main.Navigate(vm); });
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (s, e) => { if (H.Main != null && ReferenceEquals(H.Main.CurrentScreen, this)) Raise(); };
            _timer.Start();
            H.SiteChanged += (s, e) => Raise();
            H.AdChanged += (s, e) => Raise();
        }

        public override void OnActivated()
        {
            Raise();
            Recent.Clear();
            H.Audit.Flush(1000);
            foreach (var e in AuditLog.ReadFile(AuditLog.FileFor(DateTime.Now)).Take(10)) Recent.Add(AuditRow.From(e));
        }

        private void Raise() { OnPropertyChanged(null); }

        public string SiteText { get { return (string.IsNullOrEmpty(H.S.SmsServer) ? "SMS Provider tanımlı değil" : "SMS Provider: " + H.S.SmsServer) + "\n" + H.SiteStatus; } }
        public string AdText
        {
            get
            {
                var st = H.Ad.LastStatus;
                return H.AdSummary + (st.Count > 0 ? "\n" + string.Join("\n", st.Select(x => x.Text)) : "") + (H.Ad.IsLoading ? "\n" + H.Ad.ProgressText : "");
            }
        }

        private static string Counts(ResultView v)
        {
            if (v == null || v.TotalCount == 0) return "Henüz kontrol yok";
            return "Tamam " + v.OkCount + " · Uyarı " + v.WarnCount + " · Hata " + v.FailCount + (v.PendingCount > 0 ? " · Bekleyen " + v.PendingCount : "") + "\nToplam " + v.TotalCount + " cihaz";
        }

        public string CheckText { get { return H.Main == null ? "" : Counts(H.Main.DeviceCheck.Results); } }
        public string ScriptText
        {
            get
            {
                if (H.Main == null) return "";
                var s = H.Main.Scripts;
                return s.CatalogInfo + "\nSonuç bekleyen: " + H.Poller.Count + "\n" + Counts(s.Results).Split('\n')[0];
            }
        }
        public string ParserText { get { return H.Main == null ? "" : (H.Main.Parser.InfoText.Length > 0 ? H.Main.Parser.InfoText : "Tablo boş"); } }
        public string TsText
        {
            get
            {
                if (H.Main == null) return "";
                var t = H.Main.TaskSequence;
                var dist = string.Join(" · ", t.Distribution.Where(d => d.Count > 0).Select(d => d.Text));
                return (t.ActiveTs != null ? "Aktif TS: " + t.ActiveTs.Name : "Aktif TS seçili değil") + "\n" + (dist.Length > 0 ? dist : "Son sorguda durum yok");
            }
        }
        public string CollText
        {
            get
            {
                var c = H.S.Collections;
                return c.Count + " koleksiyon tanımlı" + (c.Count > 0 ? "\n" + string.Join(", ", c.Select(x => x.Short).Take(6)) + (c.Count > 6 ? " ..." : "") : "");
            }
        }
    }
}
