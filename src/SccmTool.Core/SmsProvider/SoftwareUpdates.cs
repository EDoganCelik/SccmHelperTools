using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Threading;

namespace SccmTool.Core
{
    // =====================================================================
    //  SOFTWARE UPDATE GROUP / GÜNCELLEME KATALOĞU (SALT OKUR)
    //  indirme_islemi_yapicinator.ps1'deki listelemenin karşılığı: yalnız okur; SUG üyeliği değiştirmez, indirme yapmaz.
    // =====================================================================

    public sealed class SugRow
    {
        public uint CiId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public int Total { get; set; }
        public bool IsDeployed { get; set; }
        public DateTime? Modified { get; set; }
        public string DeployedText { get { return IsDeployed ? "Evet" : ""; } }
        public string ModifiedText { get { return Modified.HasValue ? Modified.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
        public override string ToString() { return Name; }
    }

    public sealed class SuRow
    {
        public uint CiId { get; set; }
        public string KB { get; set; }
        public string Title { get; set; }
        public int Required { get; set; }
        public bool Superseded { get; set; }
        public bool Expired { get; set; }
        public bool Deployed { get; set; }
        public bool Downloaded { get; set; }
        public string Company { get; set; }
        public string Category { get; set; }
        public DateTime? Posted { get; set; }
        public string Groups { get; set; }
        public int GroupCount { get; set; }
        /// <summary>Üye olduğu SUG'ların CI_ID'leri (üyelik paneli için).</summary>
        public HashSet<uint> GroupIds { get; set; }
        public SuRow() { GroupIds = new HashSet<uint>(); }

        public string PostedText { get { return Posted.HasValue ? Posted.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : ""; } }
        public string SupersededText { get { return Superseded ? "Evet" : "Hayır"; } }
        public string ExpiredText { get { return Expired ? "Evet" : "Hayır"; } }
        public string DeployedText { get { return Deployed ? "Evet" : "Hayır"; } }
        public string DownloadedText { get { return Downloaded ? "Evet" : "Hayır"; } }
        public string Kind { get { return Expired || Superseded ? "muted" : !Downloaded && Required > 0 ? "warn" : ""; } }
    }

    /// <summary>Software update Deployment Package'ı ve DP dağıtım durumu.</summary>
    public sealed class SuPackageRow
    {
        public string PackageId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string SourcePath { get; set; }
        public DateTime? SourceDate { get; set; }
        public DateTime? LastRefresh { get; set; }
        public int SourceVersion { get; set; }
        public DpContentRow Content { get; set; }

        public double SizeMb { get { return Content != null ? Content.SizeMb : 0; } }
        public int Targeted { get { return Content != null ? Content.Targeted : 0; } }
        public int Installed { get { return Content != null ? Content.Installed : 0; } }
        public int InProgress { get { return Content != null ? Content.InProgress : 0; } }
        public int Failed { get { return Content != null ? Content.Failed : 0; } }
        public int Unknown { get { return Content != null ? Content.Unknown : 0; } }
        public double Percent { get { return Content != null ? Content.Percent : 0; } }
        public string PercentText { get { return Content != null ? Content.PercentText : "-"; } }
        public string SourceDateText { get { return SourceDate.HasValue ? SourceDate.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
        public string LastRefreshText { get { return LastRefresh.HasValue ? LastRefresh.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
        public string Kind { get { return Content != null ? Content.Kind : ""; } }
    }

    /// <summary>Ekranın hatırlanan süzgeçleri (son çalıştırılan arama).</summary>
    [System.Runtime.Serialization.DataContract]
    public sealed class SuSettings
    {
        [System.Runtime.Serialization.DataMember(Order = 1)] public string CompanyText { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 2)] public int MinRequired { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 3)] public bool UseRequired { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 4)] public bool ExcludeSuperseded { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 5)] public bool ExcludeExpired { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 6)] public bool NoSugOnly { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 7)] public bool AllScope { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 8)] public string SearchText { get; set; }
        [System.Runtime.Serialization.DataMember(Order = 9)] public bool Initialized { get; set; }

