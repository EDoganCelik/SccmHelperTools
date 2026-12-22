using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace SccmTool.Core
{
    /// <summary>Software Update Group (SMS_AuthorizationList).</summary>
    public sealed class SugInfo
    {
        public uint CiId;
        public string Name = "";
        public int Updates;
        /// <summary>state.json'daki son kayıt (★).</summary>
        public bool Star;
        public override string ToString() { return (Star ? "★ " : "") + Name + "  (CI_ID " + CiId.ToString(CultureInfo.InvariantCulture) + ", " + Updates + " güncelleme)"; }
    }

    /// <summary>SMS_UpdateGroupAssignment özeti. Alan adları DeployControl.ps1 cache dosyasıyla aynıdır (iki araç aynı cache'i okur).</summary>
    [DataContract]
    public sealed class SugAssignment
    {
        [DataMember(Order = 1)] public string AssignmentID { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public string SugCiId { get; set; }
        [DataMember(Order = 4)] public string SugName { get; set; }
        [DataMember(Order = 5)] public string Created { get; set; }
        [DataMember(Order = 6)] public string Start { get; set; }
        [DataMember(Order = 7)] public string Deadline { get; set; }
        [DataMember(Order = 8)] public string Type { get; set; }
        [DataMember(Order = 9)] public bool Enabled { get; set; }
        [DataMember(Order = 10)] public bool NotifyUser { get; set; }
        [DataMember(Order = 11)] public bool UserUI { get; set; }
        [DataMember(Order = 12)] public int SuppressReboot { get; set; }
        [DataMember(Order = 13)] public bool OverrideSW { get; set; }
        [DataMember(Order = 14)] public bool RebootOutside { get; set; }
        [DataMember(Order = 15)] public bool Wol { get; set; }
        [DataMember(Order = 16)] public long DpLocality { get; set; }
        /// <summary>Deployment'a bağlı güncelleme sayısı (AssignedCIs). -1: bilinmiyor (eski cache kaydı / sağlayıcı alanı vermedi).</summary>
        public int UpdateCount { get; set; }
        /// <summary>
        /// AssignedCIs'te güncellemeler yerine SUG'ın kendi CI_ID'si var: istemciye içinde güncelleme olmayan bir atama gider, cihazlar
        /// güncellemeyi GÖRMEZ. (Bu aracın 22.12.2026 öncesi sürümü ve DeployControl.ps1 böyle oluşturuyordu.)
        /// </summary>
        public bool NoUpdates { get; set; }
        public string UpdatesText { get { return NoUpdates ? "⚠ YOK — istemciler görmez" : UpdateCount > 0 ? UpdateCount.ToString(CultureInfo.InvariantCulture) : ""; } }
        /// <summary>Yalnız bellekte (cache'e yazılmaz).</summary>
        public string TargetCollectionId { get; set; }

        public bool HasSug(uint ciId)
        {
            string s = ciId.ToString(CultureInfo.InvariantCulture);
            return (SugCiId ?? "").Split(',').Any(x => x.Trim() == s);
        }
        public string CreatedText { get { return SugDeployService.Dt(Created); } }
        public string StartText { get { return SugDeployService.Dt(Start); } }
        public string DeadlineText { get { return SugDeployService.Dt(Deadline); } }
        public string Shape { get { return SugDeployService.Shape(this); } }
    }

    [DataContract]
    public sealed class DeployCollection
    {
        [DataMember(Order = 1)] public string CollectionID { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public int MemberCount { get; set; }
        [DataMember(Order = 4)] public int CollectionType { get; set; }
        [DataMember(Order = 5)] public string LimitTo { get; set; }
        [DataMember(Order = 6)] public string Comment { get; set; }
        [DataMember(Order = 7)] public string Cached { get; set; }
        [DataMember(Order = 8)] public string DeploymentsRefreshed { get; set; }
        [DataMember(Order = 9)] public List<SugAssignment> Deployments { get; set; }

        public List<SugAssignment> Deps { get { return Deployments ?? (Deployments = new List<SugAssignment>()); } }
        public string TypeText { get { return CollectionType == 2 ? "Cihaz" : CollectionType == 1 ? "Kullanıcı" : CollectionType.ToString(CultureInfo.InvariantCulture); } }
    }

    [DataContract]
    internal sealed class DeployCacheFile
    {
        [DataMember(Order = 1)] public int Version { get; set; }
        [DataMember(Order = 2)] public string Site { get; set; }
        [DataMember(Order = 3)] public string Server { get; set; }
        [DataMember(Order = 4)] public string Updated { get; set; }
        [DataMember(Order = 5)] public List<DeployCollection> Collections { get; set; }
    }

    /// <summary>Deploy ayarları. Varsayılanlar DeployControl.ps1 (ve Program.cs SccmSugDeploy) ile AYNIDIR.</summary>
    public sealed class SugDeploySettings
    {
        public string NameFormat = "{SUG} to {CollectionName}";
        public string Description = "";
        public bool Required = true;
        public bool StartAsap = true;
        public DateTime StartCustom;
        public bool DeadlineAsap = true;
        public DateTime DeadlineCustom;
        public bool UseGmt;
        /// <summary>
        /// RandomizationEnabled: istemci kurulumu / indirmeyi deadline'dan sonra rastgele (varsayılan en çok 2 saat) geciktirir.
        /// SCCM konsolundan yapılan dağıtım bunu açmaz; varsayılan bu yüzden KAPALI.
        /// </summary>
        public bool Random;
        /// <summary>10 = tüm mesajlar, 5 = yalnız başarı + hata, 1 = yalnız hata.</summary>
        public int Verbosity = 10;
        public bool Enabled = true;
        /// <summary>0 SC ve bildirimler gizli, 1 SC'de göster + yalnız restart bildirimi, 2 SC'de göster + tüm bildirimler.</summary>
        public int Ux;
        public bool OverrideSW = true;
        public bool RebootOutside;
        public bool SupWs = true;
        public bool SupSrv = true;
        public bool WriteFilter = true;
        public bool PostReboot = true;
        public bool SoftDeadline;
        public bool DpLocal = true;
        public bool DpRemote = true;
        public bool Metered = true;
        public bool Wumu;
        /// <summary>Wake-on-LAN (zorunlu dağıtımlarda istemciyi uyandır). Varsayılan KAPALI.</summary>
        public bool Wol;
        public bool SubTargets;
        public bool MomDis;
        public bool MomFail;

        public SugDeploySettings()
        {
            var d = DateTime.Now;
            d = d.AddMinutes(-d.Minute).AddSeconds(-d.Second).AddHours(1);
            StartCustom = d;
            DeadlineCustom = d.AddDays(1);
        }

        public uint SuppressReboot { get { return (uint)((SupWs ? 1 : 0) + (SupSrv ? 2 : 0)); } }
        public uint DpLocality { get { return (uint)((DpLocal ? 16 : 0) + (DpRemote ? 64 : 0) + (Metered ? 524288 : 0) + (Wumu ? 262144 : 0)); } }

        /// <summary>Hata metni ya da null.</summary>
        public string Validate()
        {
            if (string.IsNullOrWhiteSpace(NameFormat)) return "Deployment adı şablonu boş olamaz.";
            if (NameFormat.IndexOf("{CollectionID}", StringComparison.Ordinal) < 0 && NameFormat.IndexOf("{CollectionName}", StringComparison.Ordinal) < 0)
                return "Deployment adı şablonunda {CollectionID} veya {CollectionName} bulunmalı; aksi halde her koleksiyon için aynı ad üretilir.";
            if (Required && !StartAsap && !DeadlineAsap && DeadlineCustom < StartCustom) return "Deadline, başlangıç zamanından önce olamaz.";
            return null;
        }
    }

    /// <summary>Bir SUG'daki güncellemeler ve dağıtım öncesi uyarı bilgileri.</summary>
    public sealed class SugMembers
    {
        public List<uint> Ids = new List<uint>();
        /// <summary>İçeriği hiçbir dağıtım paketine indirilmemiş güncellemeler (istemci bulur ama indiremez).</summary>
        public List<string> NoContent = new List<string>();
        public int Expired;
        public bool Checked;
        public string CheckError = "";
    }

    public sealed class AssignmentProp
    {
        public string Name;
        public object Value;
        public bool Optional;
        public string ValueText { get { var a = Value as Array; return a != null ? string.Join(",", a.Cast<object>()) : Convert.ToString(Value, CultureInfo.InvariantCulture); } }
    }

    /// <summary>
    /// DeployControl.ps1'in uygulamaya taşınmış hâli: bir SUG'u seçilen cihaz koleksiyonlarına deploy eder (SMS_UpdateGroupAssignment).
    /// Okumalar SMS_AuthorizationList / SMS_UpdateGroupAssignment / SMS_Collection; yazma yalnız Create (yeni deployment).
    /// Koleksiyon cache'i ve günlük dosyası betikle aynı yerde ve aynı biçimdedir.
    /// </summary>
    public static class SugDeployService
    {
        public static string CacheFolder
        {
            get
            {
                string la = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                return string.IsNullOrEmpty(la) ? Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? "", "DeployControl") : Path.Combine(la, "DeployControl");
            }
        }

        public static string LogFolder { get { return Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? "", "Desktop", "update-state"); } }
        public static string LogFile { get { return Path.Combine(LogFolder, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-DeployControl.log"); } }

        /// <summary>Betikle aynı günlük satırı: [yyyy-MM-dd HH:mm:ss] [LEVEL] mesaj. Hata ana işlemi durdurmaz.</summary>
        public static void FileLog(string level, string msg)
        {
            try
            {
                Directory.CreateDirectory(LogFolder);
                File.AppendAllText(LogFile, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] [" + level.ToUpperInvariant() + "] " + msg + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }

        // ---------- SUG listesi + state.json ----------

        public static List<SugInfo> LoadSugs(SmsSite site)
        {
            return site.Query("SELECT CI_ID, LocalizedDisplayName, NumberOfUpdates FROM SMS_AuthorizationList")
                .Select(o => new SugInfo { CiId = (uint)(WmiExt.ToLong(o.Prop("CI_ID")) ?? 0), Name = o.Str("LocalizedDisplayName"), Updates = WmiExt.ToInt(o.Prop("NumberOfUpdates")) })
                .Where(s => s.CiId != 0)
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// create-sccm-update-object.ps1'in state.json dosyasından (SALT OKUNUR) son kaydın SUG'ı.
        /// Konumlar: Desktop\update-state\state.json, %LOCALAPPDATA%\update-state\state.json (en yenisi).
        /// </summary>
        public static Tuple<uint, string, string> ReadStateDefault()
        {
            var cands = new List<string>();
            string up = Environment.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrEmpty(up)) cands.Add(Path.Combine(up, "Desktop", "update-state", "state.json"));
            string la = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(la)) cands.Add(Path.Combine(la, "update-state", "state.json"));
            try { cands.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "update-state", "state.json")); } catch { }
            var file = cands.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            if (file == null) return null;
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                var m = Regex.Match(json, "\"LastRun\"\\s*:\\s*\\{(?<b>[^{}]*)\\}", RegexOptions.Singleline);
                string body = m.Success ? m.Groups["b"].Value : json;
                var id = Regex.Match(body, "\"SugId\"\\s*:\\s*\"?(?<v>\\d+)\"?");
                if (!id.Success) return null;
                var nm = Regex.Match(body, "\"SugName\"\\s*:\\s*\"(?<v>(?:[^\"\\\\]|\\\\.)*)\"");
                return Tuple.Create(uint.Parse(id.Groups["v"].Value, CultureInfo.InvariantCulture), nm.Success ? Regex.Unescape(nm.Groups["v"].Value) : "", file);
            }
            catch { return null; }
        }

        // ---------- Deployment'lar ----------

        /// <summary>Tüm SMS_UpdateGroupAssignment kayıtları (tek sorgu).</summary>
        public static List<SugAssignment> LoadAssignments(SmsSite site, IDictionary<uint, string> sugNames)
        {
            var list = new List<SugAssignment>();
            foreach (var r in site.Query("SELECT * FROM SMS_UpdateGroupAssignment").Consume())
            {
                var cis = new List<string>();
                var arr = r.Prop("AssignedCIs") as Array;
                if (arr != null) foreach (var x in arr) if (x != null) cis.Add(Convert.ToString(x, CultureInfo.InvariantCulture));
                // SUG kimliği AssignedUpdateGroup'tadır; AssignedCIs gruptaki GÜNCELLEMELERİN listesidir
                string grp = r.Prop("AssignedUpdateGroup") != null ? Convert.ToString(r.Prop("AssignedUpdateGroup"), CultureInfo.InvariantCulture) : "";
                if (grp == "0") grp = "";
                bool noUpdates = grp.Length > 0 && cis.Count > 0 && cis.All(c => c == grp);
                int updCount = arr == null ? -1 : noUpdates ? 0 : cis.Count;
                if (grp.Length > 0) cis = new List<string> { grp };
                var names = cis.Select(c => { uint id; string n; return uint.TryParse(c, out id) && sugNames != null && sugNames.TryGetValue(id, out n) ? n : "CI_ID " + c; });
                string dead = Iso(r.Prop("EnforcementDeadline"));
                int dct = r.Prop("DesiredConfigType") != null ? WmiExt.ToInt(r.Prop("DesiredConfigType")) : 1;
                list.Add(new SugAssignment
                {
                    AssignmentID = r.Str("AssignmentID"),
                    Name = r.Str("AssignmentName"),
                    SugCiId = string.Join(",", cis),
                    SugName = string.Join("; ", names),
                    Created = Iso(r.Prop("CreationTime")),
                    Start = Iso(r.Prop("StartTime")),
                    Deadline = dead,
                    Type = dct == 2 ? "NotAllowed" : dead.Length == 0 ? "Available" : "Required",
                    Enabled = WmiExt.ToBool(r.Prop("Enabled")),
                    NotifyUser = WmiExt.ToBool(r.Prop("NotifyUser")),
                    UserUI = WmiExt.ToBool(r.Prop("UserUIExperience")),
                    SuppressReboot = WmiExt.ToInt(r.Prop("SuppressReboot")),
                    OverrideSW = WmiExt.ToBool(r.Prop("OverrideServiceWindows")),
                    RebootOutside = WmiExt.ToBool(r.Prop("RebootOutsideOfServiceWindows")),
                    Wol = WmiExt.ToBool(r.Prop("WoLEnabled")),
                    DpLocality = WmiExt.ToLong(r.Prop("DPLocality")) ?? 0,
                    UpdateCount = updCount,
                    NoUpdates = noUpdates,
                    TargetCollectionId = r.Str("TargetCollectionID").ToUpperInvariant()
                });
            }
            return list;
        }

        /// <summary>Atamaları cache'deki koleksiyonlara dağıtır (en yeni başta).</summary>
        public static void ApplyAssignments(IEnumerable<DeployCollection> cols, List<SugAssignment> all)
        {
            var by = all.Where(a => !string.IsNullOrEmpty(a.TargetCollectionId)).GroupBy(a => a.TargetCollectionId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Created ?? "", StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            foreach (var c in cols)
            {
                List<SugAssignment> l;
                c.Deployments = by.TryGetValue(c.CollectionID ?? "", out l) ? l : new List<SugAssignment>();
                c.DeploymentsRefreshed = stamp;
            }
        }

        /// <summary>Seçili SUG'ın bu koleksiyondaki en yeni deployment'ı (yoksa null).</summary>
        public static SugAssignment ForSug(DeployCollection c, uint sugId)
        {
            if (c == null || sugId == 0) return null;
            return c.Deps.Where(d => d != null && d.HasSug(sugId)).OrderByDescending(d => d.Created ?? "", StringComparer.Ordinal).FirstOrDefault();
        }

        // ---------- Koleksiyonlar + cache ----------

        public static List<DeployCollection> LoadCollections(SmsSite site, IList<string> ids)
        {
            var res = new List<DeployCollection>();
            var scope = site.Scope();
            foreach (var part in Wql.Chunk(ids, 40))
                foreach (var r in site.Query(scope, "SELECT CollectionID, Name, MemberCount, CollectionType, LimitToCollectionName, Comment FROM SMS_Collection WHERE " + Wql.OrClause(part, "CollectionID")))
                    res.Add(ToCollection(r));
            return res;
        }

        public static List<DeployCollection> LoadAllDeviceCollections(SmsSite site)
        {
            return site.Query("SELECT CollectionID, Name, MemberCount, CollectionType, LimitToCollectionName, Comment FROM SMS_Collection WHERE CollectionType = 2")
                .Select(ToCollection).ToList();
        }

        private static DeployCollection ToCollection(ManagementObject r)
        {
            return new DeployCollection
            {
                CollectionID = r.Str("CollectionID").ToUpperInvariant(),
                Name = r.Str("Name"),
                MemberCount = WmiExt.ToInt(r.Prop("MemberCount")),
                CollectionType = WmiExt.ToInt(r.Prop("CollectionType")),
                LimitTo = r.Str("LimitToCollectionName"),
                Comment = r.Str("Comment"),
                Cached = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                Deployments = new List<SugAssignment>()
            };
        }

        /// <summary>ID metnini ayırır: boşluk / virgül / noktalı virgül / satır sonu. 8 karakter harf-rakam geçerli.</summary>
        public static Tuple<List<string>, List<string>> SplitIds(string text)
        {
            var ok = new List<string>(); var bad = new List<string>();
            foreach (var t in Regex.Split(text ?? "", "[\\s,;]+"))
            {
                string s = t.Trim().ToUpperInvariant();
                if (s.Length == 0) continue;
                if (Regex.IsMatch(s, "^[A-Z0-9]{8}$")) { if (!ok.Contains(s)) ok.Add(s); }
                else bad.Add(s);
            }
            return Tuple.Create(ok, bad);
        }

        public static string CachePath(string site) { return Path.Combine(CacheFolder, "collection-cache-" + (site ?? "").ToUpperInvariant() + ".json"); }

        /// <summary>Betiğin cache dosyası (aynı biçim). Okunamazsa boş liste + hata metni.</summary>
        public static List<DeployCollection> LoadCache(string site, out string error)
        {
            error = null;
            string p = CachePath(site);
            if (!File.Exists(p)) return new List<DeployCollection>();
            try
            {
                using (var fs = File.OpenRead(p))
                {
                    var f = (DeployCacheFile)new DataContractJsonSerializer(typeof(DeployCacheFile)).ReadObject(fs);
                    return (f.Collections ?? new List<DeployCollection>()).Where(c => c != null && !string.IsNullOrEmpty(c.CollectionID)).ToList();
                }
            }
            catch (Exception ex) { error = "Koleksiyon cache'i okunamadı (" + p + "): " + ex.Message; return new List<DeployCollection>(); }
        }

        public static string SaveCache(string site, string server, IEnumerable<DeployCollection> cols)
        {
            string p = CachePath(site);
            try
            {
                Directory.CreateDirectory(CacheFolder);
                var f = new DeployCacheFile
                {
                    Version = 1, Site = (site ?? "").ToUpperInvariant(), Server = server ?? "",
                    Updated = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                    Collections = cols.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
                };
                string tmp = p + ".tmp";
                using (var fs = File.Create(tmp)) new DataContractJsonSerializer(typeof(DeployCacheFile)).WriteObject(fs, f);
                if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
                return null;
            }
            catch (Exception ex) { return "Koleksiyon cache'i yazılamadı: " + ex.Message; }
        }

        // ---------- Deployment oluşturma ----------

        public static string DeploymentName(string format, string sugName, DeployCollection c)
        {
            return (format ?? "").Replace("{SUG}", sugName ?? "").Replace("{CollectionID}", c.CollectionID ?? "").Replace("{CollectionName}", c.Name ?? "").Trim();
        }

        /// <summary>
        /// SUG'daki güncellemelerin CI_ID'leri (SMS_AuthorizationList.Updates; tembel alan olduğundan nesne ayrıca okunur) ve
        /// istemcinin indiremeyeceği güncellemeler (içeriği hiçbir pakete indirilmemiş). Salt okur.
        /// </summary>
        public static SugMembers LoadMembers(SmsSite site, uint sugCiId)
        {
            var m = new SugMembers();
            var scope = site.Scope();
            using (var sug = new ManagementObject(scope, new ManagementPath("SMS_AuthorizationList.CI_ID=" + sugCiId.ToString(CultureInfo.InvariantCulture)), null))
            {
                sug.Get();
                var arr = sug.Prop("Updates") as Array;
                if (arr != null) m.Ids = arr.Cast<object>().Select(x => WmiExt.ToUInt(x)).Where(x => x != 0 && x != sugCiId).Distinct().ToList();
            }
            if (m.Ids.Count == 0) return m;
            try
            {
                foreach (var part in Wql.Chunk(m.Ids, 50))
                    foreach (var r in site.Query(scope, "SELECT CI_ID, ArticleID, IsContentProvisioned, IsExpired FROM SMS_SoftwareUpdate WHERE " + Wql.OrClause(part, "CI_ID")).Consume())
                    {
                        if (WmiExt.ToBool(r.Prop("IsExpired"))) { m.Expired++; continue; }
                        if (r.Prop("IsContentProvisioned") != null && !WmiExt.ToBool(r.Prop("IsContentProvisioned"))) m.NoContent.Add("KB" + r.Str("ArticleID"));
                    }
                m.Checked = true;
            }
            catch (Exception ex) { m.CheckError = ErrorText.Innermost(ex); }   // yalnız uyarı içindi; dağıtımı engellemez
            return m;
        }

        /// <summary>
        /// Saat alanları konsoldaki gibi saat dilimsiz ("+***") yazılır; UTC mi yerel mi olduğunu UseGMTTimes söyler.
        /// ToDmtfDateTime "+180" gibi bir fark ekler ve sağlayıcı saati kaydırabilir.
        /// </summary>
        public static string DmtfNoZone(DateTime t) { return t.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".000000+***"; }

        /// <summary>
        /// Konsolun oluşturduğu SMS_UpdateGroupAssignment ile aynı anlam: AssignedUpdateGroup = SUG, AssignedCIs = SUG'daki GÜNCELLEMELER.
        /// (Önceden AssignedCIs'e SUG'ın CI_ID'si yazılıyordu: dağıtım oluşuyor ama istemciler hiçbir güncelleme görmüyordu.)
        /// </summary>
        public static List<AssignmentProp> BuildProps(uint sugCiId, IList<uint> updateIds, string collectionId, string name, SugDeploySettings s)
        {
            if (updateIds == null || updateIds.Count == 0) throw new InvalidOperationException("SUG'da güncelleme yok; boş dağıtım oluşturulmaz.");
            var now = DateTime.Now;
            var start = s.StartAsap ? now : s.StartCustom;
            var deadline = s.DeadlineAsap ? start : s.DeadlineCustom;
            if (s.UseGmt) { start = start.ToUniversalTime(); deadline = deadline.ToUniversalTime(); }
            var p = new List<AssignmentProp>();
            Action<string, object, bool> add = (n, v, o) => p.Add(new AssignmentProp { Name = n, Value = v, Optional = o });

            add("AssignmentName", name, false);
            add("AssignmentDescription", s.Description ?? "", false);
            add("TargetCollectionID", collectionId, false);
            // WMI uint32 dizisi .NET'ten int[] olarak verilmeli; uint[] "Type mismatch" verir (betik de [int[]] kullanıyordu)
            add("AssignedCIs", updateIds.Select(x => unchecked((int)x)).ToArray(), false);
            add("AssignedUpdateGroup", unchecked((int)sugCiId), false);
            add("ApplyToSubTargets", s.SubTargets, false);

            add("DesiredConfigType", 1, false);          // 1 = Required (Available'da deadline yazılmaz)
            add("AssignmentType", 5, false);             // Update Group deployment
            add("AssignmentAction", 2, false);           // Install

            add("StartTime", DmtfNoZone(start), false);
            if (s.Required) add("EnforcementDeadline", DmtfNoZone(deadline), false);
            add("UseGMTTimes", s.UseGmt, false);
            add("RandomizationEnabled", s.Random, false);
            add("SoftDeadlineEnabled", s.SoftDeadline, true);

            add("StateMessageVerbosity", s.Verbosity, false);
            add("LimitStateMessageVerbosity", s.Verbosity < 10, false);   // StateMessageVerbosity ile uyumlu olmalı (10'dan küçükse true)
            add("StateMessagePriority", 5, false);                        // 5 = normal (konsolun varsayılanı)

            add("NotifyUser", s.Ux == 2, false);
            add("UserUIExperience", s.Ux >= 1, false);

            add("OverrideServiceWindows", s.OverrideSW, false);
            add("RebootOutsideOfServiceWindows", s.RebootOutside, false);
            add("SuppressReboot", (int)s.SuppressReboot, false);
            add("PersistOnWriteFilterDevices", s.WriteFilter, true);
            add("RequirePostRebootFullScan", s.PostReboot, true);

            add("WoLEnabled", s.Wol, false);
            add("DisableMomAlerts", s.MomDis, false);
            add("RaiseMomAlertsOnFailure", s.MomFail, false);

            add("DPLocality", (int)s.DpLocality, false);

            add("Enabled", s.Enabled, false);
            add("LogComplianceToWinEvent", false, false);
            add("SendDetailedNonComplianceStatus", false, false);
            add("NonComplianceCriticality", 1, false);
            add("LocaleID", 1033, false);   // uint32 alanlar int olarak verilir (System.Management tür eşlemesi)
            return p;
        }

        /// <summary>
        /// YAZAR: yeni SMS_UpdateGroupAssignment. İsteğe bağlı alan sağlayıcıda yoksa atlanır (notes'a yazılır). Dönüş: AssignmentID.
        /// Oluşan kayıt geri okunur; linked = SCCM'nin dağıtıma bağladığı güncelleme sayısı (-1: geri okunamadı).
        /// </summary>
        public static string Create(SmsSite site, List<AssignmentProp> props, List<string> notes, out int linked)
        {
            linked = -1;
            var scope = site.Scope();
            using (var cls = new ManagementClass(scope, new ManagementPath("SMS_UpdateGroupAssignment"), null))
            using (var asg = cls.CreateInstance())
            {
                foreach (var p in props)
                {
                    try { asg.Properties[p.Name].Value = p.Value; }
                    catch (Exception ex)
                    {
                        if (p.Optional) { if (notes != null) notes.Add("'" + p.Name + "' bu SMS Provider'da yok, atlandı (" + ex.Message + ")"); }
                        else throw new InvalidOperationException("'" + p.Name + "' atanamadı: " + ex.Message, ex);
                    }
                }
                var path = asg.Put();
                var m = Regex.Match(path != null ? path.RelativePath ?? "" : "", "AssignmentID=(\\d+)");
                try
                {
                    using (var back = new ManagementObject(scope, path, null))
                    {
                        back.Get();
                        var arr = back.Prop("AssignedCIs") as Array;
                        if (arr != null) linked = arr.Length;
                    }
                }
                catch (Exception ex) { if (notes != null) notes.Add("Oluşan dağıtım geri okunamadı (dağıtım oluştu): " + ErrorText.Innermost(ex)); }
                return m.Success ? m.Groups[1].Value : "";
            }
        }

        // ---------- Deployment silme ----------

        /// <summary>
        /// YAZAR: SMS_UpdateGroupAssignment'ı AssignmentID ile siler. Dönüş: true = silindi, false = bulunamadı (zaten silinmiş olabilir).
        /// AssignmentID yalnız rakam kabul edilir (WQL'e serbest metin girmez).
        /// </summary>
        public static bool Delete(SmsSite site, string assignmentId)
        {
            uint id;
            if (!uint.TryParse((assignmentId ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) || id == 0)
                throw new ArgumentException("Geçersiz AssignmentID: '" + assignmentId + "'");
            var found = site.Query("SELECT * FROM SMS_UpdateGroupAssignment WHERE AssignmentID = " + id.ToString(CultureInfo.InvariantCulture));
            if (found.Count == 0) return false;
            foreach (var o in found) o.Delete();
            return true;
        }

        // ---------- biçim ----------

        public static string Iso(object dmtf)
        {
            var d = WmiDate.Parse(dmtf);
            return d.HasValue ? d.Value.ToString("s", CultureInfo.InvariantCulture) : "";
        }

        public static string Dt(string iso)
        {
            DateTime d;
            if (string.IsNullOrEmpty(iso)) return "";
            return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : iso;
        }

        /// <summary>Format-DeployShape: deploy şeklini tek satırda özetler.</summary>
        public static string Shape(SugAssignment d)
        {
            if (d == null) return "";
            var p = new List<string>();
            if (d.Type == "Required" && !string.IsNullOrEmpty(d.Deadline)) p.Add("Required (deadline " + Dt(d.Deadline) + ")");
            else if (!string.IsNullOrEmpty(d.Type)) p.Add(d.Type);
            p.Add(d.UserUI ? (d.NotifyUser ? "SC: tüm bildirimler" : "SC: yalnız restart bildirimi") : "SC ve bildirimler gizli");
            var rs = new List<string>();
            if ((d.SuppressReboot & 1) != 0) rs.Add("WS");
            if ((d.SuppressReboot & 2) != 0) rs.Add("SRV");
            p.Add(rs.Count > 0 ? "Restart bastırılır: " + string.Join("+", rs) : "Restart bastırılmaz");
            if (d.OverrideSW) p.Add("Kurulum MW dışı");
            if (d.RebootOutside) p.Add("Restart MW dışı");
            if (d.Wol) p.Add("WoL");
            var dl = new List<string>();
            if ((d.DpLocality & 16) != 0) dl.Add("yerel DP");
            if ((d.DpLocality & 64) != 0) dl.Add("uzak DP");
            if ((d.DpLocality & 524288) != 0) dl.Add("ölçümlü");
            if ((d.DpLocality & 262144) != 0) dl.Add("WU/MU");
            if (dl.Count > 0) p.Add("İndirme: " + string.Join("+", dl));
            if (!d.Enabled) p.Add("DEVRE DIŞI");
            return string.Join(" | ", p);
        }
    }
}
