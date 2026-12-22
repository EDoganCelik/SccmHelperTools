using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>Cihaz başına script işi: erişim + servis kontrolü + gönderim (sonuç toplu yoklamadan).</summary>
    public sealed class ScriptHostResult
    {
        public string Host = "";
        public ReachResult Reach;
        public ServiceCheck Svc;
        public SccmDeviceInfo Info;
        public ScriptSendResult Send;
    }

    /// <summary>Script sonucunun yazılacağı yer (Script ekranı tablosu ya da Update Parser).</summary>
    public interface IScriptTarget
    {
        void OnChecked(ScriptHostResult r, AdLookup ad);
        void OnFinal(ScriptHostResult r, AdLookup ad);
        void OnFailed(string host, string message, bool cancelled);
        void OnSccmInfo(string host, SccmDeviceInfo info);
    }

    public sealed class ScriptsViewModel : HostScreenViewModel, IScriptTarget
    {
        private CmScript _selected;
        private string _preview = "";
        private int _timeout;
        private bool _onlyApproved;
        private string _catalogInfo = "Katalog yüklenmedi.";
        private readonly Dictionary<string, string> _outputs = NameMap.Create<string>();

        public override string Title { get { return "SCCM Script"; } }
        public override string Glyph { get { return ""; } }

        public ObservableCollection<CmScript> Scripts { get; private set; }
        public ICommand RefreshCommand { get; private set; }
        public ICommand SendCommand { get; private set; }
        public ICommand ToParserCommand { get; private set; }

        public ScriptsViewModel()
        {
            Scripts = new ObservableCollection<CmScript>();
            _timeout = H.S.ScriptTimeoutSec;
            var cols = Cols.Make("Hostname", "DNS_Durumu", "Online_mi", "IP", "AD_Durumu", "AD_LastLogon", "Calisan_Servisler", "Calismayan_Servisler", "CcmExec_Durumu",
                "SCCM_Kayit", "Boundary_Groups", "OS_Build", "Son_Islem");
            cols.Add(new ColumnDef("Islem_Sonucu", "Islem Sonucu / Script Ciktisi", 360));
            cols.AddRange(Cols.Make("Hata_Not"));
            InitResults(new ResultView("Scripts", cols));
            Results.ContextMenuBuilder = () => new List<MenuEntry>
            {
                new MenuEntry { Header = "Seçili çıktıları Update Parser'a gönder", Execute = ToParser },
                new MenuEntry { Header = "Script çıktısını göster", Execute = ShowOutput }
            };
            RefreshCommand = new RelayCommand(RefreshCatalog, () => H.Connected);
            SendCommand = new RelayCommand(() => { var t = GetTargets(); if (t != null) Send(t.Hosts, t.Source, this, Results, Module); }, () => !IsBusy && H.Connected);
            ToParserCommand = new RelayCommand(ToParser, () => _outputs.Count > 0);
            H.SiteChanged += (s, e) => { if (H.Connected && Scripts.Count == 0) RefreshCatalog(); };
            H.Poller.Changed += (s, e) => OnPropertyChanged("PollText");
        }

        public bool OnlyApproved
        {
            get { return _onlyApproved; }
            set { if (SetProperty(ref _onlyApproved, value)) RefreshCatalog(); }
        }

        public string CatalogInfo { get { return _catalogInfo; } set { SetProperty(ref _catalogInfo, value); } }

        public string PollText
        {
            get { return "Sonuç bekleyen: " + H.Poller.Count + " · yoklama turu: " + H.Poller.PollCount + (string.IsNullOrEmpty(H.Poller.LastError) ? "" : " · son hata: " + H.Poller.LastError); }
        }

        public CmScript SelectedScript
        {
            get { return _selected; }
            set
            {
                if (!SetProperty(ref _selected, value)) return;
                OnPropertyChanged("SelectedInfo");
                LoadPreview();
                if (value != null) { H.S.LastScriptGuid = value.Guid; H.SaveSettings(); }
            }
        }

        public string SelectedInfo
        {
            get
            {
                var s = _selected;
                if (s == null) return "";
                return "Sürüm " + s.Version + " · Yazar: " + s.Author + " · " + s.ApprovalText + (s.IsApproved ? "" : "  — ONAYSIZ script çalıştırılamaz");
            }
        }

        public string Preview { get { return _preview; } set { SetProperty(ref _preview, value); } }

        public int TimeoutSec
        {
            get { return _timeout; }
            set
            {
                int v = Math.Max(30, Math.Min(900, value));
                if (SetProperty(ref _timeout, v)) { H.S.ScriptTimeoutSec = v; H.SaveSettings(); }
            }
        }

        public override void OnActivated()
        {
            OnPropertyChanged("PollText");
            if (H.Connected && Scripts.Count == 0) RefreshCatalog();
        }

        public void RefreshCatalog()
        {
            if (!H.RequireConnection()) return;
            var site = H.Site;
            CatalogInfo = "Katalog yükleniyor...";
            H.Jobs.StartSingle("SCCM script kataloğu", Module, ct => ScriptCatalog.List(site), (list, err, c) =>
            {
                if (list == null) { CatalogInfo = "Katalog alınamadı: " + err; return; }
                string keep = _selected != null ? _selected.Guid : H.S.LastScriptGuid;
                Scripts.Clear();
                foreach (var s in list.Where(x => !_onlyApproved || x.IsApproved)) Scripts.Add(s);
                CatalogInfo = list.Count + " script (" + list.Count(x => x.IsApproved) + " onaylı)";
                SelectedScript = Scripts.FirstOrDefault(x => string.Equals(x.Guid, keep, StringComparison.OrdinalIgnoreCase));
            });
        }

        private void LoadPreview()
        {
            var s = _selected;
            if (s == null || !H.Connected) { Preview = ""; return; }
            var site = H.Site;
            Preview = "(içerik yükleniyor...)";
            H.Jobs.StartSingle("Script içeriği: " + s.Name, Module, ct => ScriptCatalog.GetText(site, s.RelPath), (t, err, c) =>
            {
                if (!ReferenceEquals(_selected, s)) return;
                Preview = t ?? ("(Script içeriği okunamadı: " + err + ")");
            });
        }

        // ---------- gonderim (Panel 1 ve Parser ortak) ----------

        /// <summary>
        /// Start-ScriptSend: onay -> (SCCM kayıtları toplu) -> cihaz başına DNS/ping/kimlik + servis kontrolü ->
        /// ÇEVRİMDIŞI / kimliği doğrulanamayan cihaza GÖNDERİLMEZ -> gönderim -> toplu yoklama.
        /// </summary>
        public JobInfo Send(IList<string> hosts, string source, IScriptTarget target, ResultView pendingView, string module, CmScript script = null)
        {
            if (!H.RequireConnection()) return null;
            var s = script ?? _selected;
            if (s == null) { Ui.Warn("Önce SCCM Script ekranında bir script seçin."); return null; }
            if (!s.IsApproved) { Ui.Warn("Bu script SCCM'de ONAYLANMAMIŞ; çalıştırılamaz."); return null; }
            if (hosts == null || hosts.Count == 0) return null;
            var services = H.S.Services.ToList();
            var site = H.Site;
            var param = QuickQuery(() => { try { return ScriptCatalog.BuildParam(site, s.RelPath); } catch { return null; } }, 30000, null);
            if (param == null) { Ui.Error("Script bilgisi alınamadı (SMS_Scripts)."); return null; }
            string extra = "DNS / ping / kimlik / AD / servis (" + string.Join(", ", services) + ") kontrolü de çalıştırılır.\n" +
                           "Cevap bekleme süresi: " + _timeout + " sn. Çevrimdışı (ya da kimliği doğrulanamayan) cihazlara script GÖNDERİLMEZ.\n" +
                           "Script bu makinelerde SYSTEM hesabıyla çalışacak.";
            var c = ConfirmDialog.Show("Script Gönder", s.Name + "  (v" + s.Version + ") — Yazar: " + s.Author, hosts, source, extra,
                param.HasParams ? "Bu script parametre tanımlıyor; parametreler BOŞ gönderilecek." : null);
            if (c == null) return null;
            bool dry = c.DryRun;
            int timeout = _timeout;
            string paramB64 = param.Param;
            var list = hosts.ToList();
            H.Log(module, "-", "Script: " + s.Name + " BASLADI", OpState.Ok, list.Count + " cihaz, DRY-RUN=" + dry);

            if (pendingView != null)
                pendingView.SetPending(list, new[] { "DNS_Durumu", "Online_mi", "IP", "AD_Durumu", "AD_LastLogon", "Calisan_Servisler", "Calismayan_Servisler", "CcmExec_Durumu", "Islem_Sonucu" }.Where(pendingView.HasColumn), true, true);

            string title = "Script: " + s.Name + (dry ? " [DRY-RUN]" : "");
            var job = H.Jobs.CreateJob(title, module, list.Count);
            job.Phase = "SCCM kayıtları alınıyor (toplu sorgu)";
            job.CancelRequested += (o, e) =>
            {
                foreach (var it in H.Poller.Cancel(i => ReferenceEquals(i.Tag, job)))
                    target.OnFailed(it.Host, "Script sonucu beklenirken iptal edildi (gönderilmiş script geri alınamaz).", true);
            };
            H.Jobs.StartSingle(title, module, ct => DeviceRepository.GetDeviceMap(site, list), (map, err, cancelled) =>
            {
                if (map == null) map = NameMap.Create<SccmDeviceInfo>();
                foreach (var h in list) { var i = DeviceRepository.Find(map, h); if (i != null) target.OnSccmInfo(h, i); }
                if (!job.IsRunning) { foreach (var h in list) target.OnFailed(h, Texts.Cancelled, true); return; }
                job.Phase = "";
                H.Jobs.Start(title, module, list, (h, ct) =>
                {
                    var r = new ScriptHostResult { Host = h, Info = DeviceRepository.Find(map, h) };
                    r.Reach = H.Reach.Check(h);
                    if (!r.Reach.DnsOk) r.Svc = ServiceCheck.NotChecked("Kontrol edilemedi (DNS)");
                    else if (!r.Reach.Online) r.Svc = ServiceCheck.NotChecked("Kontrol edilemedi (cevrimdisi)");
                    else r.Svc = ServiceStatusReader.Check(h, services, r.Reach.Identity == IdentityState.Exempt);
                    ct.ThrowIfCancellationRequested();
                    if (!r.Reach.Online)
                    {
                        string why = r.Reach.Note.Length > 0 ? r.Reach.Note : r.Reach.OnlineText;
                        r.Send = new ScriptSendResult { Action = "Script: " + s.Name, State = OpState.Fail, Result = "Script gonderilmedi - cihaz cevrimdisi (" + why + ")", Detail = "Cevrimdisi oldugu icin SCCM'e gonderim yapilmadi. " + why };
                    }
                    else if (dry) r.Send = new ScriptSendResult { Action = "Script: " + s.Name, State = OpState.Warn, Result = "DRY-RUN: gonderilecek", Detail = "DRY-RUN: SMS Provider'a gonderilmedi" };
                    else r.Send = RunScriptService.Send(site, h, s, paramB64, r.Info);
                    return r;
                },
                o =>
                {
                    if (!o.Ok || o.Result == null) { target.OnFailed(o.Host, o.ErrorText, o.Kind == OutcomeKind.Cancelled); return; }
                    var r = o.Result;
                    var ad = H.Ad.Lookup(o.Host);
                    if (!r.Send.Pending) { target.OnFinal(r, ad); return; }
                    target.OnChecked(r, ad);
                    job.AddWaiting();
                    H.Poller.Add(new PollItem
                    {
                        Host = o.Host, Site = site, ScriptGuid = s.Guid, Rid = r.Send.ResourceId ?? 0, Op = r.Send.OperationId,
                        Start = r.Send.SentAt ?? DateTime.Now, TimeoutSec = timeout, Tag = job,
                        OnComplete = (it, po) =>
                        {
                            Complete(r, it, po);
                            target.OnFinal(r, H.Ad.Lookup(o.Host));
                            job.ReleaseWaiting();
                        }
                    });
                }, null, job);
            }, job);
            if (ReferenceEquals(target, this))
            {
                Track(job);
                RememberOp(title, list, hs => Send(hs, "tekrar - hata alan cihazlar", target, pendingView, module, script), true);
            }
            return job;
        }

        /// <summary>Complete-ScriptItem: yoklamadan sonuç geldi ya da süre doldu ve analiz bitti.</summary>
        private static void Complete(ScriptHostResult r, PollItem it, PollOutcome po)
        {
            var b = r.Send;
            b.Pending = false;
            if (po.HasStatus)
            {
                string o = (po.Output ?? "").TrimStart('﻿').Trim();
                bool ok = !po.ExitCode.HasValue || po.ExitCode.Value == 0;
                b.Output = o;
                b.ExitCode = po.ExitCode;
                b.Detail = "OperationID: " + it.Op + "\r\nExit code: " + po.ExitCode + "\r\nCikti:\r\n" + o;
                b.State = ok ? OpState.Ok : OpState.Warn;
                // Grid'e sadece CIKTI yazilir (satirlar ' | ' ile birlestirilir); exit code / OperationID detayda.
                b.Result = o.Length > 0 ? string.Join(" | ", Regex.Split(o, "\r\n|\n|\r").Select(x => x.Trim()).Where(x => x.Length > 0))
                         : ok ? "Script calisti, cikti bos." : "Script calisti, cikti bos (exit code " + po.ExitCode + ").";
            }
            else
            {
                b.State = po.VerdictState;
                b.Result = po.VerdictText;
                b.Detail = "OperationID: " + it.Op + (it.Seen ? "\r\nSCCM'de durum kaydi goruldu ancak sonuc/cikti gelmedi." : "");
            }
        }

        // ---------- IScriptTarget: Script ekrani tablosu (Panel 1) ----------

        void IScriptTarget.OnSccmInfo(string host, SccmDeviceInfo info)
        {
            Results.Set(host, new Dictionary<string, string> { { "SCCM_Kayit", DeviceRepository.KayitText(info) }, { "Boundary_Groups", info.BoundaryGroups }, { "OS_Build", info.OsBuild } });
        }

        void IScriptTarget.OnChecked(ScriptHostResult r, AdLookup ad)
        {
            var v = CheckValues(r, ad);
            v["Islem_Sonucu"] = "Gonderildi - sonuc bekleniyor";
            v["Son_Islem"] = r.Send.Action;
            Results.Set(r.Host, v, OpState.Pending);
        }

        public static Dictionary<string, string> CheckValues(ScriptHostResult r, AdLookup ad)
        {
            return new Dictionary<string, string>
            {
                { "DNS_Durumu", ShortText.Dns(r.Reach.DnsText) }, { "Online_mi", ShortText.Online(r.Reach.OnlineText) },
                { "AD_Durumu", ad.Status }, { "AD_LastLogon", ad.LastLogon },
                { "Calisan_Servisler", r.Svc.Running }, { "Calismayan_Servisler", r.Svc.NotRunning }, { "CcmExec_Durumu", r.Svc.CcmExec },
                { "IP", r.Reach.PingIp }
            };
        }

        /// <summary>Update-GridFromScript (yalnız bu ekranın tablosu).</summary>
        void IScriptTarget.OnFinal(ScriptHostResult r, AdLookup ad)
        {
            var b = r.Send;
            var notes = new List<string>();
            if (ad.Detail.Length > 0) notes.Add(ad.Detail);
            if (r.Reach.Note.Length > 0) notes.Add(r.Reach.Note);
            if (r.Svc.Note.Length > 0) notes.Add(r.Svc.Note);
            if (b.ExitCode.HasValue && b.ExitCode.Value != 0) notes.Add("Script exit code: " + b.ExitCode.Value);
            var state = b.State;
            if (state == OpState.Ok && ((r.Svc.NotRunning.Length > 0 && !r.Svc.NotRunning.StartsWith("Kontrol edil", StringComparison.Ordinal)) || r.Svc.CcmExec == "Yok")) state = OpState.Warn;
            string res = ErrorText.Clean(b.Result);
            var v = CheckValues(r, ad);
            v["Son_Islem"] = b.Action;
            v["Islem_Sonucu"] = b.Output.Length > 0 ? res : res.StartsWith("Script calisti", StringComparison.Ordinal) ? "Cikti bos" : ShortText.Reason(res, r.Reach.DnsText, r.Reach.OnlineText);
            v["Hata_Not"] = ShortText.Reason(string.Join(" | ", notes), r.Reach.DnsText, r.Reach.OnlineText);
            Results.Set(r.Host, v, state);
            _outputs[r.Host] = b.Output;
            string d = b.Action + ": " + b.Result + "\r\nAD: " + ad.Status + "; LastLogon: " + ad.LastLogon + "; DNS: " + r.Reach.DnsText + "; Online: " + r.Reach.OnlineText + "; CcmExec: " + r.Svc.CcmExec;
            if (r.Svc.Detail.Count > 0) d += "\r\nServisler: " + string.Join(", ", r.Svc.Detail.Select(x => x.Name + "=" + x.Status));
            if (notes.Count > 0) d += "\r\nNot: " + string.Join(" | ", notes);
            if (b.Detail.Length > 0) d += "\r\n" + b.Detail;
            Results.AddDetail(r.Host, d);
            if (b.Output.Length > 0) H.Store.Get(r.Host).Raw["Script çıktısı (" + b.Action + ")"] = b.Output;
            H.Log(Module, r.Host, b.Action, state, b.Result);
            CommandManager.InvalidateRequerySuggested();
        }

        void IScriptTarget.OnFailed(string host, string message, bool cancelled)
        {
            Results.ResolvePending(host, cancelled ? Texts.Cancelled : Texts.NotReceived);
            Results.Set(host, new Dictionary<string, string> { { "Son_Islem", "Script" }, { "Islem_Sonucu", cancelled ? Texts.Cancelled : ShortText.Reason(message) } }, OpState.Fail);
            Results.AddDetail(host, "Script: " + message);
            H.Log(Module, host, "Script", OpState.Fail, message);
        }

        // ---------- Update Parser'a aktarim ----------

        private void ToParser()
        {
            var sel = Results.SelectedHosts;
            var hosts = sel.Count > 0 ? sel : _outputs.Keys.ToList();
            var items = hosts.Where(h => _outputs.ContainsKey(h)).Select(h => new KeyValuePair<string, string>(h, _outputs[h])).ToList();
            if (items.Count == 0) { Ui.Info("Aktarılacak script çıktısı yok (önce script çalıştırın)."); return; }
            H.Main.Parser.ReceiveOutputs(items);
            H.Main.Navigate(H.Main.Parser);
        }

        private void ShowOutput()
        {
            var sel = Results.SelectedHosts;
            if (sel.Count == 0) return;
            string o;
            Ui.ShowText("Script çıktısı: " + sel[0], _outputs.TryGetValue(sel[0], out o) ? o : "(çıktı yok)");
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Script gönder", Screen = Title, Execute = () => SendCommand.Execute(null) };
            yield return new PaletteCommand { Text = "Script kataloğunu yenile", Screen = Title, Execute = RefreshCatalog };
            yield return new PaletteCommand { Text = "Script çıktılarını Update Parser'a gönder", Screen = Title, Execute = ToParser };
        }
    }
}
