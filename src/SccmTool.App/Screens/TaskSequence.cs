using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class TsDefRow : ObservableObject
    {
        private string _name = "", _pkg = "", _dep = "", _val = "";
        public string Name { get { return _name; } set { SetProperty(ref _name, value ?? ""); } }
        public string PackageId { get { return _pkg; } set { SetProperty(ref _pkg, value ?? ""); } }
        public string DeploymentId { get { return _dep; } set { SetProperty(ref _dep, value ?? ""); } }
        public string Validation { get { return _val; } set { SetProperty(ref _val, value ?? ""); } }
    }

    public sealed class DistItem
    {
        public string Name { get; set; }
        public int Count { get; set; }
        public ICommand Command { get; set; }
        public string Text { get { return Name + ": " + Count; } }
    }

    /// <summary>Task Sequence: tanımlar, durum (istemciden), tetikleme, adım geçmişi, istemci detayı.</summary>
    public sealed class TaskSequenceViewModel : HostScreenViewModel
    {
        private string _selectedTs;
        private string _tsInfo = "";
        private bool _validating;

        public override string Title { get { return "Task Sequence"; } }
        public override string Glyph { get { return ""; } }

        public ObservableCollection<TsDefRow> Defs { get; private set; }
        public ObservableCollection<string> TsNames { get; private set; }
        public ObservableCollection<DistItem> Distribution { get; private set; }
        public ICommand SaveDefsCommand { get; private set; }
        public ICommand CheckCommand { get; private set; }
        public ICommand StatusCommand { get; private set; }
        public ICommand TriggerCommand { get; private set; }
        public ICommand StepsCommand { get; private set; }
        public ICommand ClientDetailCommand { get; private set; }

        public TaskSequenceViewModel()
        {
            Defs = new ObservableCollection<TsDefRow>();
            TsNames = new ObservableCollection<string>();
            Distribution = new ObservableCollection<DistItem>();
            InitResults(new ResultView("TaskSequence", Cols.Make("Hostname", "DNS_Durumu", "Online_mi", "IP", "AD_Durumu", "AD_LastLogon", "SCCM_Kayit", "CcmExec_Durumu",
                "Boundary_Groups", "OS_Build", "OS_Build_Anlik", "Son_Acilis", "Son_Kapanma", "Calisma_Suresi", "Uye_Koleksiyonlar", "TS_Durum", "TS_Adim", "TS_HataKodu", "TS_SonGuncelleme", "Son_Islem", "Islem_Sonucu", "Hata_Not")));
            Results.Changed += (s, e) => UpdateDistribution();
            Results.AutoRefreshAction = () =>
            {
                var hosts = Results.Hosts().ToList();
                if (hosts.Count == 0 || ActiveTs == null) return;
                H.Log(Module, "-", "Otomatik yenileme", OpState.Ok, hosts.Count + " cihaz");
                RunStatus(hosts);
            };
            Results.ContextMenuBuilder = () => new List<MenuEntry>
            {
                new MenuEntry { Header = "TS durumu sorgula (seçili)", Execute = () => { var h = Results.SelectedHosts; if (h.Count > 0 && EnsureIdle()) RunStatus(h); } },
                new MenuEntry { Header = "TS tetikle (seçili)", Execute = () => { var h = Results.SelectedHosts; if (h.Count > 0) Trigger(h, "tabloda seçili satırlar"); } },
                new MenuEntry { Header = "TS adım geçmişi (SCCM)", Execute = Steps },
                new MenuEntry { Header = "TS istemci detayı", Execute = ClientDetail }
            };
            SaveDefsCommand = new RelayCommand(SaveDefs, () => !_validating);
            CheckCommand = new RelayCommand(() => { var t = GetTargets(); if (t != null && EnsureIdle()) RunCheck(t.Hosts); }, () => !IsBusy);
            StatusCommand = new RelayCommand(() => { var t = GetTargets(); if (t != null && EnsureIdle()) RunStatus(t.Hosts); }, () => !IsBusy && ActiveTs != null);
            TriggerCommand = new RelayCommand(() => { var t = GetTargets(); if (t != null) Trigger(t.Hosts, t.Source); }, () => !IsBusy && ActiveTs != null);
            StepsCommand = new RelayCommand(Steps, () => ActiveTs != null);
            ClientDetailCommand = new RelayCommand(ClientDetail, () => ActiveTs != null);
            LoadDefs();
        }

        private void LoadDefs()
        {
            Defs.Clear();
            foreach (var t in H.S.TsDefs) Defs.Add(new TsDefRow { Name = t.Name, PackageId = t.PackageId, DeploymentId = t.DeploymentId, Validation = t.PkgName + " [" + t.PackageId + "]" });
            string keep = _selectedTs ?? H.S.ActiveTs;
            TsNames.Clear();
            foreach (var t in H.S.TsDefs) TsNames.Add(t.Name);
            _selectedTs = TsNames.Contains(keep) ? keep : TsNames.FirstOrDefault();
            OnPropertyChanged("SelectedTs");
            UpdateTsInfo();
        }

        public string SelectedTs
        {
            get { return _selectedTs; }
            set
            {
                if (!SetProperty(ref _selectedTs, value)) return;
                H.S.ActiveTs = value ?? "";
                H.SaveSettings();
                UpdateTsInfo();
            }
        }

        public TsDefinition ActiveTs { get { return H.S.TsDefs.FirstOrDefault(t => t.Name == _selectedTs); } }

        public string TsInfo { get { return _tsInfo; } private set { SetProperty(ref _tsInfo, value); } }

        private void UpdateTsInfo()
        {
            var t = ActiveTs;
            TsInfo = t != null
                ? t.PkgName + "  |  Package: " + t.PackageId + "  |  Deployment: " + (string.IsNullOrEmpty(t.DeploymentId) ? "(paketin tüm deployment'ları)" : t.DeploymentId)
                : "TS tanımlı değil — aşağıdaki 'TS Tanımları' bölümünden ekleyin.";
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateDistribution()
        {
            var counts = TsStateMapper.States.Select(s => new { s, n = Results.Rows.Count(r => r["TS_Durum"] == s) }).ToList();
            Distribution.Clear();
            foreach (var c in counts)
            {
                string name = c.s;
                Distribution.Add(new DistItem
                {
                    Name = name, Count = c.n,
                    Command = new RelayCommand(() => Results.SetExtraFilter("TS_Durum = " + name, r => r["TS_Durum"] == name))
                });
            }
        }

        // ---------- TS tanimlari (SCCM'den dogrulanir) ----------

        private void SaveDefs()
        {
            if (!H.RequireConnection()) return;
            var rows = Defs.Where(r => (r.Name + r.PackageId + r.DeploymentId).Trim().Length > 0).ToList();
            var errs = new List<string>();
            var seen = NameMap.Set();
            int n = 0;
            foreach (var r in rows)
            {
                n++;
                if (r.Name.Trim().Length == 0) errs.Add("Satır " + n + ": Görünen Ad boş.");
                else if (r.PackageId.Trim().Length == 0 && r.DeploymentId.Trim().Length == 0) errs.Add("Satır " + n + ": Package ID veya Deployment ID girin.");
                else if (!seen.Add(r.Name.Trim())) errs.Add("Satır " + n + ": aynı ad iki kez.");
            }
            if (errs.Count > 0) { Ui.Warn(string.Join("\n", errs), "Doğrulama hatası - kaydedilmedi"); return; }
            var site = H.Site;
            var input = rows.Select(r => new[] { r.Name.Trim(), r.PackageId.Trim(), r.DeploymentId.Trim() }).ToList();
            _validating = true;
            foreach (var r in rows) r.Validation = "doğrulanıyor...";
            H.Jobs.StartSingle("TS tanımları doğrulama", Module, ct => input.Select(x => TsDefinitionService.Validate(site, x[1], x[2])).ToList(), (res, err, c) =>
            {
                _validating = false;
                if (res == null) { Ui.Error("Doğrulama yapılamadı: " + err); return; }
                var list = new List<TsDefinition>();
                var msgs = new List<string>();
                for (int i = 0; i < rows.Count; i++)
                {
                    var v = res[i];
                    if (!v.Ok) { errs.Add("Satır " + (i + 1) + " (" + input[i][0] + "): " + v.Error); rows[i].Validation = "HATA: " + v.Error; continue; }
                    rows[i].PackageId = v.PackageId;
                    rows[i].Validation = v.PkgName + " [" + v.PackageId + "]";
                    list.Add(new TsDefinition { Name = input[i][0], PackageId = v.PackageId, DeploymentId = input[i][2].ToUpperInvariant(), PkgName = v.PkgName });
                    msgs.Add(input[i][0] + ": " + v.Text.Replace("\r\n", " | "));
                }
                if (errs.Count > 0) { Ui.Warn(string.Join("\n", errs), "Doğrulama hatası - kaydedilmedi"); return; }
                H.S.TsDefs = list;
                H.SaveSettings();
                H.Log(Module, "-", "TS tanimlari kaydedildi", OpState.Ok, string.Join(" || ", msgs));
                LoadDefs();
                Ui.Info("Doğrulandı ve kaydedildi:\n\n" + (msgs.Count > 0 ? string.Join("\n", msgs) : "(liste boş)"));
            });
        }

        // ---------- islemler ----------

        private void RunCheck(IList<string> hosts)
        {
            var ts = ActiveTs;
            Track(CheckApply.RunCheck(Results, Module, "Kontrol" + (ts != null ? " (" + ts.Name + ")" : ""), hosts, CheckProfile.Full, ts, true, null));
            RememberOp("Kontrol", hosts, hs => RunCheck(hs), false);
        }

        /// <summary>TS durumu İSTEMCİDEN (SMS Provider'a sorulmaz): DNS / Online / CcmExec + kayıt defteri / politika / çalışan TS.</summary>
        private void RunStatus(IList<string> hosts)
        {
            var ts = ActiveTs;
            if (ts == null) { Ui.Warn("Önce aktif TS seçin (TS Tanımları)."); return; }
            Track(CheckApply.RunCheck(Results, Module, "TS durumu (" + ts.Name + ")", hosts, CheckProfile.Full, ts, false, null));
            RememberOp("TS durumu", hosts, hs => RunStatus(hs), false);
        }

        public void Trigger(IList<string> hosts, string source)
        {
            if (!EnsureIdle()) return;
            var ts = ActiveTs;
            if (ts == null) { Ui.Warn("Önce aktif TS seçin (TS Tanımları)."); return; }
            int wait = H.S.PolicyWaitSec;
            var c = ConfirmDialog.Show("TS Tetikle", ts.Name + " - " + ts.PkgName + " [" + ts.PackageId + "]", hosts, source,
                "Önce Online + kimlik + CcmExec kontrol edilir; uymayan cihaz atlanır. TS istemcide yoksa Machine Policy istenir ve en fazla " + wait + " sn beklenir.");
            if (c == null) return;
            bool dry = c.DryRun;
            string name = ts.Name;
            string pkg = ts.PackageId;
            var list = hosts.ToList();
            H.Log(Module, "-", "TS tetikle [" + name + "] BASLADI", OpState.Ok, list.Count + " cihaz, PackageID=" + pkg + ", DRY-RUN=" + dry);
            foreach (var h in list) Results.Set(h, new Dictionary<string, string> { { "Son_Islem", Texts.Pending }, { "Islem_Sonucu", Texts.Pending } }, OpState.None);
            Track(H.Jobs.Start("TS tetikle (" + name + ")" + (dry ? " [DRY-RUN]" : ""), Module, list,
                (h, ct) => TsTrigger.Trigger(h, pkg, dry, wait, H.Reach, ct),
                o => ApplyTrigger(o, name)));
            RememberOp("TS tetikle (" + name + ")", list, hs => Trigger(hs, "tekrar - hata alan cihazlar"), true);
        }

        private void ApplyTrigger(JobOutcome<TsTriggerResult> o, string ts)
        {
            if (!o.Ok || o.Result == null)
            {
                Results.ResolvePending(o.Host, o.PendingFill);
                Results.Set(o.Host, new Dictionary<string, string> { { "Son_Islem", "TS tetikle: " + ts }, { "Islem_Sonucu", o.Kind == OutcomeKind.Cancelled ? Texts.Cancelled : "Hata (Islem hatasi)" } }, OpState.Fail);
                Results.AddDetail(o.Host, "TS tetikle (" + ts + "): " + o.ErrorText);
                H.Log(Module, o.Host, "TS tetikle [" + ts + "]", OpState.Fail, o.ErrorText);
                return;
            }
            var r = o.Result;
            string sh = ShortText.Reason(r.Reason, r.DnsStatus, r.OnlineText);
            string res;
            OpState st;
            switch (r.Code)
            {
                case "Tetiklendi": res = "Tetiklendi"; st = OpState.Ok; break;
                case "DryRun": res = "DRY-RUN: tetiklenecek"; st = OpState.Warn; break;
                case "Politika yok": res = "Politika yok"; st = OpState.Warn; break;
                case "Atlandi": res = "Atlandi (" + sh + ")"; st = OpState.Warn; break;
                default: res = "Hata (" + sh + ")"; st = OpState.Fail; break;
            }
            var v = new Dictionary<string, string> { { "Son_Islem", "TS tetikle: " + ts }, { "Islem_Sonucu", res } };
            if (r.DnsStatus.Length > 0) v["DNS_Durumu"] = ShortText.Dns(r.DnsStatus);
            if (r.OnlineText.Length > 0) v["Online_mi"] = ShortText.Online(r.OnlineText);
            if (r.CcmExec.Length > 0) v["CcmExec_Durumu"] = r.CcmExec;
            Results.Set(o.Host, v, st);
            Results.AddDetail(o.Host, "TS tetikle (" + ts + "): " + r.Code + (r.Reason.Length > 0 ? " - " + r.Reason : "") + "\r\nDNS=" + r.DnsStatus + "; Online=" + r.OnlineText + "; CcmExec=" + r.CcmExec + (r.Detail.Length > 0 ? "\r\n" + r.Detail : ""));
            H.Log(Module, o.Host, "TS tetikle [" + ts + "]", r.Code == "Tetiklendi" ? OpState.Ok : r.Code == "Hata" ? OpState.Fail : OpState.Warn, res + " " + r.Reason);
        }

        private string SingleHost()
        {
            var sel = Results.SelectedHosts;
            if (sel.Count != 1) { Ui.Info("Tabloda tek bir satır seçin."); return null; }
            return sel[0];
        }

        /// <summary>TS adım geçmişi (SCCM, salt okur) -> Cihaz Kartı sekmesi.</summary>
        public void Steps() { var h = SingleHost(); if (h != null) StepsFor(h); }

        public void StepsFor(string h)
        {
            if (!H.RequireConnection()) return;
            var ts = ActiveTs;
            if (ts == null) { Ui.Warn("Önce aktif TS seçin."); return; }
            var site = H.Site;
            string title = "TS adım geçmişi - " + ts.Name + " (SCCM)";
            H.Jobs.StartSingle(title + ": " + h, Module, ct => TsStepReader.GetHistory(site, h, ts.PackageId, ts.DeploymentId), (t, err, c) =>
            {
                H.Store.SetRaw(h, "TS adımları", t ?? ("Hata: " + err));
                H.Main.OpenCard(h, "TS adımları");
            });
        }

        /// <summary>TS istemci detayı (istemciden, salt okur) -> Cihaz Kartı sekmesi.</summary>
        public void ClientDetail() { var h = SingleHost(); if (h != null) ClientDetailFor(h); }

        public void ClientDetailFor(string h)
        {
            var ts = ActiveTs;
            if (ts == null) { Ui.Warn("Önce aktif TS seçin."); return; }
            H.Jobs.Start("TS istemci detayı (" + h + ")", Module, new List<string> { h }, (x, ct) => TsClientReader.GetDetail(x, ts.PackageId), o =>
            {
                H.Store.SetRaw(h, "TS istemci detayı", o.Ok ? o.Result : o.ErrorText);
                H.Main.OpenCard(h, "TS istemci detayı");
            }, new JobOptions { Unit = "islem" });
        }

        public override void OnActivated() { UpdateTsInfo(); }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "TS: kontrol et", Screen = Title, Execute = () => CheckCommand.Execute(null) };
            yield return new PaletteCommand { Text = "TS: durumu sorgula", Screen = Title, Execute = () => StatusCommand.Execute(null) };
            yield return new PaletteCommand { Text = "TS tetikle", Screen = Title, Execute = () => TriggerCommand.Execute(null) };
            yield return new PaletteCommand { Text = "TS adım geçmişi (seçili)", Screen = Title, Execute = Steps };
            yield return new PaletteCommand { Text = "TS istemci detayı (seçili)", Screen = Title, Execute = ClientDetail };
        }
    }
}