        public void Normalize()
        {
            if (!Initialized) { UseRequired = true; ExcludeSuperseded = true; ExcludeExpired = true; MinRequired = 0; AllScope = true; Initialized = true; }
            if (CompanyText == null) CompanyText = "";
            if (SearchText == null) SearchText = "";
            if (MinRequired < 0) MinRequired = 0;
        }
    }

    /// <summary>Sorgu ölçütleri. SugId null: SUG'a bakmadan tüm güncellemeler (yapicinator'daki liste).</summary>
    public sealed class SuQuery
    {
        public uint? SugId;
        public string SugName = "";
        /// <summary>Required (NumMissing) &gt; MinRequired. 0: Required &gt; 0.</summary>
        public int MinRequired;
        /// <summary>false: Required süzgeci yok (ör. SUG üyelerinin hepsi).</summary>
        public bool UseRequired = true;
        public bool ExcludeSuperseded = true;
        public bool ExcludeExpired = true;
        /// <summary>
        /// Şirket(ler), virgül / noktalı virgülle birden fazla: "Microsoft, Adobe". Boş: tüm şirketler.
        /// Her ifade önce tam adla (büyük/küçük harf duyarsız), bulunamazsa ad içinde geçenlerle eşleşir ("adobe" -> "Adobe Systems, Inc.").
        /// </summary>
        public string Company = "";

        public List<string> CompanyTerms
        {
            get { return (Company ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        }
        public string Search = "";
        /// <summary>Yalnız SugId null iken: hiçbir SUG'a üye olmayanlar.</summary>
        public bool NoSugOnly;
    }

    public sealed class SuResult
    {
        public List<SuRow> Rows = new List<SuRow>();
        public List<string> Notes = new List<string>();
        public int ServerCount;
        /// <summary>Yazılan şirket ifadelerinin katalogda eşleştiği adlar.</summary>
        public List<string> MatchedCompanies = new List<string>();
    }

    public static class SoftwareUpdateCatalog
    {
        private const string Fields = "CI_ID, ArticleID, LocalizedDisplayName, DatePosted, IsSuperseded, IsExpired, IsDeployed, IsContentProvisioned, NumMissing, LocalizedCategoryInstanceNames";

        public static List<SugRow> LoadGroups(SmsSite site)
        {
            var list = new List<SugRow>();
            foreach (var o in site.Query("SELECT CI_ID, LocalizedDisplayName, LocalizedDescription, NumberOfUpdates, IsDeployed, DateLastModified FROM SMS_AuthorizationList"))
            {
                list.Add(new SugRow
                {
                    CiId = WmiExt.ToUInt(o.Prop("CI_ID")),
                    Name = o.Str("LocalizedDisplayName"),
                    Description = o.Str("LocalizedDescription"),
                    Total = WmiExt.ToInt(o.Prop("NumberOfUpdates")),
                    IsDeployed = WmiExt.ToBool(o.Prop("IsDeployed")),
                    Modified = WmiDate.Parse(o.Prop("DateLastModified"))
                });
            }
            return list.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Güncelleme kataloğundaki şirketler (SMS_UpdateCategoryInstance, CategoryTypeName = 'Company').</summary>
        public static List<string> LoadCompanies(SmsSite site)
        {
            return site.Query("SELECT LocalizedCategoryInstanceName FROM SMS_UpdateCategoryInstance WHERE CategoryTypeName = 'Company'")
                       .Select(o => o.Str("LocalizedCategoryInstanceName")).Where(n => n.Length > 0)
                       .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Güncellemelerin SUG üyelikleri: SMS_CIRelation (RelationType = 1, SUG -> güncelleme), yalnız verilen güncellemeler için
        /// ToCIID parçalarıyla sorgulanır (tüm ilişkileri çekmekten çok daha hafif).
        /// </summary>
        public static void FillMembership(SmsSite site, ManagementScope scope, IList<SuRow> rows, IList<SugRow> groups, CancellationToken ct)
        {
            var gname = groups.GroupBy(g => g.CiId).ToDictionary(g => g.Key, g => g.First().Name);
            var byId = rows.GroupBy(r => r.CiId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var r in rows) { r.GroupIds.Clear(); r.Groups = ""; r.GroupCount = 0; }
            foreach (var chunk in Wql.Chunk(byId.Keys.ToList(), 50))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var o in site.Query(scope, "SELECT FromCIID, ToCIID FROM SMS_CIRelation WHERE RelationType = 1 AND (" + Wql.OrClause(chunk, "ToCIID") + ")"))
                {
                    uint from = WmiExt.ToUInt(o.Prop("FromCIID"));
                    if (!gname.ContainsKey(from)) continue;
                    List<SuRow> l;
                    if (byId.TryGetValue(WmiExt.ToUInt(o.Prop("ToCIID")), out l)) foreach (var r in l) r.GroupIds.Add(from);
                }
            }
            foreach (var r in rows)
            {
                var names = r.GroupIds.Select(id => gname[id]).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
                r.Groups = string.Join(", ", names);
                r.GroupCount = names.Count;
            }
        }

        private static List<string> CategoryNames(ManagementBaseObject o)
        {
            return (o.Prop("LocalizedCategoryInstanceNames") as string[] ?? new string[0]).Where(n => !string.IsNullOrEmpty(n)).ToList();
        }

        private static SuRow MapRow(ManagementBaseObject o, ICollection<string> companies)
        {
            var names = CategoryNames(o);
            string comp = names.FirstOrDefault(companies.Contains) ?? "";
            string art = o.Str("ArticleID");
            return new SuRow
            {
                CiId = WmiExt.ToUInt(o.Prop("CI_ID")),
                KB = art.Length > 0 && art.All(char.IsDigit) ? "KB" + art : art,
                Title = o.Str("LocalizedDisplayName"),
                Required = WmiExt.ToInt(o.Prop("NumMissing")),
                Superseded = WmiExt.ToBool(o.Prop("IsSuperseded")),
                Expired = WmiExt.ToBool(o.Prop("IsExpired")),
                Deployed = WmiExt.ToBool(o.Prop("IsDeployed")),
                Downloaded = WmiExt.ToBool(o.Prop("IsContentProvisioned")),
                Company = comp,
                Category = string.Join("; ", names.Where(n => !string.Equals(n, comp, StringComparison.OrdinalIgnoreCase))),
                Posted = WmiDate.Parse(o.Prop("DatePosted")),
                Groups = ""
            };
        }

        // =====================================================================
        //  DEPLOYMENT PACKAGE'LAR (salt okur)
        // =====================================================================

        public static List<SuPackageRow> LoadPackages(SmsSite site, CancellationToken ct)
        {
            var scope = site.Scope();
            var list = site.Query(scope, "SELECT PackageID, Name, Description, PkgSourcePath, SourceDate, LastRefreshTime, SourceVersion FROM SMS_SoftwareUpdatesPackage")
                .Select(o => new SuPackageRow
                {
                    PackageId = o.Str("PackageID"),
                    Name = o.Str("Name"),
                    Description = o.Str("Description"),
                    SourcePath = o.Str("PkgSourcePath"),
                    SourceDate = WmiDate.Parse(o.Prop("SourceDate")),
                    LastRefresh = WmiDate.Parse(o.Prop("LastRefreshTime")),
                    SourceVersion = WmiExt.ToInt(o.Prop("SourceVersion"))
                }).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            ct.ThrowIfCancellationRequested();
            // DP dağıtım durumu: DP İzleme ile aynı kaynak (SMS_ObjectContentInfo + DP özetleri)
            var byId = list.Where(p => DpMonitorService.IsPackageId(p.PackageId)).ToDictionary(p => p.PackageId, StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in Wql.Chunk(byId.Keys.ToList(), 40))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    foreach (var c in DpMonitorService.GetContent(site, string.Join(",", chunk)))
                    {
                        SuPackageRow p;
                        if (!byId.TryGetValue(c.PackageId, out p)) continue;
                        p.Content = c;
                    }
                }
                catch (Exception) { }
            }
            return list;
        }

        /// <summary>Paketteki güncellemeler: SMS_PackageToContent (paket -> içerik) -> SMS_CIToContent (içerik -> CI) -> SMS_SoftwareUpdate.</summary>
        public static SuResult PackageUpdates(SmsSite site, string packageId, Action<string> progress, CancellationToken ct)
        {
            var res = new SuResult();
            if (!DpMonitorService.IsPackageId(packageId)) throw new ArgumentException("Geçersiz Paket ID: " + packageId);
            var scope = site.Scope();
            progress("İçerik listesi okunuyor...");
            var contentIds = site.Query(scope, "SELECT ContentID FROM SMS_PackageToContent WHERE PackageID = '" + Wql.Escape(packageId.ToUpperInvariant()) + "'")
                                 .Select(o => WmiExt.ToUInt(o.Prop("ContentID"))).Where(x => x != 0).Distinct().ToList();
            res.ServerCount = contentIds.Count;
            ct.ThrowIfCancellationRequested();
            var ciIds = new HashSet<uint>();
            foreach (var chunk in Wql.Chunk(contentIds, 50))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var o in site.Query(scope, "SELECT CI_ID FROM SMS_CIToContent WHERE " + Wql.OrClause(chunk, "ContentID")))
                    ciIds.Add(WmiExt.ToUInt(o.Prop("CI_ID")));
            }
            progress(contentIds.Count + " içerik · " + ciIds.Count + " güncelleme okunuyor...");
            var companies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var n in LoadCompanies(site)) companies.Add(n); } catch (Exception) { }
            foreach (var chunk in Wql.Chunk(ciIds.Where(x => x != 0).ToList(), 50))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var o in site.Query(scope, "SELECT " + Fields + " FROM SMS_SoftwareUpdate WHERE " + Wql.OrClause(chunk, "CI_ID")))
                    res.Rows.Add(MapRow(o, companies));
            }
            res.Rows = res.Rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            return res;
        }

        private static string Conditions(SuQuery q)
        {
            var c = new List<string>();
            if (q.UseRequired) c.Add("NumMissing > " + Math.Max(0, q.MinRequired).ToString(CultureInfo.InvariantCulture));
            if (q.ExcludeSuperseded) c.Add("IsSuperseded = 0");
            if (q.ExcludeExpired) c.Add("IsExpired = 0");
            return string.Join(" AND ", c);
        }

        public static SuResult Query(SmsSite site, SuQuery q, IList<SugRow> groups, Action<string> progress, CancellationToken ct)
        {
            var res = new SuResult();
            var scope = site.Scope();
            // katalogdaki şirketler (ad -> kategori ID'leri)
            var catalog = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var o in site.Query(scope, "SELECT CategoryInstanceID, LocalizedCategoryInstanceName FROM SMS_UpdateCategoryInstance WHERE CategoryTypeName = 'Company'"))
                {
                    string n = o.Str("LocalizedCategoryInstanceName");
                    if (n.Length == 0) continue;
                    List<int> l;
                    if (!catalog.TryGetValue(n, out l)) catalog[n] = l = new List<int>();
                    l.Add(WmiExt.ToInt(o.Prop("CategoryInstanceID")));
                }
            }
            catch (Exception ex) { res.Notes.Add("Şirket listesi okunamadı: " + ErrorText.Innermost(ex)); }
            var companies = new HashSet<string>(catalog.Keys, StringComparer.OrdinalIgnoreCase);

            // yazılan şirket ifadeleri -> katalogdaki adlar (önce tam ad, yoksa içinde geçen)
            var terms = q.CompanyTerms;
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in terms)
            {
                var hit = catalog.Keys.Where(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hit.Count == 0) hit = catalog.Keys.Where(k => k.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (hit.Count == 0) res.Notes.Add("'" + t + "' adında şirket katalogda yok");
                foreach (var h in hit) wanted.Add(h);
            }
            if (terms.Count > 0 && wanted.Count == 0) { res.Notes.Add("Yazılan şirketlerin hiçbiri katalogda yok; liste boş."); return res; }
            res.MatchedCompanies = wanted.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
            bool companyFilter = wanted.Count > 0;
            string cond = Conditions(q);
            List<ManagementObject> raw;

            if (q.SugId.HasValue)
            {
                // --- seçili SUG'un üyeleri ---
                progress("'" + q.SugName + "' üyeleri okunuyor...");
                var ids = new List<uint>();
                try
                {
                    ids = site.Query(scope, "SELECT ToCIID FROM SMS_CIRelation WHERE RelationType = 1 AND FromCIID = " + q.SugId.Value.ToString(CultureInfo.InvariantCulture))
                              .Select(o => WmiExt.ToUInt(o.Prop("ToCIID"))).Where(x => x != 0).Distinct().ToList();
                }
                catch (Exception ex) { res.Notes.Add("Üyelik ilişkisi okunamadı, SUG nesnesinden okunuyor: " + ErrorText.Innermost(ex)); }
                if (ids.Count == 0)
                {
                    try
                    {
                        var sug = new ManagementObject(scope, new ManagementPath("SMS_AuthorizationList.CI_ID=" + q.SugId.Value.ToString(CultureInfo.InvariantCulture)), null);
                        sug.Get();   // Updates tembel (lazy) alan
                        var arr = sug.Prop("Updates") as Array;
                        if (arr != null) ids = arr.Cast<object>().Select(x => Convert.ToUInt32(x, CultureInfo.InvariantCulture)).Where(x => x != 0).Distinct().ToList();
                    }
                    catch (Exception ex) { res.Notes.Add("SUG üyeleri okunamadı: " + ErrorText.Innermost(ex)); }
                }
                ct.ThrowIfCancellationRequested();
                progress(ids.Count + " üye · güncelleme bilgileri okunuyor...");
                raw = new List<ManagementObject>();
                foreach (var chunk in Wql.Chunk(ids, 50))
                {
                    ct.ThrowIfCancellationRequested();
                    raw.AddRange(site.Query(scope, "SELECT " + Fields + " FROM SMS_SoftwareUpdate WHERE (" + Wql.OrClause(chunk, "CI_ID") + ")" + (cond.Length > 0 ? " AND " + cond : "")));
                }
            }
            else
            {
                // --- tüm güncellemeler (SUG'a bakmadan); şirket süzgeci sunucuda (SMS_CIAllCategories alt sorgusu) ---
                string companyClause = "";
                var companyIds = wanted.SelectMany(w => catalog[w]).Where(x => x != 0).Distinct().ToList();
                if (companyFilter)
                {
                    companyClause = " AND SMS_SoftwareUpdate.CI_ID IN (SELECT SMS_CIAllCategories.CI_ID FROM SMS_CIAllCategories WHERE " +
                                    string.Join(" OR ", companyIds.Select(i => "SMS_CIAllCategories.CategoryInstanceID = " + i.ToString(CultureInfo.InvariantCulture))) + ")";
                }
                string baseSql = "SELECT " + Fields + " FROM SMS_SoftwareUpdate" + (cond.Length > 0 ? " WHERE " + cond : " WHERE CI_ID > 0");
                progress("Güncellemeler okunuyor (" + (cond.Length > 0 ? cond : "süzgeçsiz") + (companyFilter ? ", şirket = " + string.Join(" / ", res.MatchedCompanies) : "") + ")...");
                try { raw = site.Query(scope, baseSql + companyClause); }
                catch (ManagementException ex)
                {
                    if (companyClause.Length == 0) throw;
                    res.Notes.Add("Alt sorgu reddedildi (" + ex.Message.Trim() + "); şirket CI listesiyle devam edildi.");
                    var set = new HashSet<uint>();
                    foreach (var id in companyIds)
                        foreach (var o in site.Query(scope, "SELECT CI_ID FROM SMS_CIAllCategories WHERE CategoryInstanceID = " + id.ToString(CultureInfo.InvariantCulture)))
                            set.Add(WmiExt.ToUInt(o.Prop("CI_ID")));
                    raw = site.Query(scope, baseSql).Where(o => set.Contains(WmiExt.ToUInt(o.Prop("CI_ID")))).ToList();
                }
            }
            ct.ThrowIfCancellationRequested();
            res.ServerCount = raw.Count;

            string search = (q.Search ?? "").Trim();
            foreach (var o in raw)
            {
                var names = CategoryNames(o);
                // SUG modunda şirket süzgeci burada (sunucu tarafı alt sorgu yalnız tüm-liste modunda)
                if (q.SugId.HasValue && companyFilter && !names.Any(wanted.Contains)) continue;
                var row = MapRow(o, companies);
                row.Groups = q.SugId.HasValue ? q.SugName : "";
                if (search.Length > 0 && (row.KB + " " + row.Title + " " + row.Category).IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                res.Rows.Add(row);
            }

            // --- her iki modda: listelenen güncellemelerin TÜM SUG üyelikleri (yalnız bu güncellemeler için, parça parça) ---
            if (res.Rows.Count > 0 && groups != null && groups.Count > 0)
            {
                progress(res.Rows.Count + " güncelleme · SUG üyelikleri okunuyor...");
                try { FillMembership(site, scope, res.Rows, groups, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { res.Notes.Add("SUG üyelikleri okunamadı: " + ErrorText.Innermost(ex)); }
                if (q.NoSugOnly && !q.SugId.HasValue) res.Rows.RemoveAll(r => r.GroupCount > 0);
            }

            res.Rows = res.Rows.OrderByDescending(r => r.Required).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            return res;
        }
    }
}
