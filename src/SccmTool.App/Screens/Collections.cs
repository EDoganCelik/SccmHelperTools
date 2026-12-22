using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class CollDefRow : ObservableObject
    {
        private string _short = "", _id = "", _val = "";
        public string Short { get { return _short; } set { SetProperty(ref _short, value ?? ""); } }
        public string IdOrName { get { return _id; } set { SetProperty(ref _id, value ?? ""); } }
        public string Validation { get { return _val; } set { SetProperty(ref _val, value ?? ""); } }
    }

    /// <summary>
    /// Koleksiyon Yönetimi: ts_tool davranışları aynen (Direct kural, idempotent, doğrulama, toplu -> tekil) +
    /// bilgi kartı, bağlı deployment uyarısı, yansıma takibi, üye listesi, karşılaştırma, son işlemi geri al.
    /// </summary>
    public sealed class CollectionsViewModel : HostScreenViewModel
    {
        private CollectionDef _selected;
        private string _infoText = "";
        private string _depText = "";
        private bool _validating;
        private int _tab;
        private string _membersFor = "";   // üye tablosunda gösterilen koleksiyon
        private JobInfo _updateJob;
        private string _membersNote = "", _updateText = "";
        private bool _membersOld;

        public override string Title { get { return "Koleksiyonlar"; } }
        public override string Glyph { get { return ""; } }

        public ObservableCollection<CollDefRow> Defs { get; private set; }
        public ObservableCollection<CollectionDef> CollectionsList { get; private set; }
        public ResultView MembersView { get; private set; }
        public ResultView CompareView { get; private set; }
        public ICommand SaveDefsCommand { get; private set; }
        public ICommand AddCommand { get; private set; }
        public ICommand RemoveCommand { get; private set; }
        public ICommand InfoCommand { get; private set; }
        public ICommand MembersCommand { get; private set; }
        public ICommand CompareCommand { get; private set; }
        public ICommand UpdateMembershipCommand { get; private set; }
        public ICommand UndoCommand { get; private set; }
        public ICommand ReadMembershipCommand { get; private set; }
        public ICommand NewDefCommand { get; private set; }
        public ICommand DeleteDefCommand { get; private set; }
        public ICommand EditDefsCommand { get; private set; }

        private object _selectedDef;
        /// <summary>Tanımlar tablosunda seçili satır (yeni satır yer tutucusu da gelebilir; o yüzden object).</summary>
        public object SelectedDef { get { return _selectedDef; } set { SetProperty(ref _selectedDef, value); } }

        public CollectionsViewModel()
        {
            Defs = new ObservableCollection<CollDefRow>();
            CollectionsList = new ObservableCollection<CollectionDef>();
            InitResults(new ResultView("Collections", Cols.Make("Hostname", "SCCM_Kayit", "Uye_Koleksiyonlar", "Boundary_Groups", "OS_Build", "Son_Islem", "Islem_Sonucu", "Yansima", "Hata_Not", "ResourceId")));
            MembersView = new ResultView("CollMembers", new[] { new ColumnDef("Hostname", "Hostname", 180), new ColumnDef("ResourceId", "ResourceId", 110), new ColumnDef("Uyelik", "Uyelik", 160), new ColumnDef("Istemci", "Istemci", 90), new ColumnDef("Kural", "Kural durumu", 360) })
            { Module = Title, StateFunc = r => r["Kural"] == RemovedText ? OpState.Warn : OpState.None };
            CompareView = new ResultView("CollCompare", new[] { new ColumnDef("Hostname", "Hostname", 180), new ColumnDef("Karsilastirma", "Karsilastirma", 300) })
            {
                Module = Title,
                StateFunc = r => r["Karsilastirma"] == "Her ikisinde" ? OpState.Ok : OpState.Warn
            };
            SaveDefsCommand = new RelayCommand(SaveDefs, () => !_validating);
            AddCommand = new RelayCommand(() => Change(true), () => _selected != null && H.Connected);
            RemoveCommand = new RelayCommand(() => Change(false), () => _selected != null && H.Connected);
            InfoCommand = new RelayCommand(LoadInfo, () => _selected != null && H.Connected);
            MembersCommand = new RelayCommand(LoadMembers, () => _selected != null && H.Connected);
            CompareCommand = new RelayCommand(Compare, () => _selected != null && H.Connected);
            UpdateMembershipCommand = new RelayCommand(UpdateMembership, () => _selected != null && H.Connected && !UpdatingMembership);
            UndoCommand = new RelayCommand(Undo, () => H.Connected);
            ReadMembershipCommand = new RelayCommand(ReadMembership, () => !IsBusy && H.Connected);
            NewDefCommand = new RelayCommand(NewDef, () => !_validating);
            DeleteDefCommand = new RelayCommand(DeleteDef, () => !_validating && _selectedDef is CollDefRow);
            EditDefsCommand = new RelayCommand(() => TabIndex = 3);
            LoadDefs();
            H.SiteChanged += (s, e) => { if (H.Connected) LoadInfo(); };
        }

        public int TabIndex { get { return _tab; } set { SetProperty(ref _tab, value); } }

        public bool RequestRefresh
        {
            get { return H.S.RequestRefresh; }
            set { H.S.RequestRefresh = value; H.SaveSettings(); OnPropertyChanged(); }
        }

        public string RuleNameTemplate
        {
            get { return H.S.RuleNameTemplate; }
            set { H.S.RuleNameTemplate = string.IsNullOrWhiteSpace(value) ? "{Host}" : value.Trim(); H.SaveSettings(); OnPropertyChanged(); }
        }

        public CollectionDef SelectedCollection
        {
            get { return _selected; }
            set { if (SetProperty(ref _selected, value)) { InfoText = ""; DeploymentText = ""; UpdateText = ""; LoadInfo(); } }
        }

        public string InfoText { get { return _infoText; } private set { SetProperty(ref _infoText, value); } }
        public string DeploymentText { get { return _depText; } private set { SetProperty(ref _depText, value); } }

        public void TrackExternal(JobInfo job) { if (job != null && !IsBusy) Track(job); }

        private void LoadDefs()
        {
            Defs.Clear();
            foreach (var c in H.S.Collections) Defs.Add(new CollDefRow { Short = c.Short, IdOrName = c.Id, Validation = c.Name + " [" + c.Id + "]" });
            string keep = _selected != null ? _selected.Id : null;
            CollectionsList.Clear();
            foreach (var c in H.S.Collections) CollectionsList.Add(c);
            _selected = CollectionsList.FirstOrDefault(c => c.Id == keep) ?? CollectionsList.FirstOrDefault();
            OnPropertyChanged("SelectedCollection");
        }

        /// <summary>Yeni boş tanım satırı ekler ve seçer; doldurduktan sonra "Doğrula ve Kaydet".</summary>
        private void NewDef()
        {
            TabIndex = 3;
            var r = new CollDefRow { Validation = "yeni — doldurup 'Doğrula ve Kaydet'e basın" };
            Defs.Add(r);
            SelectedDef = r;
        }

        /// <summary>
        /// Seçili tanımı siler. Yalnız bu uygulamadaki KISAYOL tanımı silinir; SCCM'deki koleksiyona ve üyelerine dokunulmaz.
        /// Kayıtlı bir tanımsa onaydan sonra hemen kaydedilir (SCCM bağlantısı gerekmez).
        /// </summary>
        private void DeleteDef()
        {
            var r = _selectedDef as CollDefRow;
            if (r == null) return;
            var saved = H.S.Collections.FirstOrDefault(c => string.Equals(c.Id, r.IdOrName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (saved == null) { Defs.Remove(r); SelectedDef = null; return; }   // henüz kaydedilmemiş satır
            if (!Ui.Confirm("'" + saved.Short + "' (" + saved.Name + " [" + saved.Id + "]) tanımı silinsin mi?\n\n" +
                            "Yalnız bu uygulamadaki tanım silinir; SCCM'deki koleksiyon ve üyeleri DEĞİŞMEZ.", "Koleksiyon tanımını sil")) return;
            H.S.Collections = H.S.Collections.Where(c => !ReferenceEquals(c, saved)).ToList();
            H.SaveSettings();
            H.Log(Module, "-", "Koleksiyon tanimi silindi", OpState.Ok, saved.Short + ": " + saved.Name + " [" + saved.Id + "]");
            // kaydedilmemiş diğer satırlar korunur
            var pending = Defs.Where(x => !ReferenceEquals(x, r) && !H.S.Collections.Any(c => string.Equals(c.Id, x.IdOrName.Trim(), StringComparison.OrdinalIgnoreCase))
                                          && (x.Short + x.IdOrName).Trim().Length > 0).ToList();
            LoadDefs();
            foreach (var p in pending) Defs.Add(p);
            SelectedDef = null;
            H.Status("Koleksiyon tanımı silindi: " + saved.Short);
        }

        private void SaveDefs()
        {
            if (!H.RequireConnection()) return;
            var rows = Defs.Where(r => (r.Short + r.IdOrName).Trim().Length > 0).ToList();
            var errs = new List<string>();
            int n = 0;
            foreach (var r in rows) { n++; if (r.IdOrName.Trim().Length == 0) errs.Add("Satır " + n + ": Collection ID veya ad girin."); }
            if (errs.Count > 0) { Ui.Warn(string.Join("\n", errs), "Doğrulama hatası - kaydedilmedi"); return; }
            var site = H.Site;
            var input = rows.Select(r => new[] { r.Short.Trim(), r.IdOrName.Trim() }).ToList();
            _validating = true;
            foreach (var r in rows) r.Validation = "doğrulanıyor...";
            H.Jobs.StartSingle("Koleksiyon tanımları doğrulama", Module, ct => input.Select(x => CollectionService.Validate(site, x[1])).ToList(), (res, err, c) =>
            {
                _validating = false;
                if (res == null) { Ui.Error("Doğrulama yapılamadı: " + err); return; }
                var list = new List<CollectionDef>();
                var msgs = new List<string>();
                var seen = NameMap.Set();
                for (int i = 0; i < rows.Count; i++)
                {
                    var v = res[i];
                    if (!v.Ok) { errs.Add("Satır " + (i + 1) + " (" + input[i][1] + "): " + v.Error); rows[i].Validation = "HATA: " + v.Error; continue; }
                    if (!seen.Add(v.Id)) { errs.Add("Satır " + (i + 1) + ": aynı koleksiyon iki kez (" + v.Id + ")."); continue; }
                    string sh = (input[i][0].Length > 0 ? input[i][0] : v.Name).Replace(';', ',');
                    rows[i].Short = sh; rows[i].IdOrName = v.Id; rows[i].Validation = v.Name + " [" + v.Id + "] - " + v.Members + " üye";
                    list.Add(new CollectionDef { Id = v.Id, Name = v.Name, Short = sh });
                    msgs.Add(sh + ": " + v.Name + " [" + v.Id + "], " + v.Members + " üye");
                }
                if (errs.Count > 0) { Ui.Warn(string.Join("\n", errs), "Doğrulama hatası - kaydedilmedi"); return; }
                H.S.Collections = list;
                H.SaveSettings();
                H.Log(Module, "-", "Koleksiyon listesi kaydedildi", OpState.Ok, string.Join(" || ", msgs));
                LoadDefs();
                Ui.Info("Doğrulandı ve kaydedildi:\n\n" + (msgs.Count > 0 ? string.Join("\n", msgs) : "(liste boş)"));
            });
        }

        // ---------- bilgi karti + bagli deployment'lar (salt okur) ----------

        private void LoadInfo()
        {
            var c = _selected;
            if (c == null || !H.Connected) return;
            var site = H.Site;
            InfoText = "Bilgi yükleniyor...";
            H.Jobs.StartSingle("Koleksiyon bilgisi: " + c.Short, Module, ct =>
            {
                var info = CollectionService.GetInfo(site, c.Id);
                List<DeploymentRef> deps = null;
                string derr = "";
                try { deps = CollectionService.GetDeployments(site, c.Id); } catch (Exception ex) { derr = ex.Message; }
                return Tuple.Create(info, deps, derr);
            }, (t, err, cancelled) =>
            {
                if (!ReferenceEquals(c, _selected)) return;
                if (t == null) { InfoText = "Bilgi alınamadı: " + err; return; }
                var i = t.Item1;
                InfoText = i.Error.Length > 0 ? "Bilgi alınamadı: " + i.Error :
                    i.Name + " [" + i.Id + "]\nÜye sayısı: " + i.MemberCount.ToString("N0", CultureInfo.CurrentCulture) +
                    "\nSon üyelik güncellemesi: " + Fmt(i.LastRefreshTime) + "\nSon üyelik değişikliği: " + Fmt(i.LastMemberChangeTime) +
                    "\nKoleksiyon son değiştirilme: " + Fmt(i.LastChangeTime) + "\nDurum: " + i.StatusText +
                    (i.Stale && !i.Updating ? "\n⚠ Koleksiyon son üyelik güncellemesinden sonra değiştirilmiş; üye listesi eski olabilir ('Üyeliği güncelle')." : "") +
                    "\nYenileme türü: " + i.RefreshTypeText + "\nSınırlayan koleksiyon: " + i.LimitToCollectionName;
                if (t.Item2 == null) DeploymentText = "Deployment bilgisi alınamadı: " + t.Item3;
                else if (t.Item2.Count == 0) DeploymentText = "Bağlı deployment yok.";
                else
                {
                    int req = t.Item2.Count(d => d.Required);
                    DeploymentText = t.Item2.Count + " deployment bağlı" + (req > 0 ? " (" + req + " ZORUNLU)" : "") + ":\n" + string.Join("\n", t.Item2.Select(d => "• " + d));
                }
            });
        }

        private static string Fmt(DateTime? d) { return d.HasValue ? d.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "-"; }

        // ---------- ekle / cikar ----------

        private void Change(bool add)
        {
            var t = GetTargets();
            if (t == null) return;
            HostOps.RunCollectionChange(add, _selected, t.Hosts, t.Source, Results, Module);
            var coll = _selected;
            RememberOp(add ? "Koleksiyona ekle" : "Koleksiyondan cikar", t.Hosts, hs => HostOps.RunCollectionChange(add, coll, hs, "tekrar - hata alan cihazlar", Results, Module), true);
        }

        /// <summary>Hedeflerin üyeliklerini oku: SMS Provider toplu sorgusu (kayıt + direct üyelikler), yazma YOK.</summary>
        private void ReadMembership()
        {
            if (!H.RequireConnection() || !EnsureIdle()) return;
            var t = GetTargets();
            if (t == null) return;
            var site = H.Site;
            var defs = H.S.Collections.ToList();
            var hosts = t.Hosts;
            Results.SetPending(hosts, new[] { "SCCM_Kayit", "Uye_Koleksiyonlar", "Boundary_Groups", "OS_Build" }, true);
            Track(H.Jobs.StartSingle("Hedeflerin üyelikleri (" + hosts.Count + " cihaz)", Module,
                ct => Tuple.Create(DeviceRepository.GetDeviceMap(site, hosts), CollectionService.GetDirectMap(site, defs.Select(d => d.Id))),
                (snap, err, c) =>
                {
                    if (snap != null) CheckApply.ApplySnapshot(Results, hosts, snap.Item1, snap.Item2, defs);
                    else CheckApply.ApplySnapshotError(Results, hosts, c ? Texts.Cancelled : err);
                }));
            RememberOp("Hedeflerin üyeliklerini oku", hosts, hs => ReadMembership(), false);
        }

        // ---------- yansima takibi (salt okur) ----------

        /// <summary>Ekleme/çıkarma sonrası SMS_FullCollectionMembership belirli aralıklarla toplu yoklanır: Yansıdı / Bekliyor / Zaman aşımı.</summary>
        public void StartReflection(CollectionDef coll, bool add, List<CollChangeItem> changed)
        {
            var site = H.Site;
            if (site == null || changed.Count == 0) return;
            foreach (var x in changed) Results.Set(x.Host, new Dictionary<string, string> { { "Yansima", "Bekliyor" } });
            var pending = changed.ToDictionary(x => x.Rid.Value, x => x.Host);
            int poll = H.S.ReflectionPollSec, maxMin = H.S.ReflectionMaxMin;
            H.Jobs.StartSingle("Yansıma takibi (" + coll.Short + ", " + changed.Count + " cihaz)", Module, ct =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (pending.Count > 0 && sw.Elapsed.TotalMinutes < maxMin)
                {
                    if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(poll))) break;
                    HashSet<uint> now;
                    try { now = CollectionService.GetFullMembership(site, coll.Id, pending.Keys.ToList()); } catch { continue; }
                    var done = pending.Where(kv => add ? now.Contains(kv.Key) : !now.Contains(kv.Key)).ToList();
                    foreach (var kv in done)
                    {
                        pending.Remove(kv.Key);
                        string host = kv.Value;
                        string secs = ((int)sw.Elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                        H.Sink.Post(() =>
                        {
                            Results.Set(host, new Dictionary<string, string> { { "Yansima", "Yansidi" } });
                            Results.AddDetail(host, "Uyelik yansimasi (" + coll.Short + "): " + secs + " sn sonra yansidi");
                        });
                    }
                }
                return pending.Values.ToList();
            }, (left, err, cancelled) =>
            {
                foreach (var h in left ?? pending.Values.ToList())
                    Results.Set(h, new Dictionary<string, string> { { "Yansima", cancelled ? "Iptal edildi" : "Zaman asimi" } });
            });
        }

        // ---------- uyeligi guncelle (konsoldaki "Update Membership") ----------

        public bool UpdatingMembership { get { return _updateJob != null && _updateJob.IsRunning; } }
        public string UpdateText { get { return _updateText; } private set { SetProperty(ref _updateText, value); } }

        /// <summary>
        /// SCCM'den üyeliği yeniden hesaplamasını ister, bitmesini bekler; bilgi kartını ve (açıksa) üye listesini kendiliğinden yeniler.
        /// Kurallara ve cihazlara dokunmaz; yalnız SCCM'nin üye listesini kurallarla eşitler.
        /// </summary>
        private void UpdateMembership()
        {
            var c = _selected;
            if (c == null || UpdatingMembership || !H.RequireConnection()) return;
            var site = H.Site;
            if (H.Main.DryRun)
            {
                UpdateText = "DRY-RUN açık: üyelik güncelleme isteği gönderilmedi.";
                H.Log(Module, "-", "Uyelik guncelle [" + c.Id + " " + c.Short + "] [DRY-RUN]", OpState.Warn, "istek gonderilmedi");
                return;
            }
            UpdateText = "Üyelik güncelleme istendi, SCCM'nin bitirmesi bekleniyor...";
            H.Log(Module, "-", "Uyelik guncelle [" + c.Id + " " + c.Short + "]", OpState.Ok, "istendi");
            int maxMin = Math.Max(1, H.S.ReflectionMaxMin);
            _updateJob = H.Jobs.StartSingle("Üyelik güncelleme: " + c.Short, Module, ct =>
            {
                bool done;
                var info = CollectionService.UpdateMembership(site, c.Id, TimeSpan.FromMinutes(maxMin), ct, out done);
                return Tuple.Create(info, done);
            }, (t, err, cancelled) =>
            {
                bool shown = ReferenceEquals(c, _selected);
                if (t == null)
                {
                    string why = cancelled ? "Bekleme iptal edildi (istek SCCM'ye gönderilmiş olabilir)." : "Üyelik güncellenemedi: " + err;
                    if (shown) UpdateText = why;
                    H.Log(Module, "-", "Uyelik guncelle [" + c.Id + " " + c.Short + "]", cancelled ? OpState.Warn : OpState.Fail, why);
                    if (!cancelled) Ui.Error(c.Short + ": " + why);
                    return;
                }
                string msg = t.Item2 ? "Üyelik güncellendi (" + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + ") · " + t.Item1.MemberCount.ToString("N0", CultureInfo.CurrentCulture) + " üye"
                                     : "İstek gönderildi; SCCM " + maxMin + " dk içinde bitirmedi. Biraz sonra 'Koleksiyon bilgisini yenile'ye basın.";
                H.Log(Module, "-", "Uyelik guncelle [" + c.Id + " " + c.Short + "]", t.Item2 ? OpState.Ok : OpState.Warn, msg);
                H.Status(c.Short + ": " + msg);
                if (!shown) return;
                UpdateText = msg;
                LoadInfo();
                if (_membersFor == c.Id) LoadMembers(false);
            });
            CommandManager.InvalidateRequerySuggested();
        }

        // ---------- uye listesi / karsilastirma ----------

        private const string RemovedText = "Direct kurali SILINMIS; SCCM uyeligi henuz guncellenmemis";

        /// <summary>Üye listesinin hangi ana ait olduğu ve kurallarla farkı.</summary>
        public string MembersNote { get { return _membersNote; } private set { SetProperty(ref _membersNote, value); } }
        /// <summary>true: liste kurallarla uyuşmuyor ya da koleksiyon sonradan değişmiş (uyarı rengi).</summary>
        public bool MembersOld { get { return _membersOld; } private set { SetProperty(ref _membersOld, value); } }

        private static string NoteOf(CollectionDef c, CollMemberList l)
        {
            var p = new List<string> { c.Short + ": " + l.Members.Count.ToString("N0", CultureInfo.CurrentCulture) + " üye · SCCM'nin son üyelik güncellemesi " + Fmt(l.Info.LastRefreshTime) };
            if (l.Info.Updating) p.Add("SCCM üyeliği şu an güncelliyor");
            if (l.Removed > 0) p.Add(l.Removed + " cihaz koleksiyondan ÇIKARILMIŞ (direct kuralı silinmiş) ama SCCM üyeliği güncellemediği için hâlâ üye görünüyor; tabloda işaretli");
            if (l.NotYetMembers.Count > 0)
                p.Add(l.NotYetMembers.Count + " cihazın direct kuralı var ama henüz üye değil (güncelleme bekliyor ya da sınırlayan koleksiyonda yok): " +
                      string.Join(", ", l.NotYetMembers.Take(10)) + (l.NotYetMembers.Count > 10 ? " ..." : ""));
            if (l.Info.Stale && l.Removed == 0 && l.NotYetMembers.Count == 0) p.Add("koleksiyon " + Fmt(l.Info.LastChangeTime) + " tarihinde değiştirilmiş; liste eski olabilir");
            if (l.RulesError.Length > 0) p.Add("kurallar okunamadı, karşılaştırılamadı: " + l.RulesError);
            return string.Join("\n", p);
        }

        private void LoadMembers() { LoadMembers(true); }

        private void LoadMembers(bool openTab)
        {
            var c = _selected;
            if (c == null || !H.RequireConnection()) return;
            var site = H.Site;
            MembersView.Clear();
            MembersNote = c.Short + ": üyeler okunuyor..."; MembersOld = false;
            H.Jobs.StartSingle("Koleksiyon üyeleri: " + c.Short, Module, ct => CollectionService.GetMemberList(site, c.Id), (list, err, cancelled) =>
            {
                if (list == null) { MembersNote = "Üyeler okunamadı."; Ui.Error("Koleksiyon üyeleri alınamadı: " + err); return; }
                _membersFor = c.Id;
                foreach (var m in list.Members)
                    MembersView.Set(m.Name, new Dictionary<string, string>
                    {
                        { "ResourceId", m.ResourceId.ToString(CultureInfo.InvariantCulture) }, { "Uyelik", m.IsDirect ? "Direct" : "Diger (Sorgu / Include)" }, { "Istemci", m.IsClient ? "Var" : "Yok" },
                        { "Kural", m.RuleRemoved ? RemovedText : m.IsDirect && list.RulesError.Length == 0 ? "Direct kurali var" : "" }
                    });
                MembersNote = NoteOf(c, list);
                MembersOld = list.OutOfDate;
                if (openTab) TabIndex = 1;
                H.Status(c.Short + ": " + list.Members.Count + " üye listelendi" + (list.Removed > 0 ? ", " + list.Removed + " tanesinin kuralı silinmiş (güncelleme bekliyor)" : "") + ".");
            });
        }

        private void Compare()
        {
            var c = _selected;
            if (c == null || !H.RequireConnection()) return;
            var targets = H.Targets.Valid.ToList();
            if (targets.Count == 0) { Ui.Warn("Karşılaştırma için Hedefler listesine cihaz girin."); return; }
            Action<CollMemberList> run = list =>
            {
                var members = list.Members;
                CompareView.Clear();
                var mem = NameMap.Set();
                var gone = NameMap.Set();   // çıkarılmış ama SCCM'de hâlâ üye görünen
                foreach (var m in members) { mem.Add(m.Name); if (m.RuleRemoved) gone.Add(m.Name); }
                var tset = NameMap.Set();
                foreach (var t in targets) tset.Add(HostName.Short(t));
                foreach (var t in targets)
                    CompareView.Set(t, new Dictionary<string, string> { { "Karsilastirma", gone.Contains(HostName.Short(t)) ? "Koleksiyondan cikarilmis; SCCM uyeligi henuz guncellenmemis" : mem.Contains(HostName.Short(t)) ? "Her ikisinde" : "Listede var, koleksiyonda yok" } });
                foreach (var m in members.Where(x => !tset.Contains(x.Name)))
                    CompareView.Set(m.Name, new Dictionary<string, string> { { "Karsilastirma", m.RuleRemoved ? "Listede yok; koleksiyondan cikarilmis, SCCM uyeligi henuz guncellenmemis" : "Koleksiyonda var, listede yok" } });
                TabIndex = 2;
                H.Status(c.Short + " karşılaştırıldı · SCCM'nin son üyelik güncellemesi " + Fmt(list.Info.LastRefreshTime) + (list.OutOfDate ? " (liste eski olabilir: 'Üyeliği güncelle')" : ""));
            };
            // her seferinde SCCM'den okunur: önceki listelemeden kalan üyeler kullanılırsa sonradan yapılan değişiklik görünmez
            var site = H.Site;
            H.Jobs.StartSingle("Karşılaştırma: " + c.Short, Module, ct => CollectionService.GetMemberList(site, c.Id), (list, err, cancelled) =>
            {
                if (list == null) { Ui.Error("Koleksiyon üyeleri alınamadı: " + err); return; }
                run(list);
            });
        }

        // ---------- son islemi geri al ----------

        /// <summary>Denetim kaydındaki son ekle/çıkar işleminde GERÇEKTEN değişen cihazlar için ters işlem önerir (tam onay + DRY-RUN akışıyla).</summary>
        private void Undo()
        {
            var entries = AuditLog.ReadFile(AuditLog.FileFor(DateTime.Now));
            int i = entries.FindIndex(e => e.Action.EndsWith(" OZET", StringComparison.Ordinal) &&
                (e.Action.StartsWith("Koleksiyona ekle [", StringComparison.Ordinal) || e.Action.StartsWith("Koleksiyondan cikar [", StringComparison.Ordinal)));
            if (i < 0) { Ui.Info("Bu ayın denetim kaydında geri alınacak bir koleksiyon işlemi bulunamadı."); return; }
            string act = entries[i].Action.Substring(0, entries[i].Action.Length - " OZET".Length);
            bool wasAdd = act.StartsWith("Koleksiyona ekle", StringComparison.Ordinal);
            var hosts = new List<string>();
            for (int k = i + 1; k < entries.Count; k++)
            {
                var en = entries[k];
                if (en.Action.StartsWith(act, StringComparison.Ordinal) && en.Action.EndsWith("BASLADI", StringComparison.Ordinal)) break;
                if (en.Action == act && (en.Text == "Eklendi" || en.Text == "Cikarildi") && HostName.IsValid(en.Host)) hosts.Add(en.Host);
            }
            hosts = HostName.Distinct(hosts);
            if (hosts.Count == 0) { Ui.Info("Son işlemde (" + act + ") gerçekten değişen cihaz yok; geri alınacak bir şey yok."); return; }
            var m = System.Text.RegularExpressions.Regex.Match(act, @"\[(\S+)");
            string id = m.Success ? m.Groups[1].Value : "";
            var coll = H.S.Collections.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (coll == null) { Ui.Warn("Son işlemin koleksiyonu (" + id + ") tanımlı koleksiyonlar arasında yok."); return; }
            if (!Ui.Confirm("Son işlem: " + act + " (" + entries[i].Time + ")\nDeğişen " + hosts.Count + " cihaz:\n" + HostName.Preview(hosts) +
                            "\n\nTers işlem (" + (wasAdd ? "koleksiyondan çıkar" : "koleksiyona ekle") + ") önerilsin mi? Sonraki adımda tam onay penceresi açılır.", "Son işlemi geri al")) return;
            HostOps.RunCollectionChange(!wasAdd, coll, hosts, "son işlemin geri alınması", Results, Module);
        }

        public override void OnActivated()
        {
            if (CollectionsList.Count != H.S.Collections.Count) LoadDefs();
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Koleksiyona ekle…", Screen = Title, Execute = () => Change(true) };
            yield return new PaletteCommand { Text = "Koleksiyondan çıkar…", Screen = Title, Execute = () => Change(false) };
            yield return new PaletteCommand { Text = "Koleksiyonun üyelerini listele (seçili koleksiyon)", Screen = Title, Execute = LoadMembers };
            yield return new PaletteCommand { Text = "Koleksiyon üyeliğini güncelle (Update Membership)", Screen = Title, Execute = UpdateMembership };
            yield return new PaletteCommand { Text = "Hedefleri koleksiyonla karşılaştır", Screen = Title, Execute = Compare };
            yield return new PaletteCommand { Text = "Son koleksiyon işlemini geri al", Screen = Title, Execute = Undo };
        }
    }
}
