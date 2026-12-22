using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>
    /// Update Parser: yapıştır / dosyadan aç / Script ekranından gelen çıktılar. Satırlar güncelleme kaydı başınadır
    /// (bir cihazın N satırı); kontrol kolonları hostname ile doldurulur. Ayrıştırma kuralları birebir.
    /// </summary>
    public sealed class ParserViewModel : HostScreenViewModel, IScriptTarget
    {
        private string _paste = "";
        private int _pasteSeq;
        private string _info = "";
        private readonly HashSet<string> _noOutput = NameMap.Set();
        private readonly Dictionary<string, ServiceMemo> _svc = NameMap.Create<ServiceMemo>();
        private readonly Dictionary<string, string[]> _sccmExtra = NameMap.Create<string[]>();
        private UpdateOutputParser _parser;

        public override string Title { get { return "Update Parser"; } }
        public override string Glyph { get { return ""; } }

        public ICommand ParseCommand { get; private set; }
        public ICommand OpenFileCommand { get; private set; }
        public ICommand ChecksCommand { get; private set; }
        public ICommand RunScriptCommand { get; private set; }
        public ICommand FixCommand { get; private set; }
        public ICommand ClearPasteCommand { get; private set; }

        public ParserViewModel()
        {
            _parser = new UpdateOutputParser(H.S.ParserColumns);
            var cols = _parser.Columns.Select(c => new ColumnDef(c, c, c == "UpdateName" ? 300 : 130)).ToList();
            cols.AddRange(ParserSchema.CheckColumns.Select(c => new ColumnDef(c, c == "IP" ? "IP Adresi" : c, c.Contains("Servis") ? 170 : 120)));
            cols.Add(new ColumnDef("Boundary_Groups", "Boundary Group(s)", 200));
            cols.Add(new ColumnDef("OS_Build", "Operating System Build", 150));
            cols.Add(new ColumnDef(ParserSchema.KolonUyumu, ParserSchema.KolonUyumu, 170));
            cols.Add(new ColumnDef(ParserSchema.SourceHost, ParserSchema.SourceHost, 120) { Hidden = true });
            InitResults(new ResultView("Parser", cols, false) { StateFunc = RowStates.Parser });
            Results.CsvFolder = DataDir.ExpandVars(H.S.ParserFolder);
            Results.Changed += (s, e) => UpdateInfo();
            Results.AutoRefreshAction = () =>
            {
                var hosts = TableHosts();
                if (hosts.Count == 0) return;
                H.Log(Module, "-", "Otomatik yenileme", OpState.Ok, hosts.Count + " cihaz");
                RunChecks(hosts);
            };
            Results.ContextMenuBuilder = () => new List<MenuEntry>
            {
                new MenuEntry { Header = "Durumu kontrol et (seçili)", Execute = () => { var h = Results.SelectedHosts; if (h.Count > 0 && EnsureIdle()) RunChecks(h); } },
                new MenuEntry { Header = "Servisleri başlat (seçili)", Execute = Fix }
            };
            ParseCommand = new RelayCommand(ParsePaste, () => !string.IsNullOrWhiteSpace(_paste));
            OpenFileCommand = new RelayCommand(OpenFile);
            ChecksCommand = new RelayCommand(() =>
            {
                if (!EnsureIdle()) return;
                var sel = Results.SelectedHosts;
                var hosts = sel.Count > 0 ? sel : TableHosts();
                if (hosts.Count == 0) { Ui.Info("Tabloda geçerli Hostname yok."); return; }
                RunChecks(hosts);
            }, () => !IsBusy);
            RunScriptCommand = new RelayCommand(RunScript, () => !IsBusy && H.Connected);
            ChangeScriptCommand = new RelayCommand(() => H.Main.Navigate(H.Main.Settings));
            FixCommand = new RelayCommand(Fix, () => !IsBusy);
            ClearPasteCommand = new RelayCommand(() => PasteText = "");
        }

        public string PasteText { get { return _paste; } set { SetProperty(ref _paste, value ?? ""); } }
        public string InfoText { get { return _info; } private set { SetProperty(ref _info, value); } }

        public bool AutoCheck
        {
            get { return H.S.ParserCheck; }
            set { H.S.ParserCheck = value; H.SaveSettings(); OnPropertyChanged(); }
        }

        public ICommand ChangeScriptCommand { get; private set; }

        public string ScriptText
        {
            get
            {
                if (!string.IsNullOrEmpty(H.S.ParserScriptGuid))
                    return "Parser script'i (Ayarlar): " + (string.IsNullOrEmpty(H.S.ParserScriptName) ? H.S.ParserScriptGuid : H.S.ParserScriptName);
                var s = H.Main != null && H.Main.Scripts != null ? H.Main.Scripts.SelectedScript : null;
                return s == null ? "Parser script'i: seçili değil (Ayarlar > Update Parser)" : "Parser script'i (SCCM Script ekranındaki seçim): " + s.Name + (s.IsApproved ? "" : " (ONAYSIZ)");
            }
        }

        /// <summary>
        /// Parser'ın çalıştıracağı script: Ayarlar'da seçilen (SCCM'den GÜNCEL hali okunur — onay durumu / ad / yol),
        /// seçilmemişse SCCM Script ekranındaki seçim. Bulunamazsa null (kullanıcı uyarılır).
        /// </summary>
        private CmScript ResolveScript()
        {
            var scripts = H.Main.Scripts;
            string guid = H.S.ParserScriptGuid ?? "";
            if (guid.Length == 0)
            {
                if (scripts.SelectedScript == null)
                {
                    Ui.Warn("Update Parser için script seçilmemiş.\nAyarlar > 'Görünüm ve Update Parser' bölümünden SCCM'deki script listesinden seçin.");
                    H.Main.Navigate(H.Main.Settings);
                }
                return scripts.SelectedScript;
            }
            if (!H.RequireConnection()) return null;
            var site = H.Site;
            string err = "zaman aşımı (30 sn)";
            var found = QuickQuery(() =>
            {
                try { var r = ScriptCatalog.List(site).FirstOrDefault(x => string.Equals(x.Guid, guid, StringComparison.OrdinalIgnoreCase)); err = null; return r; }
                catch (Exception ex) { err = ex.Message; return null; }
            }, 30000, null);
            if (found == null)
            {
                if (err != null) Ui.Error("SCCM script kataloğu okunamadı: " + err);
                else
                {
                    Ui.Warn("Ayarlar'da seçili Parser script'i ('" + H.S.ParserScriptName + "') SCCM'de bulunamadı (silinmiş olabilir).\nAyarlar > 'Görünüm ve Update Parser' bölümünden yeniden seçin.");
                    H.Main.Navigate(H.Main.Settings);
                }
                return null;
            }
            if (found.Name != H.S.ParserScriptName) { H.S.ParserScriptName = found.Name; H.SaveSettings(); OnPropertyChanged("ScriptText"); }
            return found;
        }

        public override void OnActivated()
        {
            OnPropertyChanged("ScriptText");
            Results.CsvFolder = DataDir.ExpandVars(H.S.ParserFolder);
        }

        private List<string> TableHosts()
        {
            return HostName.Distinct(Results.Rows.Select(r => r.Hostname).Where(HostName.IsValid));
        }

        private void UpdateInfo()
        {
            int rows = Results.Rows.Count;
            var hs = NameMap.Set();
            int bad = 0;
            foreach (var r in Results.Rows)
            {
                hs.Add(r.Hostname);
                if (!r[ParserSchema.KolonUyumu].StartsWith("OK", StringComparison.Ordinal)) bad++;
            }
            string t = rows + " satır, " + hs.Count + " cihaz, " + bad + " kolon uyumsuz / bilgi satırı";
            if (_noOutput.Count > 0) t += "  |  " + _noOutput.Count + " cihazdan çıktı gelmedi (sebep satırda yazılı)";
            InfoText = t;
        }

        // ---------- ayristirma ----------

        /// <summary>Add-ParserLines: aynı SourceHost yeniden gelirse AYNI KONUMDA değiştirilir.</summary>
        public Tuple<int, List<string>, int> AddLines(string sourceHost, string text)
        {
            int pos = -1;
            var olds = Results.Rows.Where(r => string.Equals(r[ParserSchema.SourceHost], sourceHost, StringComparison.OrdinalIgnoreCase)).ToList();
            if (olds.Count > 0) pos = Results.Rows.IndexOf(olds[0]);
            foreach (var o in olds) Results.RemoveRow(o);
            if (pos > Results.Rows.Count) pos = Results.Rows.Count;
            var hosts = new List<string>();
            var seen = NameMap.Set();
            int added = 0;
            foreach (var pl in _parser.Parse(sourceHost, text))
            {
                var row = new ResultRow { Key = Guid.NewGuid().ToString("N") };
                foreach (var c in Results.Columns) row.SetSilent(c.Key, "");
                for (int i = 0; i < _parser.Columns.Length; i++) row.SetSilent(_parser.Columns[i], pl.Values[i]);
                row.SetSilent(ParserSchema.KolonUyumu, pl.KolonUyumu);
                row.SetSilent(ParserSchema.SourceHost, sourceHost);
                ApplySccmExtra(row);
                Results.AddRow(row, pos >= 0 ? pos++ : -1);
                added++;
                if (HostName.IsValid(pl.Hostname) && seen.Add(pl.Hostname)) hosts.Add(pl.Hostname);
            }
            return Tuple.Create(added, hosts, pos);
        }

        private void ApplySccmExtra(ResultRow row)
        {
            string[] v;
            if (_sccmExtra.TryGetValue(HostName.Short(row.Hostname), out v)) { row.SetSilent("Boundary_Groups", v[0]); row.SetSilent("OS_Build", v[1]); }
        }

        /// <summary>Add-ParserInfoRow: çıktı gelmeyen / işlem hatası olan cihaz için bilgi satırı (sebep UpdateName'de).</summary>
        public void AddInfoRow(string sourceHost, string host, string message, string tag, int at)
        {
            var row = new ResultRow { Key = Guid.NewGuid().ToString("N") };
            foreach (var c in Results.Columns) row.SetSilent(c.Key, "");
            row.SetSilent("Hostname", host);
            row.SetSilent("UpdateName", message);
            row.SetSilent(ParserSchema.KolonUyumu, tag);
            row.SetSilent(ParserSchema.SourceHost, sourceHost);
            Results.AddRow(row, at);
        }

        /// <summary>Add-ParserPendingRow: script gönderilen cihaz hemen eklenir; sonuç gelince aynı konumda değiştirilir.</summary>
        public void AddPendingRow(string host)
        {
            int pos = -1;
            var olds = Results.Rows.Where(r => string.Equals(r[ParserSchema.SourceHost], host, StringComparison.OrdinalIgnoreCase)).ToList();
            if (olds.Count > 0) pos = Results.Rows.IndexOf(olds[0]);
            foreach (var o in olds) Results.RemoveRow(o);
            if (pos > Results.Rows.Count) pos = Results.Rows.Count;
            _noOutput.Remove(host);
            var row = new ResultRow { Key = Guid.NewGuid().ToString("N") };
            foreach (var c in Results.Columns) row.SetSilent(c.Key, "");
            row.SetSilent("Hostname", host);
            row.SetSilent("UpdateName", Texts.Pending);
            foreach (var c in ParserSchema.CheckColumns) row.SetSilent(c, Texts.Pending);
            row.SetSilent(ParserSchema.KolonUyumu, Texts.Pending);
            row.SetSilent(ParserSchema.SourceHost, host);
            Results.AddRow(row, pos);
        }

        private void ParsePaste()
        {
            _pasteSeq++;
            var res = AddLines("Yapistirma-" + _pasteSeq, _paste);
            H.Status("Ayrıştırıldı: " + res.Item1 + " satır, " + res.Item2.Count + " cihaz.");
            if (res.Item1 == 0) { Ui.Info("Ayrıştırılacak satır bulunamadı."); return; }
            if (AutoCheck && res.Item2.Count > 0 && !IsBusy) RunChecks(res.Item2);
        }

        private void OpenFile()
        {
            string p = Ui.OpenFile("Metin / CSV / Log (*.txt;*.csv;*.log)|*.txt;*.csv;*.log|Tüm dosyalar (*.*)|*.*", DataDir.ExpandVars(H.S.ParserFolder));
            if (p == null) return;
            try
            {
                string text = File.ReadAllText(p, Encoding.UTF8);
                var res = AddLines("Dosya-" + Path.GetFileName(p), text);
                H.Status("Dosyadan ayrıştırıldı: " + res.Item1 + " satır, " + res.Item2.Count + " cihaz.");
                if (AutoCheck && res.Item2.Count > 0 && !IsBusy) RunChecks(res.Item2);
            }
            catch (Exception ex) { Ui.Error("Dosya okunamadı: " + ex.Message); }
        }

        /// <summary>Script ekranından gelen çıktılar (SourceHost = cihaz).</summary>
        public void ReceiveOutputs(IList<KeyValuePair<string, string>> items)
        {
            var hosts = new List<string>();
            foreach (var kv in items)
            {
                var res = AddLines(kv.Key, kv.Value);
                if (res.Item1 == 0) { AddInfoRow(kv.Key, kv.Key, "Cikti bos", "Cikti yok", res.Item3); _noOutput.Add(kv.Key); }
                else _noOutput.Remove(kv.Key);
                hosts.AddRange(res.Item2);
            }
            UpdateInfo();
            H.Status(items.Count + " cihazın script çıktısı Update Parser'a aktarıldı.");
            if (AutoCheck && hosts.Count > 0 && !IsBusy) RunChecks(HostName.Distinct(hosts));
        }

        // ---------- kontroller (yalniz OKUR) ----------

        public static Dictionary<string, string> CheckValues(ReachResult reach, ServiceCheck svc, AdLookup ad, string sccmKayit)
        {
            return new Dictionary<string, string>
            {
                { "DNS_Durumu", ShortText.Dns(reach.DnsText) }, { "Online_mi", ShortText.Online(reach.OnlineText) }, { "IP", reach.PingIp },
                { "AD_Durumu", ad.Status }, { "AD_LastLogon", ad.LastLogon },
                { "Calisan_Servisler", svc.Running }, { "Calismayan_Servisler", svc.NotRunning }, { "CcmExec_Durumu", svc.CcmExec },
                { "SCCM_Kayit", sccmKayit.StartsWith("Sorgulanamadi:", StringComparison.Ordinal) ? "Sorgulanamadi" : sccmKayit }
            };
        }

        public void RunChecks(IList<string> hosts)
        {
            var list = hosts.ToList();
            foreach (var h in list) Results.SetForHost(h, ParserSchema.CheckColumns.ToDictionary(c => c, c => Texts.Pending));
            var ctx = new CheckContext { Reach = H.Reach, Services = H.S.Services.ToList(), Profile = CheckProfile.Standard, Site = H.Site, ReadPower = false, ReadHostInfo = false };
            string title = "Parser kontrolü (DNS / AD / servis / SCCM ajan)";
            var job = H.Jobs.CreateJob(title, Module, list.Count);
            Track(job);
            RememberOp(title, list, hs => RunChecks(hs), false);
            var site = H.Site;
            Action<Dictionary<string, SccmDeviceInfo>> start = map =>
            {
                if (!job.IsRunning) { foreach (var h in list) Results.SetForHost(h, ParserSchema.CheckColumns.ToDictionary(c => c, c => Texts.Cancelled)); return; }
                job.Phase = "";
                H.Jobs.Start(title, Module, list, (h, ct) => DeviceCheckService.Run(h, ctx, ct), o =>
                {
                    if (!o.Ok || o.Result == null)
                    {
                        var v = ParserSchema.CheckColumns.ToDictionary(c => c, c => "");
                        v["DNS_Durumu"] = ShortText.Reason(o.ErrorText);
                        Results.SetForHost(o.Host, v);
                        Results.AddDetail(o.Host, "Kontrol: " + o.ErrorText);
                        return;
                    }
                    var r = o.Result;
                    var ad = H.Ad.Lookup(o.Host);
                    var info = map != null ? DeviceRepository.Find(map, o.Host) : null;
                    string kayit = site == null ? "Sorgulanmadi (SCCM baglantisi yok)" : DeviceRepository.RegistrationText(info);
                    Results.SetForHost(o.Host, CheckValues(r.Reach, r.Services, ad, kayit));
                    _svc[o.Host] = new ServiceMemo { Online = r.Reach.Online, Detail = r.Services.Detail };
                    string note = string.Join(" | ", new[] { ad.Detail, r.ErrorMessage }.Where(x => !string.IsNullOrEmpty(x)));
                    Results.AddDetail(o.Host, "Kontrol: DNS=" + r.Reach.DnsText + "; Online=" + r.Reach.OnlineText + "; AD=" + ad.Status + "; LastLogon=" + ad.LastLogon +
                        "; Calisan=" + r.Services.Running + "; Calismayan=" + r.Services.NotRunning + "; CcmExec=" + r.Services.CcmExec + "; SCCM kaydi=" + kayit + (note.Length > 0 ? "\r\nNot: " + note : ""));
                }, null, job);
            };
            if (site == null) { start(null); return; }
            job.Phase = "SCCM kayıtları alınıyor (toplu sorgu)";
            H.Jobs.StartSingle(title, Module, ct => DeviceRepository.GetDeviceMap(site, list), (map, err, c) =>
            {
                if (map != null) foreach (var h in list) { var i = DeviceRepository.Find(map, h); if (i != null) OnSccmInfoImpl(h, i); }
                start(map);
            }, job);
        }

        private void OnSccmInfoImpl(string host, SccmDeviceInfo info)
        {
            _sccmExtra[HostName.Short(host)] = new[] { info.BoundaryGroups, info.OsBuild };
            Results.SetForHost(host, new Dictionary<string, string> { { "Boundary_Groups", info.BoundaryGroups }, { "OS_Build", info.OsBuild } });
        }

        // ---------- script (Parser hedefli) ----------

        private void RunScript()
        {
            if (!EnsureIdle()) return;
            var t = GetTargets();
            if (t == null) return;
            var scripts = H.Main.Scripts;
            var script = ResolveScript();
            if (script == null) return;
            var hosts = t.Hosts;
            // Onaydan sonra bekleyen satirlar eklenir (Send icinde onay penceresi var)
            var job = scripts.Send(hosts, t.Source, new PendingThenTarget(this, hosts), null, Module, script);
            if (job != null)
            {
                Track(job);
                RememberOp("Script (Parser)", hosts, hs => { var sc = ResolveScript(); if (sc != null) scripts.Send(hs, "tekrar", new PendingThenTarget(this, hs), null, Module, sc); }, true);
            }
        }

        /// <summary>Onaydan sonra ilk sonuç gelmeden yer tutucu satırları ekleyen hedef sarmalayıcı.</summary>
        private sealed class PendingThenTarget : IScriptTarget
        {
            private readonly ParserViewModel _p;
            private bool _added;
            private readonly IList<string> _hosts;
            public PendingThenTarget(ParserViewModel p, IList<string> hosts) { _p = p; _hosts = hosts; }
            private void Ensure()
            {
                if (_added) return;
                _added = true;
                foreach (var h in _hosts) _p.AddPendingRow(h);
            }
            public void OnSccmInfo(string host, SccmDeviceInfo info) { Ensure(); ((IScriptTarget)_p).OnSccmInfo(host, info); }
            public void OnChecked(ScriptHostResult r, AdLookup ad) { Ensure(); ((IScriptTarget)_p).OnChecked(r, ad); }
            public void OnFinal(ScriptHostResult r, AdLookup ad) { Ensure(); ((IScriptTarget)_p).OnFinal(r, ad); }
            public void OnFailed(string host, string message, bool cancelled) { Ensure(); ((IScriptTarget)_p).OnFailed(host, message, cancelled); }
        }

        void IScriptTarget.OnSccmInfo(string host, SccmDeviceInfo info) { OnSccmInfoImpl(host, info); }

        void IScriptTarget.OnChecked(ScriptHostResult r, AdLookup ad)
        {
            Results.SetForHost(r.Host, CheckValues(r.Reach, r.Svc, ad, DeviceRepository.RegistrationText(r.Info)));
        }

        /// <summary>Update-ParserFromScript: çıktı '@' / ';' ile ayrıştırılıp alt alta yazılır, sonra kontrol kolonları.</summary>
        void IScriptTarget.OnFinal(ScriptHostResult r, AdLookup ad)
        {
            var b = r.Send;
            var res = AddLines(r.Host, b.Output ?? "");
            if (res.Item1 == 0)
            {
                string one = ShortText.Reason(ErrorText.Clean(b.Result), r.Reach.DnsText, r.Reach.OnlineText);
                AddInfoRow(r.Host, r.Host, one.Length > 0 ? one : "Islem hatasi", "Cikti yok", res.Item3);
                _noOutput.Add(r.Host);
            }
            else _noOutput.Remove(r.Host);
            string kayit = DeviceRepository.RegistrationText(r.Info);
            Results.SetForHost(r.Host, CheckValues(r.Reach, r.Svc, ad, kayit));
            _svc[r.Host] = new ServiceMemo { Online = r.Reach.Online, Detail = r.Svc.Detail };
            string d = b.Action + ": " + b.Result + "\r\nDNS=" + r.Reach.DnsText + "; Online=" + r.Reach.OnlineText + "; AD=" + ad.Status + "; LastLogon=" + ad.LastLogon +
                       "; Calisan=" + r.Svc.Running + "; Calismayan=" + r.Svc.NotRunning + "; CcmExec=" + r.Svc.CcmExec + "; SCCM kaydi=" + kayit;
            if (b.Detail.Length > 0) d += "\r\n" + b.Detail;
            Results.AddDetail(r.Host, d);
            H.Log(Module, r.Host, b.Action + " (Parser)", b.State, b.Result);
            UpdateInfo();
        }

        void IScriptTarget.OnFailed(string host, string message, bool cancelled)
        {
            var res = AddLines(host, "");
            AddInfoRow(host, host, cancelled ? Texts.Cancelled : ShortText.Reason(message), "Cikti yok", res.Item3);
            _noOutput.Add(host);
            Results.AddDetail(host, "Script (Parser): " + message);
            H.Log(Module, host, "Script (Parser)", OpState.Fail, message);
            UpdateInfo();
        }

        // ---------- servis baslatma (Parser) ----------

        private void Fix()
        {
            if (!EnsureIdle()) return;
            var sel = NameMap.Set();
            foreach (var h in Results.SelectedHosts) sel.Add(h);
            var targets = _svc.Where(kv => kv.Value.Online && (sel.Count == 0 || sel.Contains(kv.Key)) && ServiceStarter.NeedsFix(kv.Value.Detail)).ToList();
            if (targets.Count == 0) { Ui.Info("Başlatılacak bir servis bulunamadı (hepsi çalışıyor / bulunamadı / erişilemedi ya da makine çevrimdışı)."); return; }
            var hosts = targets.Select(t => t.Key).ToList();
            var c = ConfirmDialog.Show("Servisleri Başlat (Parser)", "Durdurulmuş servisler", hosts, sel.Count > 0 ? "seçili satırlar" : "tablodaki tüm cihazlar", "Yalnız önceki kontrolde durmuş görünen servisler başlatılır.", null, null, false);
            if (c == null) return;
            var memo = targets.ToDictionary(t => t.Key, t => t.Value.Detail, StringComparer.OrdinalIgnoreCase);
            foreach (var h in hosts) Results.SetForHost(h, new Dictionary<string, string> { { "Calismayan_Servisler", Texts.Pending } });
            H.Log(Module, "-", "Servis baslat (Parser) BASLADI", OpState.Ok, hosts.Count + " cihaz");
            Track(H.Jobs.Start("Servis başlatma (Parser)", Module, hosts, (h, ct) => ServiceStarter.Fix(h, memo[h]), o =>
            {
                if (!o.Ok || o.Result == null)
                {
                    Results.SetForHost(o.Host, new Dictionary<string, string> { { "Calismayan_Servisler", "Servis baslatma: " + ShortText.Reason(o.ErrorText) } });
                    Results.AddDetail(o.Host, "Servis baslatma: " + o.ErrorText);
                    H.Log(Module, o.Host, "Servis baslat (Parser)", OpState.Fail, o.ErrorText);
                    return;
                }
                var f = ServiceStarter.ToOutcome(o.Result);
                ServiceMemo m;
                if (_svc.TryGetValue(o.Host, out m)) m.Detail = f.ServiceDetail;
                Results.SetForHost(o.Host, new Dictionary<string, string> { { "Calisan_Servisler", f.Running }, { "Calismayan_Servisler", f.NotRunning } });
                Results.AddDetail(o.Host, f.Detail + "\r\nOzet: " + f.Summary);
                H.Log(Module, o.Host, "Servis baslat (Parser)", f.State, f.Summary);
            }));
        }

        protected override IEnumerable<string> FailedHosts()
        {
            return Results.Rows.Where(r => r.State == OpState.Fail).SelectMany(r => new[] { r.Hostname, r[ParserSchema.SourceHost] }).Where(HostName.IsValid);
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Parser: yapıştırılanı ayrıştır", Screen = Title, Execute = ParsePaste };
            yield return new PaletteCommand { Text = "Parser: kontrolleri çalıştır", Screen = Title, Execute = () => ChecksCommand.Execute(null) };
            yield return new PaletteCommand { Text = "Parser: script çalıştır ve buraya getir", Screen = Title, Execute = RunScript };
        }
    }
}
