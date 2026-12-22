using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class ServiceMemo
    {
        public bool Online;
        public List<ServiceState> Detail = new List<ServiceState>();
    }

    /// <summary>Kontrol akışı (Kontrol Et / AD Yapısı / TS Kontrol) ve sonuçların tabloya yazılması — tek yerde.</summary>
    public static class CheckApply
    {
        private static AppHost H { get { return AppHost.Current; } }

        public static JobInfo RunCheck(ResultView view, string module, string title, IList<string> hosts, CheckProfile profile, TsDefinition ts,
            bool withSccm, Dictionary<string, ServiceMemo> memo)
        {
            var cols = new List<string>(Cols.CheckBasic);
            if (profile != CheckProfile.Quick) cols.AddRange(Cols.Services);
            if (profile == CheckProfile.Full) cols.Add("OS_Build_Anlik");
            bool power = profile != CheckProfile.Quick && !H.S.SkipPowerInfo;
            if (power) cols.AddRange(Cols.Power);
            bool hostInfo = profile != CheckProfile.Quick && view.HasColumn("Mavi_Ekran");
            if (hostInfo) cols.AddRange(Cols.HostInfo);
            // Dosya / registry kontrolü: kutu doluysa ve kolon gizlenmemişse (gizli kolon için uzak sorgu yapılmaz)
            var ex = (H.S.CheckExtras ?? new CheckExtras()).Normalized();
            bool fileChk = profile != CheckProfile.Quick && ex.FilePath.Length > 0 && view.IsColumnShown("Dosya_Kontrol");
            bool regChk = profile != CheckProfile.Quick && ex.RegPath.Length > 0 && view.IsColumnShown("Registry_Degeri");
            if (fileChk) cols.Add("Dosya_Kontrol");
            if (regChk) cols.Add("Registry_Degeri");
            if (profile == CheckProfile.Full && ts != null) cols.AddRange(Cols.Ts);
            bool sccm = withSccm && H.Connected;
            if (sccm) cols.AddRange(Cols.Sccm);
            view.SetPending(hosts, cols.Where(view.HasColumn), true);
            if (withSccm && !H.Connected && view.HasColumn("SCCM_Kayit"))
                foreach (var h in hosts) view.Set(h, new Dictionary<string, string> { { "SCCM_Kayit", "Sorgulanmadi (SCCM baglantisi yok)" } });

            var ctx = new CheckContext
            {
                Reach = H.Reach,
                Services = H.S.Services.ToList(),
                Profile = profile,
                TsPackageId = ts != null ? ts.PackageId : "",
                TsDeploymentId = ts != null ? (ts.DeploymentId ?? "") : "",
                Site = H.Site,
                ReadPower = power,
                ReadHostInfo = hostInfo,
                FilePath = fileChk ? ex.FilePath : "",
                RegPath = regChk ? ex.RegPath : "",
                RegValue = regChk ? ex.RegValue : ""
            };
            string tsName = ts != null ? ts.Name : "";
            Action<JobOutcome<DeviceCheckResult>> apply = o => ApplyCheck(view, o, profile, tsName, memo, power, fileChk, regChk);
            Func<string, System.Threading.CancellationToken, DeviceCheckResult> work = (h, ct) => DeviceCheckService.Run(h, ctx, ct);
            var list = hosts.ToList();
            if (!sccm) return H.Jobs.Start(title, module, list, work, apply);

            var job = H.Jobs.CreateJob(title, module, list.Count);
            job.Phase = "SCCM kayıtları alınıyor (toplu sorgu)";
            var site = H.Site;
            var defs = H.S.Collections.ToList();
            H.Jobs.StartSingle(title, module,
                ct => Tuple.Create(DeviceRepository.GetDeviceMap(site, list), defs.Count > 0 ? CollectionService.GetDirectMap(site, defs.Select(d => d.Id)) : null),
                (snap, err, cancelled) =>
                {
                    if (snap != null) ApplySnapshot(view, list, snap.Item1, snap.Item2, defs);
                    else ApplySnapshotError(view, list, cancelled ? Texts.Cancelled : err);
                    if (!job.IsRunning) { foreach (var h in list) view.ResolvePending(h, Texts.Cancelled); return; }
                    job.Phase = "";
                    H.Jobs.Start(title, module, list, work, apply, null, job);
                }, job);
            return job;
        }

        /// <summary>Apply-Snapshot: kayıt + Boundary Group(s) / OS Build + koleksiyon üyelikleri.</summary>
        public static void ApplySnapshot(ResultView view, IList<string> hosts, Dictionary<string, SccmDeviceInfo> devices, Dictionary<string, CollDirect> coll, List<CollectionDef> defs)
        {
            var collErr = coll == null ? new List<string>() : defs.Select(c => { CollDirect m; return coll.TryGetValue(c.Id, out m) && !m.Ok ? c.Short + ": " + m.Error : null; }).Where(x => x != null).ToList();
            foreach (var h in hosts)
            {
                var info = DeviceRepository.Find(devices, h);
                var rf = info != null ? info.Ref : null;
                string rid = rf != null ? rf.ResourceId.ToString() : "";
                var v = new Dictionary<string, string>
                {
                    { "SCCM_Kayit", DeviceRepository.KayitText(info) },
                    { "ResourceId", rid },
                    { "Boundary_Groups", info != null ? info.BoundaryGroups : "" },
                    { "OS_Build", info != null ? info.OsBuild : "" }
                };
                if (view.HasColumn("Uye_Koleksiyonlar")) v["Uye_Koleksiyonlar"] = rf != null ? CollectionService.FormatMembership(defs, coll, rf.ResourceId) : "";
                view.Set(h, v.Where(kv => view.HasColumn(kv.Key) || kv.Key == "ResourceId").ToDictionary(kv => kv.Key, kv => kv.Value));
                string d = "SCCM: " + v["SCCM_Kayit"] + " (ResourceID=" + rid + ")" + (info != null && !info.Ok ? " - " + info.Error : "") +
                           "  | Boundary Group(s): " + v["Boundary_Groups"] + "  | OS Build: " + v["OS_Build"];
                if (coll != null) d += "\r\nUye koleksiyonlar (direct): " + (v.ContainsKey("Uye_Koleksiyonlar") ? v["Uye_Koleksiyonlar"] : "") + (collErr.Count > 0 ? "  | Okunamayan: " + string.Join("; ", collErr) : "");
                view.AddDetail(h, d);
            }
        }

        public static void ApplySnapshotError(ResultView view, IList<string> hosts, string err)
        {
            string msg = "Islem hatasi: " + err;
            foreach (var h in hosts)
            {
                var v = new Dictionary<string, string> { { "SCCM_Kayit", "Sorgulanamadi" }, { "Uye_Koleksiyonlar", "" }, { "Boundary_Groups", "" }, { "OS_Build", "" }, { "Hata_Not", ShortText.Reason(msg) } };
                view.Set(h, v.Where(kv => view.HasColumn(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
                view.AddDetail(h, "SMS Provider sorgusu: " + msg);
            }
        }

        /// <summary>Update-GridFromCheck + Update-FromCheck birleşimi.</summary>
        public static void ApplyCheck(ResultView view, JobOutcome<DeviceCheckResult> o, CheckProfile profile, string tsName, Dictionary<string, ServiceMemo> memo, bool power,
            bool fileChk = false, bool regChk = false)
        {
            string h = o.Host;
            if (!o.Ok || o.Result == null)
            {
                view.ResolvePending(h, o.PendingFill);
                if (view.HasColumn("Hata_Not")) view.Set(h, new Dictionary<string, string> { { "Hata_Not", ShortText.Reason(o.ErrorText) } });
                view.AddDetail(h, "Kontrol: " + o.ErrorText);
                return;
            }
            var r = o.Result;
            var ad = H.Ad.Lookup(h);
            var v = new Dictionary<string, string>
            {
                { "DNS_Durumu", ShortText.Dns(r.Reach.DnsText) },
                { "Online_mi", ShortText.Online(r.Reach.OnlineText) },
                { "AD_Durumu", ad.Status },
                { "AD_LastLogon", ad.LastLogon },
                { "IP", r.Reach.PingIp }
            };
            if (r.Services != null)
            {
                v["Calisan_Servisler"] = r.Services.Running;
                v["Calismayan_Servisler"] = r.Services.NotRunning;
                v["CcmExec_Durumu"] = r.Services.CcmExec;
                if (memo != null) memo[h] = new ServiceMemo { Online = r.Reach.Online, Detail = r.Services.Detail };
            }
            if (profile == CheckProfile.Full) v["OS_Build_Anlik"] = r.OsLive != null ? r.OsLive.Build : "";
            if (power)
            {
                if (r.Power != null) { v["Son_Acilis"] = r.Power.LastBoot; v["Son_Kapanma"] = r.Power.LastShutdown; v["Calisma_Suresi"] = r.Power.Uptime; }
                else
                {
                    string nc = !r.Reach.Online ? Texts.Unreachable : r.Reach.Identity == IdentityState.Exempt ? "Kontrol edilmedi (sadece ping)" : "Kontrol edilmedi";
                    v["Son_Acilis"] = nc; v["Son_Kapanma"] = nc; v["Calisma_Suresi"] = "";
                }
            }
            if (profile != CheckProfile.Quick && view.HasColumn("Mavi_Ekran"))
            {
                if (r.Bsod != null)
                {
                    v["Oturum_Acan"] = r.LoggedOnUser ?? "";
                    v["Mavi_Ekran"] = r.Bsod.Status;
                    v["Minidump_Sayisi"] = r.Bsod.Ok ? r.Bsod.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                    v["Son_Mavi_Ekran"] = r.Bsod.LastDump;
                }
                else
                {
                    string nc = !r.Reach.Online ? Texts.Unreachable : r.Reach.Identity == IdentityState.Exempt ? "Kontrol edilmedi (sadece ping)" : "Kontrol edilmedi";
                    v["Oturum_Acan"] = nc; v["Mavi_Ekran"] = nc; v["Minidump_Sayisi"] = ""; v["Son_Mavi_Ekran"] = "";
                }
            }
            if (fileChk || regChk)
            {
                string nc = !r.Reach.Online ? Texts.Unreachable : r.Reach.Identity == IdentityState.Exempt ? "Kontrol edilmedi (sadece ping)" : "Kontrol edilmedi";
                if (fileChk) v["Dosya_Kontrol"] = r.File != null ? r.File.Text : nc;
                if (regChk) v["Registry_Degeri"] = r.Registry != null ? r.Registry.Text : nc;
            }
            string err = string.Join(" | ", new[] { ad.Detail, r.ErrorMessage }.Where(x => !string.IsNullOrEmpty(x)));
            string note = ShortText.Reason(err, r.Reach.DnsText, r.Reach.OnlineText);
            string d = "Kontrol: DNS=" + r.Reach.DnsText + "; Online=" + r.Reach.OnlineText + "; IP=" + r.Reach.PingIp + "; Kimlik=" + r.Reach.IdentityText + "; AD=" + ad.Status + "; LastLogon=" + ad.LastLogon +
                       (r.Services != null ? "; Calisan=" + r.Services.Running + "; Calismayan=" + r.Services.NotRunning + "; CcmExec=" + r.Services.CcmExec : "") +
                       (err.Length > 0 ? "\r\nNot: " + err : "");
            if (ad.Domains.Count > 1 && H.S.ShowAdDuplicates) d += "\r\nAD'de " + ad.Domains.Count + " kayit: " + string.Join(", ", ad.Domains);
            if (r.OsLive != null) d += "\r\n" + r.OsLive.Detail;
            if (r.Power != null) d += "\r\n" + r.Power.Detail;
            if (r.LoggedOnUser != null) d += "\r\nOturum acan: " + r.LoggedOnUser;
            if (r.Bsod != null) d += "\r\n" + r.Bsod.Detail;
            if (r.File != null) d += "\r\n" + r.File.Detail;
            if (r.Registry != null) d += "\r\n" + r.Registry.Detail;
            if (r.Ts != null)
            {
                var tv = TsStateMapper.Map(r.Ts, H.StateRules);
                v["TS_Durum"] = tv.Durum; v["TS_Adim"] = tv.Adim; v["TS_HataKodu"] = tv.Kod; v["TS_SonGuncelleme"] = tv.Zaman;
                if (note.Length == 0 && r.Reach.Online && !r.Ts.Ok) note = ShortText.Reason(r.Ts.Error);
                d += "\r\nTS (" + tsName + "):\r\n" + tv.Detail;
                H.Store.Get(h).Raw["TS durumu (ham)"] = tv.Detail;
            }
            v["Hata_Not"] = note;
            if (profile == CheckProfile.Quick && view.HasColumn("Islem_Sonucu")) { v["Son_Islem"] = "AD yapisi kontrolu"; v["Islem_Sonucu"] = "AD: " + ad.Status; }
            view.Set(h, v.Where(kv => view.HasColumn(kv.Key) || kv.Key == "IP").ToDictionary(kv => kv.Key, kv => kv.Value), profile == CheckProfile.Quick ? (OpState?)OpState.None : null);
            view.AddDetail(h, d);
        }
    }

    /// <summary>Cihaz Kontrolü: Panel 1 "Kontrol Et" + "AD Yapısı Kontrolü" + "Servisleri Başlat" ve ts_tool "Kontrol Et".</summary>
    public sealed class DeviceCheckViewModel : HostScreenViewModel
    {
        private readonly Dictionary<string, ServiceMemo> _svc = NameMap.Create<ServiceMemo>();
        private int _profile;

        public override string Title { get { return "Cihaz Kontrolü"; } }
        public override string Glyph { get { return ""; } }

        public ICommand CheckCommand { get; private set; }
        public ICommand RecheckCommand { get; private set; }
        public ICommand FixCommand { get; private set; }
        public List<string> Profiles { get; private set; }

        public DeviceCheckViewModel()
        {
            Profiles = new List<string>
            {
                "Hızlı (AD yapısı): DNS + Online + AD",
                "Standart: + servisler + CcmExec",
                "Tam (TS hariç): + SCCM kaydı + Boundary + OS Build + koleksiyonlar",
                "Tam + aktif Task Sequence durumu"
            };
            // Kayıtlı "Full" = eski Tam (aktif TS dahil) — davranış korunur
            _profile = H.S.DefaultProfile == "Quick" ? 0 : H.S.DefaultProfile == "FullNoTs" ? 2 : H.S.DefaultProfile == "Full" ? 3 : 1;
            InitResults(new ResultView("DeviceCheck", Cols.Make("Hostname", "DNS_Durumu", "Online_mi", "IP", "AD_Durumu", "AD_LastLogon", "Calisan_Servisler", "Calismayan_Servisler",
                "CcmExec_Durumu", "SCCM_Kayit", "Boundary_Groups", "OS_Build", "OS_Build_Anlik", "Son_Acilis", "Son_Kapanma", "Calisma_Suresi", "Oturum_Acan", "Mavi_Ekran", "Minidump_Sayisi", "Son_Mavi_Ekran",
                "Dosya_Kontrol", "Registry_Degeri", "Uye_Koleksiyonlar", "TS_Durum", "TS_Adim", "TS_HataKodu", "TS_SonGuncelleme",
                "Son_Islem", "Islem_Sonucu", "Hata_Not")));
            Results.AutoRefreshAction = () =>
            {
                var hosts = Results.Hosts().ToList();
                if (hosts.Count == 0) return;
                H.Log(Module, "-", "Otomatik yenileme", OpState.Ok, hosts.Count + " cihaz");
                Run(hosts, false);
            };
            Results.ContextMenuBuilder = () => new List<MenuEntry>
            {
                new MenuEntry { Header = "Seçilileri yeniden kontrol et (F5)", Execute = Recheck },
                new MenuEntry { Header = "Servisleri başlat (seçili)", Execute = Fix },
                new MenuEntry { Header = "Uzak Yazılım Merkezi'nde aç (seçili cihazlar)", Execute = () => { var s = Results.SelectedHosts; if (s.Count > 0) H.Main.OpenSoftwareCenter(s, false); } }
            };
            CheckCommand = new RelayCommand(() => Check(), () => !IsBusy);
            RecheckCommand = new RelayCommand(Recheck, () => !IsBusy);
            FixCommand = new RelayCommand(Fix, () => !IsBusy);
            ServiceSets = new ObservableCollection<string>();
            SaveSetCommand = new RelayCommand(SaveSet);
            DeleteSetCommand = new RelayCommand(DeleteSet, () => _selectedSet != null);
            LoadServiceSets();
        }

        public int ProfileIndex
        {
            get { return _profile; }
            set
            {
                if (!SetProperty(ref _profile, value)) return;
                H.S.DefaultProfile = value == 0 ? "Quick" : value == 2 ? "FullNoTs" : value == 3 ? "Full" : "Standard";
                H.SaveSettings();
            }
        }

        public CheckProfile Profile { get { return _profile == 0 ? CheckProfile.Quick : _profile >= 2 ? CheckProfile.Full : CheckProfile.Standard; } }

        /// <summary>Yalnız "Tam + aktif Task Sequence" profilinde TS durumu okunur.</summary>
        public bool WithTs { get { return _profile == 3; } }

        public string ServicesText
        {
            get { return string.Join(", ", H.S.Services); }
            set
            {
                var l = AppSettings.ParseServiceList(value);
                if (l.Count == 0) { OnPropertyChanged(); return; }
                H.S.Services = l;
                H.SaveSettings();
                OnPropertyChanged();
                SyncSelectedSet();
            }
        }

        // ---------- dosya / registry kontrolü (RemoteServiceManager'daki kutuların karşılığı; WMI ile, SMB / Remote Registry yok) ----------

        private CheckExtras Ex { get { if (H.S.CheckExtras == null) H.S.CheckExtras = new CheckExtras(); return H.S.CheckExtras; } }

        public string FilePathText
        {
            get { return Ex.FilePath ?? ""; }
            set { SetExtra(x => x.FilePath = (value ?? "").Trim(), "FilePathText"); var e = Ex.FilePath.Length > 0 ? RemoteFileReader.Validate(Ex.FilePath) : null; if (e != null) H.Status("Dosya yolu: " + e); }
        }

        public string RegPathText
        {
            get { return Ex.RegPath ?? ""; }
            set { SetExtra(x => x.RegPath = (value ?? "").Trim(), "RegPathText"); var e = Ex.RegPath.Length > 0 ? RemoteRegistryReader.Validate(Ex.RegPath, Ex.RegValue) : null; if (e != null) H.Status("Registry yolu: " + e); }
        }

        public string RegValueText
        {
            get { return Ex.RegValue ?? ""; }
            set { SetExtra(x => x.RegValue = (value ?? "").Trim(), "RegValueText"); }
        }

        private void SetExtra(Action<CheckExtras> set, string prop)
        {
            var before = Ex.Normalized();
            set(Ex);
            if (!before.SameAs(Ex)) H.SaveSettings();
            OnPropertyChanged(prop);
            SyncSelectedSet();
        }

        private void RaiseExtras() { OnPropertyChanged("FilePathText"); OnPropertyChanged("RegPathText"); OnPropertyChanged("RegValueText"); }

        private CheckExtras ExtrasOf(string set)
        {
            CheckExtras e;
            return set != null && H.S.TemplateExtras.TryGetValue(set, out e) && e != null ? e.Normalized() : new CheckExtras().Normalized();
        }

        // ---------- şablonlar: servisler + dosya yolu + registry yolu + registry değeri ----------

        private string _selectedSet;
        private bool _syncing;
        public ObservableCollection<string> ServiceSets { get; private set; }
        public ICommand SaveSetCommand { get; private set; }
        public ICommand DeleteSetCommand { get; private set; }

        /// <summary>Şablon seçilince servis, dosya ve registry kutuları o şablonla doldurulur (kutulara yine elle yazılabilir).</summary>
        public string SelectedServiceSet
        {
            get { return _selectedSet; }
            set
            {
                if (!SetProperty(ref _selectedSet, value) || _syncing || value == null) return;
                List<string> l;
                if (!H.S.ServiceSets.TryGetValue(value, out l) || l.Count == 0) return;
                H.S.Services = l.ToList();
                H.S.CheckExtras = ExtrasOf(value);
                H.SaveSettings();
                OnPropertyChanged("ServicesText");
                RaiseExtras();
                OnPropertyChanged("ServiceSetHint");
                var x = H.S.CheckExtras;
                H.Status("Şablon uygulandı: " + value + " (" + string.Join(", ", l) + ")" + (x.FilePath.Length > 0 ? " · dosya: " + x.FilePath : "") +
                         (x.RegPath.Length > 0 ? " · registry: " + x.RegPath + (x.RegValue.Length > 0 ? " : " + x.RegValue : "") : ""));
            }
        }

        public string ServiceSetHint
        {
            get { return _selectedSet == null ? "(özel — 'Şablon olarak kaydet' servis, dosya ve registry kutularını birlikte saklar)" : ""; }
        }

        private void LoadServiceSets()
        {
            _syncing = true;
            try
            {
                ServiceSets.Clear();
                foreach (var k in H.S.ServiceSets.Keys.OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase)) ServiceSets.Add(k);
            }
            finally { _syncing = false; }
            SyncSelectedSet();
        }

        /// <summary>Kutudaki liste bir şablonla birebir aynıysa o şablon seçili görünür, değilse "özel".</summary>
        private void SyncSelectedSet()
        {
            var cur = H.S.Services;
            var ex = Ex;
            string match = H.S.ServiceSets.Where(kv => kv.Value.Count == cur.Count && kv.Value.Zip(cur, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)).All(x => x) &&
                                                       ExtrasOf(kv.Key).SameAs(ex))
                .Select(kv => kv.Key).OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault();
            _syncing = true;
            try { SelectedServiceSet = match; }
            finally { _syncing = false; }
            OnPropertyChanged("ServiceSetHint");
        }

        private void SaveSet()
        {
            var ex = Ex.Normalized();
            string what = "Servisler: " + string.Join(", ", H.S.Services) +
                          (ex.FilePath.Length > 0 ? "\nDosya: " + ex.FilePath : "") +
                          (ex.RegPath.Length > 0 ? "\nRegistry: " + ex.RegPath + (ex.RegValue.Length > 0 ? " : " + ex.RegValue : " : (Varsayılan)") : "");
            var name = Ui.Prompt("Şablon kaydet", what + "\n\nŞablon adı:", _selectedSet ?? "");
            if (name == null) return;
            name = name.Trim();
            if (name.Length == 0 || name.Length > 60) { Ui.Warn("Şablon adı 1-60 karakter olmalı."); return; }
            var existing = H.S.ServiceSets.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.CurrentCultureIgnoreCase));
            if (existing != null)
            {
                if (!Ui.Confirm("'" + existing + "' şablonu zaten var. Üzerine yazılsın mı?")) return;
                H.S.ServiceSets.Remove(existing);
                H.S.TemplateExtras.Remove(existing);
            }
            H.S.ServiceSets[name] = H.S.Services.ToList();
            if (ex.IsEmpty) H.S.TemplateExtras.Remove(name); else H.S.TemplateExtras[name] = ex;
            H.SaveSettings();
            LoadServiceSets();
            H.Status("Şablon kaydedildi: " + name);
        }

        private void DeleteSet()
        {
            var name = _selectedSet;
            if (name == null) { Ui.Info("Silmek için listeden bir şablon seçin."); return; }
            if (!Ui.Confirm("'" + name + "' şablonu silinsin mi?\n(Kutulardaki servis / dosya / registry değerleri değişmez.)")) return;
            H.S.ServiceSets.Remove(name);
            H.S.TemplateExtras.Remove(name);
            H.SaveSettings();
            LoadServiceSets();
        }

        public string ActiveTsText
        {
            get { var t = ActiveTs(); return t == null ? "Aktif TS: yok (Task Sequence ekranından seçin)" : "Aktif TS: " + t.Name + " [" + t.PackageId + "]"; }
        }

        public static TsDefinition ActiveTs()
        {
            var s = AppHost.Current.S;
            return s.TsDefs.FirstOrDefault(t => t.Name == s.ActiveTs);
        }

        public override void OnActivated() { OnPropertyChanged("ActiveTsText"); OnPropertyChanged("ServicesText"); RaiseExtras(); LoadServiceSets(); }

        /// <summary>Kontrol Et: Hedefler listesindeki tüm cihazlar; tablo baştan kurulur.</summary>
        public void Check()
        {
            if (!EnsureIdle()) return;
            var v = H.Targets.Valid.ToList();
            if (v.Count == 0) { Ui.Warn("En az bir geçerli bilgisayar adı girin (sağdaki Hedefler paneli)."); return; }
            Results.Clear();
            _svc.Clear();
            Run(v, true);
        }

        public void Recheck()
        {
            if (!EnsureIdle()) return;
            var sel = Results.SelectedHosts;
            if (sel.Count == 0) { Ui.Info("Tabloda satır seçin (ya da 'Kontrol Et' ile tüm Hedefleri kontrol edin)."); return; }
            Run(sel, false);
        }

        public void RunFor(IList<string> hosts)
        {
            if (!EnsureIdle()) return;
            Run(hosts.ToList(), false);
        }

        private void Run(List<string> hosts, bool fresh)
        {
            var p = Profile;
            var ts = p == CheckProfile.Full && WithTs ? ActiveTs() : null;
            if (WithTs && ts == null) H.Status("Aktif TS seçili değil; Tam kontrol TS durumu olmadan yapıldı (Task Sequence ekranından aktif TS seçin).");
            string title = p == CheckProfile.Quick ? "AD yapısı kontrolü" : "Kontrol";
            Track(CheckApply.RunCheck(Results, Module, title, hosts, p, ts, p == CheckProfile.Full, _svc));
            RememberOp(title, hosts, hs => Run(hs, false), false);
        }

        /// <summary>Servisleri Başlat: son kontrolde durmuş servisi olan ÇEVRİMİÇİ cihazlar (seçim varsa yalnız seçililer).</summary>
        public void Fix()
        {
            if (!EnsureIdle()) return;
            var sel = NameMap.Set();
            foreach (var h in Results.SelectedHosts) sel.Add(h);
            var targets = _svc.Where(kv => kv.Value.Online && (sel.Count == 0 || sel.Contains(kv.Key)) && ServiceStarter.NeedsFix(kv.Value.Detail)).ToList();
            if (targets.Count == 0)
            {
                Ui.Info("Başlatılacak bir servis bulunamadı (" + (sel.Count > 0 ? "seçili satırlarda " : "") + "hepsi çalışıyor / bulunamadı / erişilemedi ya da makine çevrimdışı). Önce 'Standart' ya da 'Tam' profille kontrol edin.");
                return;
            }
            var hosts = targets.Select(t => t.Key).ToList();
            var c = ConfirmDialog.Show("Servisleri Başlat", "Durdurulmuş servisler (" + string.Join(", ", H.S.Services) + ")", hosts,
                sel.Count > 0 ? "seçili satırlar" : "tablodaki tüm cihazlar", "Yalnız önceki kontrolde durmuş görünen servisler başlatılır (20 sn beklenir).");
            if (c == null) return;
            var memo = targets.ToDictionary(t => t.Key, t => t.Value.Detail, StringComparer.OrdinalIgnoreCase);
            if (c.DryRun)
            {
                foreach (var t in targets)
                {
                    var stopped = t.Value.Detail.Where(s => s.Status != "Running" && s.Status != "NotFound" && s.Status != "Erisilemedi").Select(s => s.Name);
                    Results.Set(t.Key, new Dictionary<string, string> { { "Son_Islem", "Servis baslat" }, { "Islem_Sonucu", "DRY-RUN: baslatilacak " + string.Join(",", stopped) } }, OpState.Warn);
                }
                H.Log(Module, "-", "Servis baslat [DRY-RUN]", OpState.Warn, hosts.Count + " cihaz");
                return;
            }
            H.Log(Module, "-", "Servis baslat BASLADI", OpState.Ok, hosts.Count + " cihaz");
            foreach (var h in hosts) Results.Set(h, new Dictionary<string, string> { { "Son_Islem", Texts.Pending }, { "Islem_Sonucu", Texts.Pending } }, OpState.None);
            Track(H.Jobs.Start("Servis başlatma", Module, hosts, (h, ct) => ServiceStarter.Fix(h, memo[h]), o =>
            {
                if (!o.Ok || o.Result == null)
                {
                    Results.Set(o.Host, new Dictionary<string, string> { { "Son_Islem", "Servis baslat" }, { "Islem_Sonucu", ShortText.Reason(o.ErrorText) } }, OpState.Fail);
                    Results.AddDetail(o.Host, "Servis baslatma: " + o.ErrorText);
                    H.Log(Module, o.Host, "Servis baslat", OpState.Fail, o.ErrorText);
                    return;
                }
                var f = ServiceStarter.ToOutcome(o.Result);
                ServiceMemo m;
                if (_svc.TryGetValue(o.Host, out m)) m.Detail = f.ServiceDetail;   // sonraki "Servisleri Baslat" guncel duruma gore
                Results.Set(o.Host, new Dictionary<string, string>
                {
                    { "Calisan_Servisler", f.Running }, { "Calismayan_Servisler", f.NotRunning }, { "Son_Islem", "Servis baslat" }, { "Islem_Sonucu", f.ShortResult }
                }, f.State);
                Results.AddDetail(o.Host, f.Detail + "\r\nOzet: " + f.Summary);
                H.Log(Module, o.Host, "Servis baslat", f.State, f.Summary);
            }));
            RememberOp("Servis başlatma", hosts, hs => Fix(), true);
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Kontrol Et (Hedefler)", Screen = Title, Execute = Check };
            yield return new PaletteCommand { Text = "Seçilileri yeniden kontrol et", Screen = Title, Execute = Recheck };
            yield return new PaletteCommand { Text = "Servisleri başlat", Screen = Title, Execute = Fix };
        }
    }
}
