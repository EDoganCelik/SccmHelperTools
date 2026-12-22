using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class PaletteCommand
    {
        public string Text { get; set; }
        public string Screen { get; set; }
        public Action Execute { get; set; }
    }

    public abstract class ScreenViewModel : ViewModelBase
    {
        public abstract string Title { get; }
        public abstract string Glyph { get; }
        public virtual string Module { get { return Title; } }
        public virtual void OnActivated() { }
        public virtual IEnumerable<PaletteCommand> Palette() { return Enumerable.Empty<PaletteCommand>(); }
    }

    public sealed class TargetSet
    {
        public List<string> Hosts;
        public string Source;
    }

    /// <summary>Hostlar üzerinde çalışan ekranlar: ResultView, hedef seçimi, iş takibi, iptal, tekrar dene.</summary>
    public abstract class HostScreenViewModel : ScreenViewModel
    {
        private JobInfo _job;

        protected sealed class LastOperation
        {
            public string Title;
            public List<string> Hosts;
            public Action<List<string>> Run;
            public bool IsWrite;
        }

        protected LastOperation LastOp;
        public ResultView Results { get; private set; }
        public ICommand CancelCommand { get; private set; }
        public ICommand ClearTableCommand { get; private set; }

        protected HostScreenViewModel()
        {
            CancelCommand = new RelayCommand(CancelJob, () => IsBusy);
            ClearTableCommand = new RelayCommand(() => { if (Results != null) Results.Clear(); }, () => !IsBusy && Results != null && Results.TotalCount > 0);
        }

        protected void InitResults(ResultView v)
        {
            Results = v;
            v.Module = Module;
            v.IsBusy = () => IsBusy;
            v.RetryAction = Retry;
            v.CanRetry = () => !IsBusy && LastOp != null;
            v.SelectionChanged += (s, e) => OnPropertyChanged("TargetHint");
            H.Targets.Changed += (s, e) => OnPropertyChanged("TargetHint");
        }

        public bool IsBusy { get { return _job != null && _job.IsRunning; } }
        public JobInfo CurrentJob { get { return _job; } }

        protected void Track(JobInfo job)
        {
            _job = job;
            OnPropertyChanged("IsBusy");
            OnPropertyChanged("CurrentJob");
            if (job == null) return;
            job.Finished += (s, e) =>
            {
                OnPropertyChanged("IsBusy");
                CommandManager.InvalidateRequerySuggested();
                OnJobFinished(job);
            };
        }

        protected virtual void OnJobFinished(JobInfo job)
        {
            H.Status(job.Text);
        }

        protected virtual void CancelJob()
        {
            var j = _job;
            if (j == null || !j.IsRunning) return;
            int left = j.Total - j.Done + j.Waiting;
            if (!Ui.Confirm(left + " iş henüz tamamlanmadı. İptal edilsin mi?\n\nTamamlanan sonuçlar tabloda kalır. Gönderilmiş TS tetikleme / koleksiyon değişikliği / script geri alınamaz.", "İptal", true)) return;
            j.Cancel();
            H.Log(Module, "-", j.Title + " - IPTAL", OpState.Warn, left + " is iptal edildi");
        }

        protected bool EnsureIdle()
        {
            if (!IsBusy) return true;
            Ui.Info("Bu ekranda süren bir iş var. Bitmesini bekleyin ya da iptal edin.");
            return false;
        }

        public string TargetHint
        {
            get
            {
                if (Results != null)
                {
                    int n = Results.SelectedHosts.Count;
                    if (n > 0) return "Hedef: tabloda seçili " + n + " satır";
                }
                return "Hedef: Hedefler listesindeki " + H.Targets.ValidCount + " cihaz";
            }
        }

        /// <summary>Tabloda seçili satırlar varsa onlar, yoksa Hedefler listesindeki tüm cihazlar.</summary>
        protected TargetSet GetTargets()
        {
            if (Results != null)
            {
                var sel = Results.SelectedHosts;
                if (sel.Count > 0) return new TargetSet { Hosts = sel, Source = "tabloda seçili satırlar" };
            }
            var v = H.Targets.Valid.ToList();
            if (v.Count == 0) { Ui.Warn("En az bir geçerli bilgisayar adı girin (sağdaki Hedefler paneli) ya da tabloda satır seçin."); return null; }
            return new TargetSet { Hosts = v, Source = "Hedefler listesindeki tüm cihazlar" };
        }

        protected void RememberOp(string title, IList<string> hosts, Action<List<string>> run, bool isWrite)
        {
            LastOp = new LastOperation { Title = title, Hosts = hosts.ToList(), Run = run, IsWrite = isWrite };
        }

        protected virtual IEnumerable<string> FailedHosts()
        {
            return Results.Rows.Where(r => r.State == OpState.Fail).SelectMany(r => new[] { r.Hostname, r["SourceHost"] }).Where(HostName.IsValid);
        }

        /// <summary>Son işlem, aynı parametrelerle yalnız HATA alan cihazlar için (yazma işleminde yeniden onay).</summary>
        protected void Retry()
        {
            if (!EnsureIdle()) return;
            if (LastOp == null) { Ui.Info("Bu ekranda tekrar denenecek bir işlem yok."); return; }
            var bad = NameMap.Set();
            foreach (var h in FailedHosts()) bad.Add(h);
            var hosts = LastOp.Hosts.Where(bad.Contains).ToList();
            if (hosts.Count == 0) { Ui.Info("Son işlemde (" + LastOp.Title + ") hata alan cihaz yok."); return; }
            if (!LastOp.IsWrite && !Ui.Confirm("İşlem: " + LastOp.Title + "\n\nHata alan " + hosts.Count + " cihaz:\n" + HostName.Preview(hosts) + "\n\nTekrar denensin mi?", "Başarısızları tekrar dene")) return;
            H.Log(Module, "-", LastOp.Title + " - TEKRAR", OpState.Ok, hosts.Count + " cihaz");
            LastOp.Run(hosts);
        }

        /// <summary>Kısa SMS Provider sorgusu (onay penceresi bilgisi vb.) — en fazla N sn bekler, arayüzü kilitlemez gibi davranır.</summary>
        protected static T QuickQuery<T>(Func<T> f, int timeoutMs, T fallback)
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var t = Task.Run(f);
                return t.Wait(timeoutMs) ? t.Result : fallback;
            }
            catch { return fallback; }
            finally { Mouse.OverrideCursor = null; }
        }
    }

    /// <summary>Her ekrandan erişilen ortak işlemler (istemci eylemi, koleksiyon ekle/çıkar).</summary>
    public static class HostOps
    {
        private static AppHost H { get { return AppHost.Current; } }

        public static JobInfo RunClientAction(CcmAction action, IList<string> hosts, string hostSource, ResultView view, string module)
        {
            if (hosts == null || hosts.Count == 0) { Ui.Info("Seçili satırlarda / Hedeflerde geçerli bir cihaz adı yok."); return null; }
            if (action.IsSpecial)
            {
                string extra = action.IsRepair
                    ? "ccmrepair hedefte arka planda çalışır (birkaç dakika); bu sırada SCCM ajanı yeniden başlar ve eylem / script almaz."
                    : "SMS Agent Host (CcmExec) durdurulup başlatılır (durdurma 90 sn, başlatma 60 sn beklenir).";
                if (ConfirmDialog.Show(action.Name, null, hosts, hostSource, extra, null, null, false) == null) return null;
                H.Log(module, "-", "Istemci eylemi [" + action.Name + "] BASLADI", OpState.Ok, hosts.Count + " cihaz");
            }
            else if (hosts.Count > H.S.MaxBatch)
            {
                Ui.Warn("Tek seferde en fazla " + H.S.MaxBatch + " cihaz. Seçilen: " + hosts.Count + ". İşlem yapılmadı.", "Üst sınır aşıldı");
                return null;
            }
            bool parserStyle = !view.HasColumn("Islem_Sonucu");
            string shortName = action.IsRepair ? "Onarim" : action.IsRestart ? "CcmExec restart" : "Eylem";
            foreach (var h in hosts)
            {
                if (parserStyle) view.SetForHost(h, new Dictionary<string, string> { { "CcmExec_Durumu", Texts.Pending } });
                else view.Set(h, new Dictionary<string, string> { { "Son_Islem", Texts.Pending }, { "Islem_Sonucu", Texts.Pending } }, OpState.None);
            }
            return H.Jobs.Start("İstemci eylemi (" + action.Name + ")", module, hosts.ToList(),
                (h, ct) => CcmClientActions.Execute(h, action, H.Reach),
                o =>
                {
                    var r = o.Result;
                    if (!o.Ok || r == null) r = new ActionResult { Hostname = o.Host, Action = action.Name, State = OpState.Fail, Result = o.ErrorText };
                    string res;
                    OpState st = r.State;
                    if (o.Kind == OutcomeKind.Cancelled) { res = Texts.Cancelled; st = OpState.Fail; }
                    else if (r.State == OpState.Fail && Regex.IsMatch(r.Result ?? "", "^(Cevrimdisi|DNS:)")) { res = "Atlandi (" + ShortText.Reason(r.Result) + ")"; st = OpState.Fail; }
                    else if (r.State == OpState.Fail) res = "Hata (" + ShortText.Reason(r.Result) + ")";
                    else res = ShortText.ActionResult(r.Result, r.State);
                    if (parserStyle) view.SetForHost(o.Host, new Dictionary<string, string> { { "CcmExec_Durumu", shortName + ": " + res } });
                    else
                    {
                        var v = new Dictionary<string, string> { { "Son_Islem", action.Name }, { "Islem_Sonucu", res } };
                        if (r.Reach != null && view.HasColumn("DNS_Durumu")) { v["DNS_Durumu"] = ShortText.Dns(r.Reach.DnsText); v["Online_mi"] = ShortText.Online(r.Reach.OnlineText); if (view.HasColumn("IP")) v["IP"] = r.Reach.PingIp; }
                        view.Set(o.Host, v, st);
                    }
                    view.AddDetail(o.Host, action.Name + ": " + r.Result + (string.IsNullOrEmpty(r.Detail) ? "" : "\r\n" + r.Detail));
                    H.Log(module, o.Host, "Istemci eylemi [" + action.Name + "]", r.State, r.Result);
                });
        }

        public static void RunCollectionChange(bool add, CollectionDef coll, IList<string> hosts, string hostSource, ResultView view, string module)
        {
            if (!H.RequireConnection()) return;
            if (coll == null) { Ui.Warn("Önce koleksiyon seçin (Koleksiyonlar ekranı > tanımlar)."); return; }
            if (hosts == null || hosts.Count == 0) { Ui.Info("Geçerli bir cihaz adı yok."); return; }
            var site = H.Site;
            string verb = add ? "Koleksiyona Ekle" : "Koleksiyondan Cikar";
            string verbLog = add ? "Koleksiyona ekle" : "Koleksiyondan cikar";

            // Bagli deployment uyarisi (salt okur)
            List<DeploymentRef> deps = null;
            var depTask = Task.Run(() => { try { return CollectionService.GetDeployments(site, coll.Id); } catch { return null; } });
            System.Windows.Input.Mouse.OverrideCursor = Cursors.Wait;
            try { if (depTask.Wait(15000)) deps = depTask.Result; }
            finally { System.Windows.Input.Mouse.OverrideCursor = null; }
            string warning = null, ack = null;
            if (deps == null) warning = "Bağlı deployment bilgisi alınamadı (SMS_DeploymentSummary).";
            else if (deps.Count > 0)
            {
                var req = deps.Where(d => d.Required).ToList();
                warning = "Bu koleksiyona " + deps.Count + " deployment bağlı" + (req.Count > 0 ? " (" + req.Count + " ZORUNLU: " + string.Join(", ", req.Select(d => d.SoftwareName).Take(5)) + ")" : "") + ".";
                if (req.Count > 0 && add) ack = "Zorunlu deployment olduğunu biliyorum";
            }
            bool refresh = H.S.RequestRefresh;
            string extra = refresh ? "Koleksiyon yenileme (RequestRefresh) istenecek." : "Koleksiyon yenileme istenmeyecek (Ayarlar).";
            var c = ConfirmDialog.Show(verb, coll.Short + " - " + coll.Name + " [" + coll.Id + "]", hosts, hostSource, extra, warning, ack);
            if (c == null) return;
            bool dry = c.DryRun;
            H.Log(module, "-", verbLog + " [" + coll.Id + " " + coll.Short + "] BASLADI", OpState.Ok, hosts.Count + " cihaz, DRY-RUN=" + dry + ", RequestRefresh=" + refresh);

            var collVm = H.Main.Collections;
            var views = new List<ResultView> { view };
            if (collVm != null && !ReferenceEquals(collVm.Results, view)) views.Add(collVm.Results);
            foreach (var v in views)
                if (v.HasColumn("Islem_Sonucu"))
                    foreach (var h in hosts) v.Set(h, new Dictionary<string, string> { { "Son_Islem", Texts.Pending }, { "Islem_Sonucu", Texts.Pending } }, OpState.None);

            var defs = H.S.Collections.ToList();
            var allIds = defs.Select(d => d.Id).ToList();
            string tpl = H.S.RuleNameTemplate;
            var list = hosts.ToList();
            var job = H.Jobs.StartSingle(verb + " (" + coll.Short + ")" + (dry ? " [DRY-RUN]" : ""), module,
                ct => CollectionService.Change(site, coll.Id, add, list, dry, refresh, allIds, tpl),
                (r, err, cancelled) => ApplyCollection(r, err, cancelled, add, coll, list, views, defs, module, dry));
            if (collVm != null) collVm.TrackExternal(job);
        }

        private static void ApplyCollection(CollChangeResult r, string err, bool cancelled, bool add, CollectionDef coll, List<string> hosts,
            List<ResultView> views, List<CollectionDef> defs, string module, bool dry)
        {
            string verb = add ? "Koleksiyona ekle" : "Koleksiyondan cikar";
            if (r == null)
            {
                string msg = cancelled ? Texts.Cancelled : "Islem hatasi: " + err;
                foreach (var v in views)
                    if (v.HasColumn("Islem_Sonucu"))
                        foreach (var h in hosts)
                        {
                            v.Set(h, new Dictionary<string, string> { { "Son_Islem", verb + ": " + coll.Short }, { "Islem_Sonucu", cancelled ? Texts.Cancelled : "Islem hatasi" } }, OpState.Fail);
                            v.AddDetail(h, verb + " (" + coll.Short + " [" + coll.Id + "]): " + msg + (cancelled ? " (iptal edildi; SMS Provider tarafinda islem tamamlanmis olabilir - Kontrol ile uyelige bakin)" : ""));
                        }
                H.Log(module, "-", verb + " [" + coll.Id + "]", OpState.Fail, msg);
                H.Status(verb + ": " + msg);
                return;
            }
            foreach (var x in r.Results)
            {
                var vals = new Dictionary<string, string> { { "Son_Islem", verb + ": " + coll.Short }, { "Islem_Sonucu", x.Code } };
                if (x.Rid.HasValue)
                {
                    vals["ResourceId"] = x.Rid.Value.ToString();
                    if (r.Coll != null) vals["Uye_Koleksiyonlar"] = CollectionService.FormatMembership(defs, r.Coll, x.Rid);
                }
                var di = r.Devices != null ? DeviceRepository.Find(r.Devices, x.Host) : null;
                if (di != null && di.Ok) { vals["SCCM_Kayit"] = DeviceRepository.KayitText(di); vals["Boundary_Groups"] = di.BoundaryGroups; vals["OS_Build"] = di.OsBuild; }
                foreach (var v in views)
                {
                    if (!v.HasColumn("Islem_Sonucu")) continue;
                    var vv = vals.Where(kv => v.HasColumn(kv.Key) || kv.Key == "ResourceId").ToDictionary(kv => kv.Key, kv => kv.Value);
                    v.Set(x.Host, vv, OpState.None);
                    v.AddDetail(x.Host, verb + " (" + coll.Short + " [" + coll.Id + "]): " + x.Code + " - " + x.Detail);
                }
                var st = x.Changed ? OpState.Ok : (x.Code == "Yetki yok" || x.Code == "Islem hatasi") ? OpState.Fail : OpState.Warn;
                H.Log(module, x.Host, verb + " [" + coll.Id + " " + coll.Short + "]", st, x.Code);
            }
            var phr = new[]
            {
                new[] { "Eklendi", "eklendi" }, new[] { "Cikarildi", "cikarildi" }, new[] { "Zaten uye", "zaten uyeydi" }, new[] { "Uye degil", "uye degildi" },
                new[] { "SCCM kaydi yok", "SCCM kaydi yok" }, new[] { "Direct uye degil, cikarilamaz", "direct uye degil (cikarilamaz)" },
                new[] { "DRY-RUN: eklenecek", "eklenecek (DRY-RUN)" }, new[] { "DRY-RUN: cikarilacak", "cikarilacak (DRY-RUN)" },
                new[] { "Yetki yok", "yetki yok" }, new[] { "Islem hatasi", "islem hatasi" }
            };
            var parts = phr.Select(p => new { n = r.Results.Count(x => x.Code == p[0]), t = p[1] }).Where(p => p.n > 0).Select(p => p.n + " " + p.t);
            string sum = coll.Short + ": " + string.Join(", ", parts) + (r.Refreshed ? " | koleksiyon yenileme istendi" : "");
            H.Log(module, "-", verb + " [" + coll.Id + " " + coll.Short + "] OZET", r.Ok ? OpState.Ok : OpState.Fail, sum);
            H.Status(verb + " tamamlandı. " + sum);
            var errs = r.Results.Where(x => x.Code == "Yetki yok" || x.Code == "Islem hatasi").Take(3).Select(x => x.Host + ": " + x.Detail).ToList();
            var collVm = H.Main.Collections;
            var changed = r.Results.Where(x => x.Changed && x.Rid.HasValue).ToList();
            if (collVm != null && !dry && changed.Count > 0) collVm.StartReflection(coll, add, changed);
            Ui.Info(sum + (r.Error.Length > 0 ? "\n\nHata: " + r.Error : "") + (errs.Count > 0 ? "\n\nİlk hatalar (tamamı: Cihaz Kartı):\n" + string.Join("\n", errs) : ""), verb);
        }
    }
}
