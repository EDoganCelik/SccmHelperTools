﻿using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>
    /// Sol menüde "Software Update" ekranı (SALT OKUR): (1) Software Update Group'lar ve üyeleri / Required güncellemeler,
    /// (2) Deployment Package'lar, DP dağıtım durumları ve içlerindeki güncellemeler.
    /// SUG üyeliği değiştirmez, indirme yapmaz; bu işlemler PowerShell betikleriyle yapılır.
    /// </summary>
    public sealed class SoftwareUpdatesViewModel : ScreenViewModel
    {
        public override string Title { get { return "Software Update"; } }
        public override string Glyph { get { return "\uE896"; } }

        public SugCatalogViewModel Catalog { get; private set; }
        public SuPackagesViewModel Packages { get; private set; }
        public ICommand RefreshCurrentCommand { get; private set; }

        private int _tab;
        public int TabIndex { get { return _tab; } set { if (SetProperty(ref _tab, value)) OnActivated(); } }

        public SoftwareUpdatesViewModel()
        {
            Catalog = new SugCatalogViewModel(Title);
            Packages = new SuPackagesViewModel(Title);
            RefreshCurrentCommand = new RelayCommand(() =>
            {
                if (_tab == 0) Catalog.SearchCommand.Execute(null);
                else Packages.LoadPackagesCommand.Execute(null);
            });
        }

        public override void OnActivated()
        {
            if (!H.Connected) return;
            if (_tab == 0 && Catalog.Groups.Count == 0 && !Catalog.IsBusy) Catalog.LoadGroupsThenSearch();
            if (_tab == 1 && Packages.Packages.Count == 0 && !Packages.IsBusy) Packages.LoadPackagesCommand.Execute(null);
        }
    }

    /// <summary>Ortak: güncelleme satırlarını kopyalama / Excel'e aktarma.</summary>
    internal static class SuRowsIo
    {
        public static readonly string[] Header = { "KB", "Başlık", "Required", "Superseded", "Expired", "Dağıtılmış", "İndirilmiş", "Şirket", "Kategori", "Yayın tarihi", "SUG'lar", "CI_ID" };

        private static string Cell(string v) { return CellSanitizer.Protect((v ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')); }

        public static string[] Cells(SuRow r)
        {
            return new[]
            {
                r.KB, r.Title, r.Required.ToString(CultureInfo.InvariantCulture), r.SupersededText, r.ExpiredText, r.DeployedText, r.DownloadedText,
                r.Company, r.Category, r.PostedText, r.Groups, r.CiId.ToString(CultureInfo.InvariantCulture)
            }.Select(Cell).ToArray();
        }

        public static List<SuRow> Picked(object p, ICollectionView view)
        {
            var sel = (p as IList ?? new ArrayList()).OfType<SuRow>().ToList();
            return sel.Count > 0 ? sel : view.Cast<SuRow>().ToList();
        }

        public static void CopyValues(IEnumerable<SuRow> rows, Func<SuRow, string> f, string what)
        {
            var vals = rows.Select(f).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            if (vals.Count == 0) { Ui.Info("Kopyalanacak değer yok."); return; }
            Ui.CopyText(string.Join("\r\n", vals));
            AppHost.Current.Status(vals.Count + " " + what + " panoya kopyalandı (satır başına bir değer).");
        }

        public static void CopyRows(List<SuRow> rows)
        {
            var lines = new List<string> { string.Join("\t", Header) };
            lines.AddRange(rows.Select(r => string.Join("\t", Cells(r))));
            Ui.CopyText(string.Join("\r\n", lines));
            AppHost.Current.Status(rows.Count + " satır panoya kopyalandı.");
        }

        public static void Export(List<SuRow> rows, string name, string sheet)
        {
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            try
            {
                string safe = new string((name ?? "").Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
                string path = Ui.SaveFile("Excel Dosyası (*.xlsx)|*.xlsx", safe + "_" + Ui.ExportStamp() + ".xlsx", DataDir.Path);
                if (path == null) return;
                XlsxWriter.Write(path, Header, rows.Select(Cells).ToList(), sheet);
                AppHost.Current.Status("Dışa aktarıldı: " + path);
                Ui.OpenLocalFile(path);
            }
            catch (Exception ex) { Ui.Error("Dışa aktarma hatası: " + ex.Message); }
        }
    }

    // =====================================================================
    //  (1) SOFTWARE UPDATE GROUP'LAR
    // =====================================================================

    public sealed class SugCatalogViewModel : ViewModelBase
    {
        private readonly string _module;
        private JobInfo _job;
        public bool IsBusy { get { return _job != null && _job.IsRunning; } }

        public ObservableCollection<SugRow> Groups { get; private set; }
        /// <summary>Sağ panel: TÜM SUG'lar; seçili güncellemelerin üyeliğine göre salt okunur üç durumlu kutu.</summary>
        public ObservableCollection<SugMemberRow> Members { get; private set; }
        public ICollectionView MembersView { get; private set; }
        public ICommand ListGroupMembersCommand { get; private set; }
        public ObservableCollection<SuRow> Rows { get; private set; }
        public ICollectionView RowsView { get; private set; }

        public ICommand LoadGroupsCommand { get; private set; }
        public ICommand SearchCommand { get; private set; }
        public ICommand CopyKbCommand { get; private set; }
        public ICommand CopyCiCommand { get; private set; }
        public ICommand CopyRowsCommand { get; private set; }
        public ICommand ExportCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        private SuSettings S { get { return H.S.Su; } }

        public SugCatalogViewModel(string module)
        {
            _module = module;
            Groups = new ObservableCollection<SugRow>();
            Members = new ObservableCollection<SugMemberRow>();
            MembersView = CollectionViewSource.GetDefaultView(Members);
            MembersView.Filter = o => MemberFilter(o as SugMemberRow);
            Rows = new ObservableCollection<SuRow>();
            RowsView = CollectionViewSource.GetDefaultView(Rows);
            RowsView.Filter = o => RowFilter(o as SuRow);

            // son çalıştırılan aramanın süzgeçleri
            _company = S.CompanyText;
            _minReq = S.MinRequired.ToString(CultureInfo.InvariantCulture);
            _useRequired = S.UseRequired;
            _exSup = S.ExcludeSuperseded;
            _exExp = S.ExcludeExpired;
            _noSug = S.NoSugOnly;
            _allScope = S.AllScope;
            _search = S.SearchText;

            Func<bool> idle = () => !IsBusy && H.Connected;
            LoadGroupsCommand = new RelayCommand(() => LoadGroups(false), idle);
            ListGroupMembersCommand = new RelayCommand(p =>
            {
                var m = p as SugMemberRow ?? _selMember;
                if (m == null) return;
                _selGroup = m.Group;
                AllScope = false;
                Search();
            }, p => idle() && (p is SugMemberRow || _selMember != null));
            SearchCommand = new RelayCommand(Search, idle);
            CopyKbCommand = new RelayCommand(p => SuRowsIo.CopyValues(SuRowsIo.Picked(p, RowsView), r => r.KB, "KB"), p => Rows.Count > 0);
            CopyCiCommand = new RelayCommand(p => SuRowsIo.CopyValues(SuRowsIo.Picked(p, RowsView), r => r.CiId.ToString(CultureInfo.InvariantCulture), "CI_ID"), p => Rows.Count > 0);
            CopyRowsCommand = new RelayCommand(p => SuRowsIo.CopyRows(SuRowsIo.Picked(p, RowsView)), p => Rows.Count > 0);
            ExportCommand = new RelayCommand(() => SuRowsIo.Export(RowsView.Cast<SuRow>().ToList(), _allScope || _selGroup == null ? "Guncellemeler" : "SUG_" + _selGroup.Name, "Güncellemeler"),
                                             () => Rows.Count > 0);
            CancelCommand = new RelayCommand(() => { if (_job != null) _job.Cancel(); }, () => IsBusy);
            H.SiteChanged += (s, e) => Reset();
        }

        private void Reset()
        {
            Groups.Clear();
            Rows.Clear();
            Members.Clear();
            _selected = new List<SuRow>();
            _selGroup = null;
            OnPropertyChanged("SelectedGroup");
            Info = "SUG listesi için 'SUG'ları getir'.";
            RaiseCounts();
        }

        private void Track(JobInfo j)
        {
            _job = j;
            OnPropertyChanged("IsBusy");
            CommandManager.InvalidateRequerySuggested();
            if (j != null) j.Finished += (s, e) => System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                OnPropertyChanged("IsBusy");
                CommandManager.InvalidateRequerySuggested();
            }));
        }

        private string _info = "Bir SUG seçin ya da kapsamı 'Tüm güncellemeler' yapıp 'Ara'ya basın. Bu ekran yalnız okur.";
        public string Info { get { return _info; } private set { SetProperty(ref _info, value); } }

        // ---------- süzgeçler (Ara ile uygulanır; son çalıştırılan ayarlarda saklanır) ----------

        private bool _useRequired;
        public bool UseRequired { get { return _useRequired; } set { if (SetProperty(ref _useRequired, value)) AutoSearch(); } }

        private string _minReq;
        public string MinRequiredText { get { return _minReq; } set { SetProperty(ref _minReq, (value ?? "").Trim()); } }

        private bool _exSup;
        public bool ExcludeSuperseded { get { return _exSup; } set { if (SetProperty(ref _exSup, value)) AutoSearch(); } }

        private bool _exExp;
        public bool ExcludeExpired { get { return _exExp; } set { if (SetProperty(ref _exExp, value)) AutoSearch(); } }

        private string _company;
        /// <summary>Şirket(ler): virgülle birden fazla ("Microsoft, Adobe"); boş: tümü. Tam ad ya da adın bir parçası.</summary>
        public string CompanyText { get { return _company; } set { SetProperty(ref _company, value ?? ""); } }

        private bool _noSug;
        public bool NoSugOnly { get { return _noSug; } set { SetProperty(ref _noSug, value); } }

        private bool _allScope;
        /// <summary>true: SUG'a bakmadan tüm güncellemeler; false: seçili SUG'un üyeleri.</summary>
        public bool AllScope { get { return _allScope; } set { if (SetProperty(ref _allScope, value)) OnPropertyChanged("SugScope"); } }
        public bool SugScope { get { return !_allScope; } set { AllScope = !value; } }

        /// <summary>SUG kapsamında kutu işaretleri değişince liste kendiliğinden yenilenir (tek SUG, hafif). Tüm güncellemelerde 'Ara' gerekir.</summary>
        private void AutoSearch()
        {
            if (!_allScope && _selGroup != null && !IsBusy && H.Connected) Search();
        }

        // ---------- yerel süzgeçler (sorgu yapmaz) ----------

        private string _groupFilter = "";
        public string GroupFilterText { get { return _groupFilter; } set { if (SetProperty(ref _groupFilter, value ?? "")) MembersView.Refresh(); } }

        private bool _onlyMember;
        /// <summary>Yalnız seçili güncellemelerden en az birinin üye olduğu SUG'lar.</summary>
        public bool OnlyMemberGroups { get { return _onlyMember; } set { if (SetProperty(ref _onlyMember, value)) MembersView.Refresh(); } }

        private bool MemberFilter(SugMemberRow m)
        {
            if (m == null) return false;
            if (_onlyMember && m.State == false) return false;
            string f = _groupFilter.Trim();
            return f.Length == 0 || (m.Name ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        // ---------- seçili güncellemelerin üyelikleri (PowerShell'deki "Edit Membership" görünümü; SALT OKUR) ----------

        private List<SuRow> _selected = new List<SuRow>();

        /// <summary>Görünüm, güncelleme tablosunda seçim değişince çağırır.</summary>
        public void SetSelection(IList<SuRow> rows)
        {
            _selected = (rows ?? new List<SuRow>()).ToList();
            RefreshMembership();
        }

        private void RebuildMembers()
        {
            Members.Clear();
            foreach (var g in Groups) Members.Add(new SugMemberRow { Group = g });
            RefreshMembership();
        }

        private void RefreshMembership()
        {
            int n = _selected.Count;
            foreach (var m in Members)
            {
                int c = n == 0 ? 0 : _selected.Count(r => r.GroupIds.Contains(m.Group.CiId));
                m.Set(n == 0 || c == 0 ? (bool?)false : c == n ? (bool?)true : null, n == 0 ? "" : c + " / " + n);
            }
            MembersView.Refresh();
            MembershipInfo = n == 0
                ? "Üyelikleri görmek için soldaki tablodan bir ya da birden fazla güncelleme seçin."
                : n + " güncelleme seçili · " + Members.Count(m => m.State == true) + " SUG'da hepsi, " + Members.Count(m => m.State == null) + " SUG'da bir kısmı üye" +
                  (n == 1 && _selected[0].GroupCount == 0 ? " · bu güncelleme hiçbir SUG'da yok" : "");
        }

        private string _memInfo = "Üyelikleri görmek için soldaki tablodan bir ya da birden fazla güncelleme seçin.";
        public string MembershipInfo { get { return _memInfo; } private set { SetProperty(ref _memInfo, value); } }

        private SugMemberRow _selMember;
        /// <summary>Sağ paneldeki seçili SUG ("Seçili SUG" kapsamı ve çift tıklama bununla çalışır).</summary>
        public SugMemberRow SelectedMember
        {
            get { return _selMember; }
            set { if (SetProperty(ref _selMember, value)) { if (value != null) _selGroup = value.Group; CommandManager.InvalidateRequerySuggested(); } }
        }

        private string _search;
        /// <summary>KB / başlık / kategori / SUG adında arar; sonuçlar üzerinde anında süzer.</summary>
        public string SearchText { get { return _search; } set { if (SetProperty(ref _search, value ?? "")) { RowsView.Refresh(); RaiseCounts(); } } }

        private bool RowFilter(SuRow r)
        {
            if (r == null) return false;
            string f = (_search ?? "").Trim();
            return f.Length == 0 || (r.KB + " " + r.Title + " " + r.Category + " " + r.Groups).IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        // ---------- SUG listesi ----------

        private SugRow _selGroup;
        public SugRow SelectedGroup { get { return _selGroup; } }

        /// <summary>Ekran ilk açıldığında: SUG'ları oku, sonra son aramayı (kapsam 'Tüm güncellemeler' ise) çalıştır.</summary>
        public void LoadGroupsThenSearch() { LoadGroups(true); }

        private void LoadGroups(bool thenSearch)
        {
            var site = H.Site;
            if (site == null) return;
            uint keep = _selGroup != null ? _selGroup.CiId : 0;
            Info = "Software Update Group'lar okunuyor...";
            Track(H.Jobs.StartSingle("SUG listesi", _module, ct => SoftwareUpdateCatalog.LoadGroups(site), (res, err, cancelled) =>
            {
                if (res == null) { Info = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                Groups.Clear();
                foreach (var g in res) Groups.Add(g);
                _selGroup = keep != 0 ? Groups.FirstOrDefault(x => x.CiId == keep) : null;
                OnPropertyChanged("SelectedGroup");
                RebuildMembers();
                _selMember = _selGroup != null ? Members.FirstOrDefault(m => m.Group.CiId == _selGroup.CiId) : null;
                OnPropertyChanged("SelectedMember");
                Info = res.Count + " Software Update Group · " + res.Count(x => x.IsDeployed) + " tanesi dağıtılmış. " +
                       "Kapsamı seçip 'Ara'ya basın; sağdaki bir SUG'a çift tıklamak o SUG'un üyelerini listeler.";
                if (thenSearch && _allScope) System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(Search), System.Windows.Threading.DispatcherPriority.Background);
            }));
        }

        // ---------- arama ----------

        private void Search()
        {
            var site = H.Site;
            if (site == null) return;
            int min;
            if (!int.TryParse(_minReq, NumberStyles.Integer, CultureInfo.InvariantCulture, out min) || min < 0) { Ui.Warn("Required alt sınırı 0 ya da pozitif bir sayı olmalı."); return; }
            if (!_allScope && _selGroup == null) { Info = "Sağdaki listeden bir SUG seçin (ya da çift tıklayın) veya kapsamı 'Tüm güncellemeler' yapın."; return; }

            // son çalıştırılan arama saklanır (uygulama açılınca kutular bununla gelir)
            S.CompanyText = _company.Trim();
            S.MinRequired = min;
            S.UseRequired = _useRequired;
            S.ExcludeSuperseded = _exSup;
            S.ExcludeExpired = _exExp;
            S.NoSugOnly = _noSug;
            S.AllScope = _allScope;
            S.SearchText = _search ?? "";
            H.SaveSettings();

            var q = new SuQuery
            {
                SugId = _allScope ? (uint?)null : _selGroup.CiId,
                SugName = _allScope ? "" : _selGroup.Name,
                UseRequired = _useRequired,
                MinRequired = min,
                ExcludeSuperseded = _exSup,
                ExcludeExpired = _exExp,
                Company = _company.Trim(),
                NoSugOnly = _allScope && _noSug
            };
            var groups = Groups.ToList();
            string what = q.SugId.HasValue ? "'" + q.SugName + "'" : "Tüm güncellemeler";
            string filt = Filters(q);
            Info = what + " okunuyor · " + filt + "...";
            var sel = _selGroup;
            Track(H.Jobs.StartSingle("Software Update: " + (q.SugId.HasValue ? q.SugName : "tümü"), _module,
                ct => SoftwareUpdateCatalog.Query(site, q, groups, msg => H.Sink.Post(() => Info = what + " · " + msg), ct), (res, err, cancelled) =>
            {
                if (res == null) { Info = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                if (q.SugId.HasValue && (_allScope || _selGroup == null || _selGroup.CiId != q.SugId.Value)) return;   // bu arada başka seçim yapıldı
                Rows.Clear();
                foreach (var r in res.Rows) Rows.Add(r);
                SetSelection(new List<SuRow>());
                RaiseCounts();
                if (res.MatchedCompanies.Count > 0) filt = filt.Replace("Şirket = " + q.Company, "Şirket = " + string.Join(" / ", res.MatchedCompanies));
                string head = q.SugId.HasValue
                    ? "'" + q.SugName + "' (" + (sel != null ? sel.Total + " üye" : "") + (sel != null && sel.IsDeployed ? ", dağıtılmış" : "") + ")"
                    : "Tüm güncellemeler" + (q.NoSugOnly ? " (hiçbir SUG'a üye olmayanlar)" : "");
                Info = head + " · " + filt + " · " + res.Rows.Count + " güncelleme · okundu " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) +
                       (res.Notes.Count > 0 ? " · UYARI: " + string.Join(" | ", res.Notes) : "");
            }));
        }

        private static string Filters(SuQuery q)
        {
            var l = new List<string>();
            if (q.UseRequired) l.Add("Required > " + q.MinRequired);
            if (q.ExcludeSuperseded) l.Add("Superseded = Hayır");
            if (q.ExcludeExpired) l.Add("Expired = Hayır");
            if (q.Company.Length > 0) l.Add("Şirket = " + q.Company);
            return l.Count == 0 ? "süzgeçsiz" : string.Join(", ", l);
        }

        public string Counts
        {
            get
            {
                if (Rows.Count == 0) return "";
                var v = RowsView.Cast<SuRow>().ToList();
                return v.Count + (v.Count != Rows.Count ? " / " + Rows.Count : "") + " güncelleme · toplam Required " + v.Sum(r => (long)r.Required).ToString("N0", CultureInfo.CurrentCulture) +
                       " · indirilmemiş " + v.Count(r => !r.Downloaded) + " · dağıtılmamış " + v.Count(r => !r.Deployed) +
                       " · superseded " + v.Count(r => r.Superseded) + " · expired " + v.Count(r => r.Expired);
            }
        }

        private void RaiseCounts()
        {
            OnPropertyChanged("Counts");
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Üyelik panelindeki satır: SUG + seçili güncellemelere göre üç durumlu (salt okunur) üyelik.</summary>
    public sealed class SugMemberRow : ObservableObject
    {
        public SugRow Group { get; set; }
        public string Name { get { return Group.Name; } }
        public int Total { get { return Group.Total; } }
        public string DeployedText { get { return Group.DeployedText; } }

        private bool? _state = false;
        /// <summary>true: seçili güncellemelerin hepsi üye; null: bir kısmı; false: hiçbiri.</summary>
        public bool? State { get { return _state; } }
        private string _count = "";
        public string CountText { get { return _count; } }
        public string Kind { get { return _state == true ? "ok" : _state == null ? "warn" : ""; } }
        /// <summary>Sıralama: önce tam üye, sonra kısmi, sonra diğerleri.</summary>
        public int Order { get { return _state == true ? 0 : _state == null ? 1 : 2; } }

        public void Set(bool? state, string count)
        {
            bool changed = _state != state || _count != count;
            _state = state;
            _count = count;
            if (!changed) return;
            OnPropertyChanged("State");
            OnPropertyChanged("CountText");
            OnPropertyChanged("Kind");
            OnPropertyChanged("Order");
        }
    }

    // =====================================================================
    //  (2) DEPLOYMENT PACKAGE'LAR
    // =====================================================================

    public sealed class SuPackagesViewModel : ViewModelBase
    {
        private readonly string _module;
        private JobInfo _job;
        public bool IsBusy { get { return _job != null && _job.IsRunning; } }

        public ObservableCollection<SuPackageRow> Packages { get; private set; }
        public ICollectionView PackagesView { get; private set; }
        public ObservableCollection<SuRow> Rows { get; private set; }
        public ICollectionView RowsView { get; private set; }

        public ICommand LoadPackagesCommand { get; private set; }
        public ICommand LoadUpdatesCommand { get; private set; }
        public ICommand CopyKbCommand { get; private set; }
        public ICommand CopyCiCommand { get; private set; }
        public ICommand CopyRowsCommand { get; private set; }
        public ICommand ExportCommand { get; private set; }
        public ICommand ExportPackagesCommand { get; private set; }

        public SuPackagesViewModel(string module)
        {
            _module = module;
            Packages = new ObservableCollection<SuPackageRow>();
            PackagesView = CollectionViewSource.GetDefaultView(Packages);
            PackagesView.Filter = o => PackageFilter(o as SuPackageRow);
            Rows = new ObservableCollection<SuRow>();
            RowsView = CollectionViewSource.GetDefaultView(Rows);
            RowsView.Filter = o => RowFilter(o as SuRow);

            Func<bool> idle = () => !IsBusy && H.Connected;
            LoadPackagesCommand = new RelayCommand(LoadPackages, idle);
            LoadUpdatesCommand = new RelayCommand(LoadUpdates, () => idle() && _sel != null);
            CopyKbCommand = new RelayCommand(p => SuRowsIo.CopyValues(SuRowsIo.Picked(p, RowsView), r => r.KB, "KB"), p => Rows.Count > 0);
            CopyCiCommand = new RelayCommand(p => SuRowsIo.CopyValues(SuRowsIo.Picked(p, RowsView), r => r.CiId.ToString(CultureInfo.InvariantCulture), "CI_ID"), p => Rows.Count > 0);
            CopyRowsCommand = new RelayCommand(p => SuRowsIo.CopyRows(SuRowsIo.Picked(p, RowsView)), p => Rows.Count > 0);
            ExportCommand = new RelayCommand(() => SuRowsIo.Export(RowsView.Cast<SuRow>().ToList(), "Paket_" + (_sel != null ? _sel.PackageId : ""), "Paket içeriği"), () => Rows.Count > 0);
            ExportPackagesCommand = new RelayCommand(ExportPackages, () => Packages.Count > 0);
            H.SiteChanged += (s, e) => { Packages.Clear(); Rows.Clear(); _sel = null; OnPropertyChanged("SelectedPackage"); Info = ""; UpdatesInfo = ""; RaiseCounts(); };
        }

        private void Track(JobInfo j)
        {
            _job = j;
            OnPropertyChanged("IsBusy");
            CommandManager.InvalidateRequerySuggested();
            if (j != null) j.Finished += (s, e) => System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                OnPropertyChanged("IsBusy");
                CommandManager.InvalidateRequerySuggested();
            }));
        }

        private string _info = "";
        public string Info { get { return _info; } private set { SetProperty(ref _info, value); } }

        private string _updInfo = "";
        public string UpdatesInfo { get { return _updInfo; } private set { SetProperty(ref _updInfo, value); } }

        private string _pkgFilter = "";
        public string PackageFilterText { get { return _pkgFilter; } set { if (SetProperty(ref _pkgFilter, value ?? "")) PackagesView.Refresh(); } }

        private bool PackageFilter(SuPackageRow p)
        {
            if (p == null) return false;
            string f = _pkgFilter.Trim();
            return f.Length == 0 || (p.Name + " " + p.PackageId + " " + p.SourcePath).IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private string _search = "";
        public string SearchText { get { return _search; } set { if (SetProperty(ref _search, value ?? "")) { RowsView.Refresh(); RaiseCounts(); } } }

        private bool _onlyStale;
        /// <summary>Temizlik için: yalnız superseded ya da expired olanlar.</summary>
        public bool OnlyStale { get { return _onlyStale; } set { if (SetProperty(ref _onlyStale, value)) { RowsView.Refresh(); RaiseCounts(); } } }

        private bool RowFilter(SuRow r)
        {
            if (r == null) return false;
            if (_onlyStale && !r.Superseded && !r.Expired) return false;
            string f = _search.Trim();
            return f.Length == 0 || (r.KB + " " + r.Title + " " + r.Category + " " + r.Company).IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private SuPackageRow _sel;
        public SuPackageRow SelectedPackage
        {
            get { return _sel; }
            set
            {
                if (!SetProperty(ref _sel, value)) return;
                Rows.Clear();
                RaiseCounts();
                UpdatesInfo = "";
                if (value == null) return;
                if (!IsBusy) LoadUpdates();
                else UpdatesInfo = value.Name + ": 'İçeriği getir' ile okuyun (başka bir okuma sürüyor).";
            }
        }

        private void LoadPackages()
        {
            var site = H.Site;
            if (site == null) return;
            string keep = _sel != null ? _sel.PackageId : null;
            Info = "Deployment Package'lar ve DP dağıtım durumları okunuyor...";
            Track(H.Jobs.StartSingle("Deployment Package'lar", _module, ct => SoftwareUpdateCatalog.LoadPackages(site, ct), (list, err, cancelled) =>
            {
                if (list == null) { Info = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                Packages.Clear();
                foreach (var p in list) Packages.Add(p);
                _sel = keep != null ? Packages.FirstOrDefault(p => string.Equals(p.PackageId, keep, StringComparison.OrdinalIgnoreCase)) : null;
                OnPropertyChanged("SelectedPackage");
                int t = list.Sum(p => p.Targeted), ok = list.Sum(p => p.Installed);
                Info = list.Count + " Deployment Package · DP'lerde: başarılı " + ok + " / " + t + " · hata " + list.Sum(p => p.Failed) + " · devam " + list.Sum(p => p.InProgress) +
                       " · okundu " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ". İçindeki güncellemeler için bir pakete tıklayın.";
            }));
        }

        private void LoadUpdates()
        {
            var site = H.Site;
            var p = _sel;
            if (site == null || p == null) return;
            UpdatesInfo = p.Name + " · okunuyor...";
            Track(H.Jobs.StartSingle("Paket içeriği: " + p.Name, _module,
                ct => SoftwareUpdateCatalog.PackageUpdates(site, p.PackageId, msg => H.Sink.Post(() => UpdatesInfo = p.Name + " · " + msg), ct), (res, err, cancelled) =>
            {
                if (!ReferenceEquals(p, _sel)) return;
                if (res == null) { UpdatesInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                Rows.Clear();
                foreach (var r in res.Rows) Rows.Add(r);
                RaiseCounts();
                UpdatesInfo = p.Name + " (" + p.PackageId + ") · " + res.ServerCount + " içerik dosyası · " + res.Rows.Count + " güncelleme · okundu " +
                              DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }));
        }

        public string Counts
        {
            get
            {
                if (Rows.Count == 0) return "";
                var v = RowsView.Cast<SuRow>().ToList();
                return v.Count + (v.Count != Rows.Count ? " / " + Rows.Count : "") + " güncelleme · superseded " + v.Count(r => r.Superseded) + " · expired " + v.Count(r => r.Expired) +
                       " · hiçbir yerde dağıtılmamış " + v.Count(r => !r.Deployed) + " · toplam Required " + v.Sum(r => (long)r.Required).ToString("N0", CultureInfo.CurrentCulture);
            }
        }

        private void RaiseCounts()
        {
            OnPropertyChanged("Counts");
            CommandManager.InvalidateRequerySuggested();
        }

        private void ExportPackages()
        {
            var rows = PackagesView.Cast<SuPackageRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            Func<string, string> c = v => CellSanitizer.Protect((v ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
            var header = new[] { "Paket ID", "Ad", "Kaynak yolu", "Boyut (MB)", "Hedef DP", "Başarılı", "Devam", "Hata", "Bilinmiyor", "Tamamlanma %", "Kaynak tarihi", "Son güncelleme", "Açıklama" };
            var data = rows.Select(p => new[]
            {
                p.PackageId, p.Name, p.SourcePath, p.SizeMb.ToString("0.0", CultureInfo.InvariantCulture), p.Targeted.ToString(CultureInfo.InvariantCulture),
                p.Installed.ToString(CultureInfo.InvariantCulture), p.InProgress.ToString(CultureInfo.InvariantCulture), p.Failed.ToString(CultureInfo.InvariantCulture),
                p.Unknown.ToString(CultureInfo.InvariantCulture), p.Percent.ToString("0.0", CultureInfo.InvariantCulture), p.SourceDateText, p.LastRefreshText, p.Description
            }.Select(c).ToArray()).ToList();
            try
            {
                string path = Ui.SaveFile("Excel Dosyası (*.xlsx)|*.xlsx", "Deployment_Packagelar_" + Ui.ExportStamp() + ".xlsx", DataDir.Path);
                if (path == null) return;
                XlsxWriter.Write(path, header, data, "Deployment Package'lar");
                H.Status("Dışa aktarıldı: " + path);
                Ui.OpenLocalFile(path);
            }
            catch (Exception ex) { Ui.Error("Dışa aktarma hatası: " + ex.Message); }
        }
    }
}
