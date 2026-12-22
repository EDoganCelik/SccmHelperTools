using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>Alt paneldeki güncelleme satırı (tek cihazın CCM_SoftwareUpdate listesi).</summary>
    public sealed class UpdateItemRow
    {
        public string Name { get; set; }
        public string Kb { get; set; }
        public string State { get; set; }
        public string Percent { get; set; }
        public string ErrorCode { get; set; }
        public string Deadline { get; set; }
        /// <summary>ok | warn | fail | "" (satır rengi)</summary>
        public string Kind { get; set; }
    }

    public sealed class UpdateCheckResult
    {
        public ReachResult Reach;
        public ServiceCheck Svc;
        public UpdateStatus Status;
        public OsBuildInfo Os;
        public PowerInfo Power;
    }

    /// <summary>
    /// Güncelleme Durumu (RemoteServiceManager "Patch" sekmesinin karşılığı, SADECE OKUR):
    /// cihaz başına CCM_SoftwareUpdate özeti + bekleyen yeniden başlatma + ilgili servisler + OS build + açılış/kapanma.
    /// Seçili (ya da "Tek cihaz" ile sorgulanan) cihazın güncelleme listesi alt panelde gösterilir.
    /// </summary>
    public sealed class UpdatesViewModel : HostScreenViewModel
    {
        private readonly Dictionary<string, UpdateStatus> _details = NameMap.Create<UpdateStatus>();
        private readonly Dictionary<string, ServiceMemo> _svc = NameMap.Create<ServiceMemo>();
        private string _single = "";
        private string _detailHost = "";
        private string _detailTitle = "Alt panel: tabloda bir satır seçin ya da 'Tek cihaz' ile sorgulayın.";
        private string _pendingSelect;

        public override string Title { get { return "Güncelleme Durumu"; } }
        public override string Glyph { get { return ""; } }

        public ObservableCollection<UpdateItemRow> DetailItems { get; private set; }
        public ICommand CheckCommand { get; private set; }
        public ICommand RecheckCommand { get; private set; }
        public ICommand SingleCommand { get; private set; }
        public ICommand ScanCommand { get; private set; }
        public ICommand EvalCommand { get; private set; }
        public ICommand ScanEvalCommand { get; private set; }
        public ICommand FixCommand { get; private set; }
        public ICommand ExportDetailCommand { get; private set; }
        public ICommand CopyDetailCommand { get; private set; }
        public ICommand OpenSoftwareCenterCommand { get; private set; }

        public UpdatesViewModel()
        {
            DetailItems = new ObservableCollection<UpdateItemRow>();
            InitResults(new ResultView("Updates", Cols.Make("Hostname", "DNS_Durumu", "Online_mi", "IP", "CcmExec_Durumu", "Guncelleme_Ozeti", "Bekleyen_Update", "Hatali_Update",
                "Tamamlanan_Update", "Toplam_Update", "Yeniden_Baslatma", "Calisan_Servisler", "Calismayan_Servisler", "OS_Build_Anlik", "Son_Acilis", "Son_Kapanma",
                "Calisma_Suresi", "Oturum_Acan", "Son_Kontrol", "Son_Islem", "Islem_Sonucu", "Hata_Not")) { StateFunc = RowState });
            Results.SelectionChanged += (s, e) =>
            {
                var h = Results.SelectedHosts;
                if (h.Count == 1) ShowDetail(h[0]);
                else if (Results.TotalCount == 0) ResetDetail();   // tablo temizlendi: alt panel eski cihazı göstermesin
            };
            // seçim yokken de tablo temizlenebilir: boş tabloda alt panel eski cihazı göstermesin (sorgu sürerken dokunulmaz)
            Results.Changed += (s, e) => { if (Results.TotalCount == 0 && !IsBusy && (_detailHost.Length > 0 || DetailItems.Count > 0)) ResetDetail(); };
            Results.AutoRefreshAction = () =>
            {
                var hosts = Results.Hosts().ToList();
                if (hosts.Count == 0) return;
                H.Log(Module, "-", "Otomatik yenileme", OpState.Ok, hosts.Count + " cihaz");
                Run(hosts);
            };
            Results.ContextMenuBuilder = () => new List<MenuEntry>
            {
                new MenuEntry { Header = "Güncelleme durumunu yeniden sorgula (seçili)", Execute = Recheck },
                new MenuEntry { Header = "Güncelleme listesini göster", Execute = () => { var h = Results.SelectedHosts; if (h.Count > 0) ShowDetail(h[0]); } },
                new MenuEntry { Header = "Servisleri başlat (seçili)", Execute = Fix },
                new MenuEntry { Header = "Uzak Yazılım Merkezi'nde aç (seçili cihazlar)", Execute = () => { var h = Results.SelectedHosts; if (h.Count > 0) H.Main.OpenSoftwareCenter(h, false); } }
            };
            CheckCommand = new RelayCommand(() => { var t = GetTargets(); if (t != null && EnsureIdle()) Run(t.Hosts); }, () => !IsBusy);
            RecheckCommand = new RelayCommand(Recheck, () => !IsBusy);
            SingleCommand = new RelayCommand(CheckSingle, () => !IsBusy);
            ScanCommand = new RelayCommand(() => RunAction("Software Updates Scan (Update Scan)"));
            EvalCommand = new RelayCommand(() => RunAction("Software Updates Deployment Evaluation"));
            ScanEvalCommand = new RelayCommand(() => RunAction("Update Scan + Update Deployment Evaluation"));
            FixCommand = new RelayCommand(Fix, () => !IsBusy);
            ExportDetailCommand = new RelayCommand(ExportDetail, () => DetailItems.Count > 0);
            OpenSoftwareCenterCommand = new RelayCommand(() => H.Main.OpenSoftwareCenter(new[] { _detailHost }, true), () => _detailHost.Length > 0);
            CopyDetailCommand = new RelayCommand(() => { UpdateStatus s; if (_details.TryGetValue(_detailHost, out s)) Ui.CopyText(_detailHost + "\r\n" + s.DetailText()); }, () => DetailItems.Count > 0);
        }

        private void ResetDetail()
        {
            _detailHost = "";
            _pendingSelect = null;
            DetailItems.Clear();
            DetailTitle = "Alt panel: tabloda bir satır seçin ya da 'Tek cihaz' ile sorgulayın.";
            CommandManager.InvalidateRequerySuggested();
        }

        public string SingleHost { get { return _single; } set { SetProperty(ref _single, (value ?? "").Trim()); } }
        public string DetailTitle { get { return _detailTitle; } private set { SetProperty(ref _detailTitle, value); } }

        /// <summary>Genel kural + hatalı güncelleme = Hata, bekleyen güncelleme / yeniden başlatma = Uyarı.</summary>
        private static OpState RowState(ResultRow r)
        {
            var s = RowStates.General(r);
            if (s == OpState.Pending || s == OpState.Fail) return s;
            int n;
            if (int.TryParse(r["Hatali_Update"], NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) return OpState.Fail;
            if ((int.TryParse(r["Bekleyen_Update"], NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) ||
                r["Yeniden_Baslatma"].StartsWith("Bekliyor", StringComparison.Ordinal) || r["Guncelleme_Ozeti"] == "Sorgulanamadi") return OpState.Warn;
            return s;
        }

        // ---------- sorgu ----------

        private void Recheck()
        {
            if (!EnsureIdle()) return;
            var sel = Results.SelectedHosts;
            if (sel.Count == 0) { Ui.Info("Tabloda satır seçin (ya da 'Güncelleme durumunu sorgula' ile Hedefleri sorgulayın)."); return; }
            Run(sel);
        }

        /// <summary>Tek cihaz: kutudaki ad sorgulanır, tabloya eklenir ve listesi alt panelde gösterilir.</summary>
        private void CheckSingle()
        {
            if (!EnsureIdle()) return;
            string h = _single;
            if (h.Length == 0) { var sel = Results.SelectedHosts; if (sel.Count > 0) h = sel[0]; }
            if (!HostName.IsValid(h)) { Ui.Warn("Geçerli bir bilgisayar adı girin."); return; }
            _pendingSelect = h;
            DetailTitle = h + " — sorgulanıyor...";
            DetailItems.Clear();
            Run(new List<string> { h });
        }

        public void RunFor(IList<string> hosts)
        {
            if (!EnsureIdle()) return;
            if (hosts.Count == 1) _pendingSelect = hosts[0];
            Run(hosts.ToList());
        }

        private void Run(IList<string> hosts)
        {
            var list = hosts.ToList();
            Results.SetPending(list, new[] { "DNS_Durumu", "Online_mi", "IP", "CcmExec_Durumu", "Guncelleme_Ozeti", "Bekleyen_Update", "Hatali_Update", "Tamamlanan_Update",
                "Toplam_Update", "Yeniden_Baslatma", "Calisan_Servisler", "Calismayan_Servisler", "OS_Build_Anlik", "Son_Acilis", "Son_Kapanma", "Calisma_Suresi", "Oturum_Acan" }, true);
            bool power = !H.S.SkipPowerInfo;
            Track(H.Jobs.Start("Güncelleme durumu", Module, list, (h, ct) =>
            {
                var r = new UpdateCheckResult { Reach = H.Reach.Check(h) };
                if (!r.Reach.Online || r.Reach.Identity != IdentityState.Verified) return r;
                r.Svc = ServiceStatusReader.Check(h, UpdateStatusReader.PatchServices, false);
                ct.ThrowIfCancellationRequested();
                r.Status = UpdateStatusReader.Read(h);
                ct.ThrowIfCancellationRequested();
                r.Os = OsBuildReader.Read(h);
                if (power) r.Power = PowerStateReader.Read(h);
                return r;
            }, Apply));
            RememberOp("Güncelleme durumu", list, hs => Run(hs), false);
        }

        private void Apply(JobOutcome<UpdateCheckResult> o)
        {
            string h = o.Host;
            if (!o.Ok || o.Result == null)
            {
                Results.ResolvePending(h, o.PendingFill);
                Results.Set(h, new Dictionary<string, string> { { "Hata_Not", ShortText.Reason(o.ErrorText) } });
                Results.AddDetail(h, "Guncelleme durumu: " + o.ErrorText);
                if (string.Equals(_pendingSelect, h, StringComparison.OrdinalIgnoreCase)) DetailTitle = h + " — " + o.ErrorText;
                return;
            }
            var r = o.Result;
            var v = new Dictionary<string, string>
            {
                { "DNS_Durumu", ShortText.Dns(r.Reach.DnsText) }, { "Online_mi", ShortText.Online(r.Reach.OnlineText) }, { "IP", r.Reach.PingIp },
                { "Son_Kontrol", DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) }
            };
            var notes = new List<string>();
            if (r.Reach.Note.Length > 0) notes.Add(r.Reach.Note);
            if (r.Status == null)
            {
                string nc = !r.Reach.DnsOk ? "Kontrol edilemedi (DNS)" : !r.Reach.Online ? "Kontrol edilemedi (cevrimdisi)" : "Kontrol edilmedi (sadece ping)";
                foreach (var k in new[] { "CcmExec_Durumu", "Guncelleme_Ozeti", "Yeniden_Baslatma", "Calisan_Servisler", "Calismayan_Servisler", "OS_Build_Anlik", "Son_Acilis", "Son_Kapanma", "Oturum_Acan" }) v[k] = nc;
                foreach (var k in new[] { "Bekleyen_Update", "Hatali_Update", "Tamamlanan_Update", "Toplam_Update", "Calisma_Suresi" }) v[k] = "";
            }
            else
            {
                var s = r.Status;
                v["CcmExec_Durumu"] = r.Svc.CcmExec;
                v["Calisan_Servisler"] = r.Svc.Running;
                v["Calismayan_Servisler"] = r.Svc.NotRunning;
                _svc[h] = new ServiceMemo { Online = true, Detail = r.Svc.Detail };
                if (r.Svc.Note.Length > 0) notes.Add(r.Svc.Note);
                v["Guncelleme_Ozeti"] = s.Summary;
                bool ok = s.Ok;
                v["Bekleyen_Update"] = ok ? s.Pending.ToString(CultureInfo.InvariantCulture) : "";
                v["Hatali_Update"] = ok ? s.Errors.ToString(CultureInfo.InvariantCulture) : "";
                v["Tamamlanan_Update"] = ok ? s.Complete.ToString(CultureInfo.InvariantCulture) : "";
                v["Toplam_Update"] = ok ? s.Total.ToString(CultureInfo.InvariantCulture) : "";
                v["Yeniden_Baslatma"] = s.RebootPending;
                v["Oturum_Acan"] = s.LoggedOnUser;
                if (s.Error.Length > 0) notes.Add(s.Error);
                v["OS_Build_Anlik"] = r.Os != null ? r.Os.Build : "";
                if (r.Power != null) { v["Son_Acilis"] = r.Power.LastBoot; v["Son_Kapanma"] = r.Power.LastShutdown; v["Calisma_Suresi"] = r.Power.Uptime; }
                else { v["Son_Acilis"] = ""; v["Son_Kapanma"] = ""; v["Calisma_Suresi"] = ""; }
                _details[h] = s;
                H.Store.SetRaw(h, "Güncelleme listesi", s.DetailText());
            }
            v["Hata_Not"] = ShortText.Reason(string.Join(" | ", notes), r.Reach.DnsText, r.Reach.OnlineText);
            Results.Set(h, v);
            string d = "Guncelleme durumu: DNS=" + r.Reach.DnsText + "; Online=" + r.Reach.OnlineText + "; " + (r.Status != null ? r.Status.Summary + "; Yeniden baslatma=" + r.Status.RebootPending : v["Guncelleme_Ozeti"]);
            if (r.Svc != null) d += "\r\nServisler: " + string.Join(", ", r.Svc.Detail.Select(x => x.Name + "=" + x.Status));
            if (r.Os != null) d += "\r\n" + r.Os.Detail;
            if (r.Power != null) d += "\r\n" + r.Power.Detail;
            if (notes.Count > 0) d += "\r\nNot: " + string.Join(" | ", notes);
            Results.AddDetail(h, d);

            bool show = string.Equals(_pendingSelect, h, StringComparison.OrdinalIgnoreCase) || string.Equals(_detailHost, h, StringComparison.OrdinalIgnoreCase);
            if (show)
            {
                ShowDetail(h);
                if (string.Equals(_pendingSelect, h, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingSelect = null;
                    if (r.Status == null) DetailTitle = h + " — " + v["Guncelleme_Ozeti"] + (r.Reach.Note.Length > 0 ? " (" + r.Reach.Note + ")" : "");
                }
            }
        }

        /// <summary>Seçili cihazın güncelleme listesini alt panele yükler.</summary>
        public void ShowDetail(string host)
        {
            UpdateStatus s;
            _detailHost = host ?? "";
            DetailItems.Clear();
            if (!_details.TryGetValue(_detailHost, out s))
            {
                DetailTitle = _detailHost + " — henüz güncelleme sorgusu yok (sağ tık > 'yeniden sorgula' ya da 'Tek cihaz').";
                return;
            }
            foreach (var i in s.Items)
                DetailItems.Add(new UpdateItemRow
                {
                    Name = i.Name, Kb = i.ArticleId.Length > 0 ? "KB" + i.ArticleId : "", State = i.State + " (" + i.StateCode + ")", Percent = i.Percent,
                    ErrorCode = i.ErrorCode, Deadline = i.Deadline,
                    Kind = i.IsError ? "fail" : (i.IsPending || i.IsRebootWaiting) ? "warn" : i.IsComplete ? "ok" : ""
                });
            DetailTitle = _detailHost + " — " + s.Summary + " · Yeniden başlatma: " + s.RebootPending + " · Oturum: " + s.LoggedOnUser +
                          " · sorgu " + s.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + (s.Error.Length > 0 ? " · " + s.Error : "") +
                          (s.Ok && s.Items.Count == 0 ? " · (update kaydı yok)" : "");
        }

        private void ExportDetail()
        {
            UpdateStatus s;
            if (!_details.TryGetValue(_detailHost, out s) || s.Items.Count == 0) { Ui.Info("Aktarılacak güncelleme listesi yok."); return; }
            string p = Ui.SaveFile("CSV Dosyası (*.csv)|*.csv", "Guncellemeler_" + _detailHost + "_" + Ui.ExportStamp() + ".csv");
            if (p == null) return;
            try
            {
                CsvWriter.Write(p, new[] { "Hostname", "Guncelleme", "KB", "Durum", "Yuzde", "HataKodu", "SonTarih" },
                    s.Items.Select(i => new[] { _detailHost, i.Name, i.ArticleId, i.State, i.Percent, i.ErrorCode, i.Deadline }.Select(CellSanitizer.Protect).ToArray()));
                Ui.Info("Dışa aktarıldı: " + p);
            }
            catch (Exception ex) { Ui.Error("CSV yazılamadı: " + ex.Message); }
        }

        // ---------- istemci eylemleri / servis baslatma ----------

        private void RunAction(string name)
        {
            var a = CcmActionCatalog.Find(name);
            var t = GetTargets();
            if (a == null || t == null) return;
            var j = HostOps.RunClientAction(a, t.Hosts, t.Source, Results, Module);
            if (j != null && !IsBusy) Track(j);
        }

        private void Fix()
        {
            if (!EnsureIdle()) return;
            var sel = NameMap.Set();
            foreach (var h in Results.SelectedHosts) sel.Add(h);
            var targets = _svc.Where(kv => kv.Value.Online && (sel.Count == 0 || sel.Contains(kv.Key)) && ServiceStarter.NeedsFix(kv.Value.Detail)).ToList();
            if (targets.Count == 0) { Ui.Info("Başlatılacak bir servis bulunamadı (CcmExec / wuauserv / BITS / CryptSvc çalışıyor ya da bulunamadı)."); return; }
            var hosts = targets.Select(t => t.Key).ToList();
            var c = ConfirmDialog.Show("Servisleri Başlat (güncelleme servisleri)", string.Join(", ", UpdateStatusReader.PatchServices), hosts,
                sel.Count > 0 ? "seçili satırlar" : "tablodaki tüm cihazlar", "Yalnız son sorguda durmuş görünen servisler başlatılır (20 sn beklenir).");
            if (c == null) return;
            var memo = targets.ToDictionary(t => t.Key, t => t.Value.Detail, StringComparer.OrdinalIgnoreCase);
            if (c.DryRun)
            {
                foreach (var t in targets)
                {
                    var stopped = t.Value.Detail.Where(x => x.Status != "Running" && x.Status != "NotFound" && x.Status != "Erisilemedi").Select(x => x.Name);
                    Results.Set(t.Key, new Dictionary<string, string> { { "Son_Islem", "Servis baslat" }, { "Islem_Sonucu", "DRY-RUN: baslatilacak " + string.Join(",", stopped) } }, OpState.Warn);
                }
                H.Log(Module, "-", "Servis baslat [DRY-RUN]", OpState.Warn, hosts.Count + " cihaz");
                return;
            }
            H.Log(Module, "-", "Servis baslat BASLADI", OpState.Ok, hosts.Count + " cihaz");
            foreach (var h in hosts) Results.Set(h, new Dictionary<string, string> { { "Son_Islem", Texts.Pending }, { "Islem_Sonucu", Texts.Pending } }, OpState.None);
            Track(H.Jobs.Start("Servis başlatma (güncelleme)", Module, hosts, (h, ct) => ServiceStarter.Fix(h, memo[h]), o =>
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
                if (_svc.TryGetValue(o.Host, out m)) m.Detail = f.ServiceDetail;
                Results.Set(o.Host, new Dictionary<string, string>
                {
                    { "Calisan_Servisler", f.Running }, { "Calismayan_Servisler", f.NotRunning }, { "Son_Islem", "Servis baslat" }, { "Islem_Sonucu", f.ShortResult }
                }, f.State);
                Results.AddDetail(o.Host, f.Detail + "\r\nOzet: " + f.Summary);
                H.Log(Module, o.Host, "Servis baslat", f.State, f.Summary);
            }));
            RememberOp("Servis başlatma (güncelleme)", hosts, hs => Fix(), true);
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Güncelleme durumunu sorgula (Hedefler)", Screen = Title, Execute = () => CheckCommand.Execute(null) };
            yield return new PaletteCommand { Text = "Güncelleme: tek cihazı sorgula", Screen = Title, Execute = CheckSingle };
            yield return new PaletteCommand { Text = "Güncelleme: Update Scan + Deployment Evaluation", Screen = Title, Execute = () => ScanEvalCommand.Execute(null) };
        }
    }
}
