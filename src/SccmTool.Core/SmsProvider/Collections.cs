using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.Serialization;

namespace SccmTool.Core
{
    [DataContract]
    public sealed class CollectionDef
    {
        [DataMember(Order = 1)] public string Id { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public string Short { get; set; }
        public override string ToString() { return Short + " - " + Name + " [" + Id + "]"; }
    }

    public sealed class CollDirect
    {
        public bool Ok;
        public string Error = "";
        public string Name = "";
        public HashSet<uint> Rids = new HashSet<uint>();
    }

    public sealed class CollChangeItem
    {
        public string Host;
        public uint? Rid;
        public string Code;
        public string Detail = "";
        public bool Changed { get { return Code == "Eklendi" || Code == "Cikarildi"; } }
    }

    public sealed class CollChangeResult
    {
        public bool Ok;
        public string Error = "";
        public List<CollChangeItem> Results = new List<CollChangeItem>();
        public Dictionary<string, SccmDeviceInfo> Devices;
        public Dictionary<string, CollDirect> Coll;
        public bool Refreshed;
    }

    public sealed class CollDefCheck
    {
        public bool Ok;
        public string Error = "";
        public string Id = "";
        public string Name = "";
        public string Members = "";
    }

    public sealed class CollectionInfo
    {
        public string Id = "";
        public string Name = "";
        public int MemberCount;
        public DateTime? LastRefreshTime;
        public DateTime? LastMemberChangeTime;
        public int RefreshType;
        /// <summary>Koleksiyonun (kurallar dahil) son değiştirilme zamanı.</summary>
        public DateTime? LastChangeTime;
        /// <summary>1 hazır; 2-5, 7, 8: üyelik şu an güncelleniyor / sırada.</summary>
        public int CurrentStatus;
        public string LimitToCollectionName = "";
        public string Error = "";

        public bool Updating { get { return CurrentStatus == 2 || CurrentStatus == 3 || CurrentStatus == 4 || CurrentStatus == 5 || CurrentStatus == 7 || CurrentStatus == 8; } }
        /// <summary>Kurallar son üyelik güncellemesinden SONRA değişmiş: SCCM'nin üye listesi henüz eski.</summary>
        public bool Stale { get { return LastChangeTime.HasValue && (!LastRefreshTime.HasValue || LastChangeTime.Value > LastRefreshTime.Value); } }
        public string StatusText { get { return Updating ? "Güncelleniyor (SCCM üyeliği hesaplıyor)" : CurrentStatus == 1 ? "Hazır" : CurrentStatus == 6 ? "Siliniyor" : "Bilinmiyor (" + CurrentStatus + ")"; } }

        public string RefreshTypeText
        {
            get
            {
                switch (RefreshType)
                {
                    case 1: return "Elle (Manual)";
                    case 2: return "Zamanlanmış (Periodic)";
                    case 4: return "Artımlı (Incremental)";
                    case 6: return "Zamanlanmış + Artımlı";
                    default: return "Bilinmiyor (" + RefreshType + ")";
                }
            }
        }
    }

    public sealed class DeploymentRef
    {
        public string SoftwareName = "";
        public bool Required;
        public string Id = "";
        public int FeatureType;
        public override string ToString() { return SoftwareName + (Required ? " (Zorunlu)" : " (Isteğe bağlı)"); }
    }

    public sealed class CollMember
    {
        public uint ResourceId;
        public string Name = "";
        public bool IsDirect;
        public bool IsClient;
        /// <summary>Direct üye görünüyor ama kuralı artık yok: biri koleksiyondan çıkarmış, SCCM üyeliği henüz güncellememiş.</summary>
        public bool RuleRemoved;
    }

    /// <summary>Üye listesi + listenin ne kadar güncel olduğu (kurallar canlı okunur, üyelik son değerlendirmeden gelir).</summary>
    public sealed class CollMemberList
    {
        public CollectionInfo Info = new CollectionInfo();
        public List<CollMember> Members = new List<CollMember>();
        /// <summary>Direct kuralı olan ama henüz üye görünmeyen cihazlar (kural adı).</summary>
        public List<string> NotYetMembers = new List<string>();
        /// <summary>Kurallar okunamadıysa nedeni (üye listesi yine gelir, işaretleme yapılmaz).</summary>
        public string RulesError = "";

        public int Removed { get { return Members.Count(m => m.RuleRemoved); } }
        public bool OutOfDate { get { return Removed > 0 || NotYetMembers.Count > 0 || Info.Stale || Info.Updating; } }

        /// <summary>direct: ResourceID -> kural adı (koleksiyonun ŞU ANKİ kuralları).</summary>
        public void Mark(IDictionary<uint, string> direct)
        {
            var have = new HashSet<uint>();
            foreach (var m in Members) { have.Add(m.ResourceId); m.RuleRemoved = m.IsDirect && !direct.ContainsKey(m.ResourceId); }
            NotYetMembers = direct.Where(kv => !have.Contains(kv.Key)).Select(kv => string.IsNullOrEmpty(kv.Value) ? "ResourceID " + kv.Key.ToString(CultureInfo.InvariantCulture) : kv.Value)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>Koleksiyon yönetimi (Invoke-CollectionChange ve yardımcıları + yeni salt-okur yetenekler).</summary>
    public static class CollectionService
    {
        /// <summary>Test-DirectRule: SMS_CollectionRuleDirect mi?</summary>
        public static bool IsDirectRule(ManagementBaseObject rule)
        {
            if (rule == null) return false;
            string cls = "";
            try { cls = rule.ClassPath.ClassName; } catch { }
            if (string.IsNullOrEmpty(cls)) { try { cls = Convert.ToString(rule.SystemProperties["__CLASS"].Value); } catch { } }
            if (!string.IsNullOrEmpty(cls)) return cls == "SMS_CollectionRuleDirect";
            return rule.Prop("ResourceID") != null;
        }

        private static ManagementBaseObject[] Rules(ManagementObject c)
        {
            c.Get();   // CollectionRules "lazy" alan
            var arr = c["CollectionRules"] as ManagementBaseObject[];
            return arr ?? new ManagementBaseObject[0];
        }

        private static ManagementObject GetCollection(SmsSite site, ManagementScope scope, string id)
        {
            return site.Query(scope, "SELECT * FROM SMS_Collection WHERE CollectionID = '" + Wql.Escape(id) + "'").FirstOrDefault();
        }

        /// <summary>Get-CollectionDirectMap: CollectionID -> direct üyelik kuralları.</summary>
        public static Dictionary<string, CollDirect> GetDirectMap(SmsSite site, IEnumerable<string> ids)
        {
            var map = NameMap.Create<CollDirect>();
            ManagementScope scope = null;
            foreach (var id in ids.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var d = new CollDirect();
                try
                {
                    if (scope == null) scope = site.Scope();
                    var c = GetCollection(site, scope, id);
                    if (c == null) { d.Error = "Koleksiyon bulunamadi"; map[id] = d; continue; }
                    foreach (var r in Rules(c))
                        if (IsDirectRule(r)) d.Rids.Add(WmiExt.ToUInt(r.Prop("ResourceID")));
                    d.Name = c.Str("Name");
                    d.Ok = true;
                }
                catch (Exception ex) { d.Error = ex.Message; }
                map[id] = d;
            }
            return map;
        }

        /// <summary>Uye_Koleksiyonlar: tanımlı koleksiyonlardan direct üye olunanların KISA adları (; ile), yoksa '-'.</summary>
        public static string FormatMembership(IList<CollectionDef> defs, Dictionary<string, CollDirect> coll, uint? rid)
        {
            if (coll == null || !rid.HasValue) return "";
            var n = new List<string>();
            foreach (var c in defs)
            {
                CollDirect m;
                if (coll.TryGetValue(c.Id, out m) && m.Ok && m.Rids.Contains(rid.Value)) n.Add(c.Short);
            }
            return n.Count == 0 ? "-" : string.Join("; ", n);
        }

        public static string RuleName(string template, string host)
        {
            string t = string.IsNullOrWhiteSpace(template) ? "{Host}" : template;
            return t.Replace("{Host}", host)
                    .Replace("{User}", Environment.UserName)
                    .Replace("{Date}", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Invoke-CollectionChange: Direct üye ekle / çıkar. İdempotent; Direct olmayan üye çıkarılamaz;
        /// önce toplu, başarısızsa cihaz başına; işlem sonrası kural listesi yeniden okunarak DOĞRULANIR.
        /// </summary>
        public static CollChangeResult Change(SmsSite site, string collectionId, bool add, IList<string> names, bool dryRun,
            bool refresh, IList<string> allCollectionIds, string ruleNameTemplate)
        {
            var output = new CollChangeResult();
            var res = output.Results;
            Action<string, uint?, string, string> addRes = (h, rid, code, det) => res.Add(new CollChangeItem { Host = h, Rid = rid, Code = code, Detail = det ?? "" });
            try
            {
                var dev = DeviceRepository.GetDeviceMap(site, names);
                output.Devices = dev;
                var scope = site.Scope();
                var c = GetCollection(site, scope, collectionId);
                if (c == null) throw new InvalidOperationException("Koleksiyon bulunamadi: " + collectionId);
                int ctype = WmiExt.ToInt(c.Prop("CollectionType"));
                if (ctype != 2) throw new InvalidOperationException("Device Collection degil (CollectionType=" + ctype + ")");

                var direct = new Dictionary<uint, string[]>();   // ResourceID -> { RuleName, ResourceClassName }
                foreach (var r in Rules(c))
                {
                    if (!IsDirectRule(r)) continue;
                    string rcn = r.Str("ResourceClassName");
                    direct[WmiExt.ToUInt(r.Prop("ResourceID"))] = new[] { r.Str("RuleName"), string.IsNullOrEmpty(rcn) ? "SMS_R_System" : rcn };
                }

                var todo = new List<Tuple<string, uint, string[]>>();
                var notDirect = new List<Tuple<string, uint>>();
                foreach (var h in names)
                {
                    SccmDeviceInfo di;
                    dev.TryGetValue(HostName.Short(h), out di);
                    if (di == null || !di.Ok) { addRes(h, null, "Islem hatasi", "SCCM kaydi sorgulanamadi: " + (di != null ? di.Error : "")); continue; }
                    var rf = di.Ref;
                    if (rf == null) { addRes(h, null, "SCCM kaydi yok", "SMS_R_System kaydi yok"); continue; }
                    uint rid = rf.ResourceId;
                    if (add)
                    {
                        if (direct.ContainsKey(rid)) { addRes(h, rid, "Zaten uye", "Direct kural zaten var"); continue; }
                        todo.Add(Tuple.Create(h, rid, (string[])null));
                    }
                    else
                    {
                        if (direct.ContainsKey(rid)) todo.Add(Tuple.Create(h, rid, direct[rid]));
                        else notDirect.Add(Tuple.Create(h, rid));
                    }
                }

                if (notDirect.Count > 0)
                {
                    var full = new HashSet<uint>();
                    try { full = GetFullMembership(site, collectionId, notDirect.Select(x => x.Item2).ToList()); } catch { }
                    foreach (var x in notDirect)
                    {
                        if (full.Contains(x.Item2)) addRes(x.Item1, x.Item2, "Direct uye degil, cikarilamaz", "Uyelik direct kuraldan degil (sorgu / include kurali)");
                        else addRes(x.Item1, x.Item2, "Uye degil", "Koleksiyonda direct kurali yok");
                    }
                }

                if (todo.Count > 0)
                {
                    if (dryRun)
                    {
                        foreach (var t in todo) addRes(t.Item1, t.Item2, add ? "DRY-RUN: eklenecek" : "DRY-RUN: cikarilacak", "DRY-RUN: SMS Provider'a yazilmadi");
                    }
                    else
                    {
                        // Kural nesnesi HER SEFERINDE yeni SMS_CollectionRuleDirect orneginden uretilir; koleksiyondan okunan
                        // gomulu kural nesnesi metoda parametre olarak VERILMEZ.
                        var rc = new ManagementClass(scope, new ManagementPath("SMS_CollectionRuleDirect"), null);
                        var rules = new Dictionary<uint, ManagementObject>();
                        foreach (var t in todo)
                        {
                            var ri = rc.CreateInstance();
                            ri["ResourceID"] = t.Item2;
                            if (add) { ri["ResourceClassName"] = "SMS_R_System"; ri["RuleName"] = RuleName(ruleNameTemplate, t.Item1); }
                            else { ri["ResourceClassName"] = t.Item3[1]; ri["RuleName"] = t.Item3[0]; }
                            rules[t.Item2] = ri;
                        }
                        string one = add ? "AddMembershipRule" : "DeleteMembershipRule";
                        var err = new Dictionary<uint, string>();
                        string batchErr = "";
                        try
                        {
                            var inp = c.GetMethodParameters(one + "s");
                            inp["collectionRules"] = todo.Select(t => (ManagementBaseObject)rules[t.Item2]).ToArray();
                            var o = c.InvokeMethod(one + "s", inp, null);
                            var rv = o != null ? WmiExt.ToLong(o.Prop("ReturnValue")) : null;
                            if (rv.HasValue && rv.Value != 0) throw new InvalidOperationException(one + "s ReturnValue=" + rv.Value);
                        }
                        catch (Exception ex)
                        {
                            batchErr = one + "s: " + ErrorText.Innermost(ex);
                            foreach (var t in todo)
                            {
                                try
                                {
                                    var inp = c.GetMethodParameters(one);
                                    inp["collectionRule"] = rules[t.Item2];
                                    var o = c.InvokeMethod(one, inp, null);
                                    var rv = o != null ? WmiExt.ToLong(o.Prop("ReturnValue")) : null;
                                    if (rv.HasValue && rv.Value != 0) throw new InvalidOperationException(one + " ReturnValue=" + rv.Value);
                                }
                                catch (Exception ex2) { err[t.Item2] = one + ": " + ErrorText.Innermost(ex2); }
                            }
                        }

                        // Dogrulama: kural listesi yeniden okunur
                        var c2 = GetCollection(site, scope, collectionId);
                        var now = new HashSet<uint>();
                        if (c2 != null) foreach (var r in Rules(c2)) if (IsDirectRule(r)) now.Add(WmiExt.ToUInt(r.Prop("ResourceID")));
                        foreach (var t in todo)
                        {
                            bool ok = add ? now.Contains(t.Item2) : !now.Contains(t.Item2);
                            if (ok)
                            {
                                addRes(t.Item1, t.Item2, add ? "Eklendi" : "Cikarildi",
                                    "ResourceID=" + t.Item2 + (batchErr.Length > 0 ? " (toplu cagri basarisizdi, cihaz basina yapildi: " + batchErr + ")" : ""));
                            }
                            else
                            {
                                string m;
                                if (!err.TryGetValue(t.Item2, out m)) m = "Islem sonrasi kural listesi beklenen durumda degil";
                                if (batchErr.Length > 0) m += " | " + batchErr;
                                addRes(t.Item1, t.Item2, WmiErrorClassifier.IsAccessError(m) ? "Yetki yok" : "Islem hatasi", m);
                            }
                        }
                        if (refresh && res.Any(x => x.Changed))
                        {
                            try { RequestRefresh(c); output.Refreshed = true; }
                            catch { }
                        }
                    }
                }
                output.Ok = true;
            }
            catch (Exception ex)
            {
                output.Error = ex.Message;
                var done = NameMap.Set();
                foreach (var x in res) done.Add(x.Host);
                foreach (var h in names)
                    if (!done.Contains(h)) addRes(h, null, WmiErrorClassifier.IsAccessError(output.Error) ? "Yetki yok" : "Islem hatasi", output.Error);
            }
            try { if (allCollectionIds != null && allCollectionIds.Count > 0) output.Coll = GetDirectMap(site, allCollectionIds); } catch { }
            return output;
        }

        /// <summary>SMS_FullCollectionMembership (100'lük parçalar): hangi ResourceID'ler koleksiyonda?</summary>
        public static HashSet<uint> GetFullMembership(SmsSite site, string collectionId, IList<uint> rids)
        {
            var set = new HashSet<uint>();
            var scope = site.Scope();
            foreach (var part in Wql.Chunk(rids.Distinct().OrderBy(x => x).ToList(), 100))
            {
                string q = "SELECT ResourceID FROM SMS_FullCollectionMembership WHERE CollectionID = '" + Wql.Escape(collectionId) + "' AND (" + Wql.OrClause(part, "ResourceID") + ")";
                foreach (var m in site.Query(scope, q)) set.Add(WmiExt.ToUInt(m.Prop("ResourceID")));
            }
            return set;
        }

        /// <summary>Test-CollectionDefinition: ID veya ad ile; Device Collection (CollectionType 2) olmalı.</summary>
        public static CollDefCheck Validate(SmsSite site, string text)
        {
            var res = new CollDefCheck();
            try
            {
                var scope = site.Scope();
                const string q = "SELECT CollectionID, Name, CollectionType, MemberCount FROM SMS_Collection WHERE ";
                var c = site.Query(scope, q + "CollectionID = '" + Wql.Escape(text) + "'");
                if (c.Count == 0) c = site.Query(scope, q + "Name = '" + Wql.Escape(text) + "'");
                if (c.Count == 0) { res.Error = "Koleksiyon bulunamadi: " + text; return res; }
                if (c.Count > 1) { res.Error = "Ayni adla birden fazla koleksiyon var, CollectionID girin: " + text; return res; }
                int t = WmiExt.ToInt(c[0].Prop("CollectionType"));
                if (t != 2) { res.Error = "Device Collection degil (CollectionType=" + t + "): " + text; return res; }
                res.Id = c[0].Str("CollectionID"); res.Name = c[0].Str("Name"); res.Members = c[0].Str("MemberCount"); res.Ok = true;
            }
            catch (Exception ex) { res.Error = WmiErrorClassifier.IsAccessError(ex.Message) ? "Yetki yok" : ex.Message; }
            return res;
        }

        /// <summary>Koleksiyon bilgi kartı (salt okur).</summary>
        public static CollectionInfo GetInfo(SmsSite site, string id)
        {
            try
            {
                var c = GetCollection(site, site.Scope(), id);
                return c == null ? new CollectionInfo { Id = id, Error = "Koleksiyon bulunamadi" } : ReadInfo(c, id);
            }
            catch (Exception ex) { return new CollectionInfo { Id = id, Error = ex.Message }; }
        }

        private static CollectionInfo ReadInfo(ManagementObject c, string id)
        {
            return new CollectionInfo
            {
                Id = id,
                Name = c.Str("Name"),
                MemberCount = WmiExt.ToInt(c.Prop("MemberCount")),
                LastRefreshTime = WmiDate.Parse(c.Prop("LastRefreshTime")),
                LastMemberChangeTime = WmiDate.Parse(c.Prop("LastMemberChangeTime")),
                LastChangeTime = WmiDate.Parse(c.Prop("LastChangeTime")),
                CurrentStatus = WmiExt.ToInt(c.Prop("CurrentStatus")),
                RefreshType = WmiExt.ToInt(c.Prop("RefreshType")),
                LimitToCollectionName = c.Str("LimitToCollectionName")
            };
        }

        // ---------- üyeliği güncelle (konsoldaki "Update Membership") ----------

        private static void RequestRefresh(ManagementObject c)
        {
            using (var inp = c.GetMethodParameters("RequestRefresh"))
            {
                inp["includesubcollections"] = false;
                using (var o = c.InvokeMethod("RequestRefresh", inp, null))
                {
                    var rv = o != null ? WmiExt.ToLong(o.Prop("ReturnValue")) : null;
                    if (rv.HasValue && rv.Value != 0) throw new InvalidOperationException("RequestRefresh ReturnValue=" + rv.Value.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        /// <summary>
        /// SCCM'den koleksiyon üyeliğini yeniden hesaplamasını ister ve son yenileme zamanı değişene kadar bekler. Kurallar DEĞİŞMEZ.
        /// Dönüş: güncel bilgi; done=false ise istek gönderildi ama süre içinde bitmedi.
        /// </summary>
        public static CollectionInfo UpdateMembership(SmsSite site, string id, TimeSpan maxWait, System.Threading.CancellationToken ct, out bool done)
        {
            done = false;
            var scope = site.Scope();
            var c = GetCollection(site, scope, id);
            if (c == null) throw new InvalidOperationException("Koleksiyon bulunamadi: " + id);
            var info = ReadInfo(c, id);
            var before = info.LastRefreshTime;
            RequestRefresh(c);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < maxWait)
            {
                if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) break;   // iptal: istek gönderildi, yalnız bekleme biter
                CollectionInfo now;
                try { var c2 = GetCollection(site, scope, id); if (c2 == null) break; now = ReadInfo(c2, id); } catch { continue; }
                info = now;
                if (now.LastRefreshTime.HasValue && now.LastRefreshTime != before && !now.Updating) { done = true; break; }
            }
            return info;
        }

        /// <summary>
        /// Üyeler (SMS_FullCollectionMembership: SCCM'nin SON DEĞERLENDİRMESİ) + koleksiyonun şu anki direct kuralları. Kuralı silinmiş ama
        /// hâlâ üye görünen cihazlar işaretlenir; böylece "silinmemiş" ile "silinmiş, SCCM henüz güncellememiş" ayırt edilir.
        /// </summary>
        public static CollMemberList GetMemberList(SmsSite site, string id)
        {
            var res = new CollMemberList();
            var c = GetCollection(site, site.Scope(), id);
            if (c == null) throw new InvalidOperationException("Koleksiyon bulunamadi: " + id);
            Dictionary<uint, string> direct = null;
            try
            {
                direct = new Dictionary<uint, string>();
                foreach (var r in Rules(c)) if (IsDirectRule(r)) direct[WmiExt.ToUInt(r.Prop("ResourceID"))] = r.Str("RuleName");
            }
            catch (Exception ex) { direct = null; res.RulesError = ErrorText.Innermost(ex); }
            res.Info = ReadInfo(c, id);
            res.Members = GetMembers(site, id);
            if (direct != null) res.Mark(direct);
            return res;
        }

        /// <summary>Bağlı deployment'lar (SMS_DeploymentSummary). DeploymentIntent 1 = Zorunlu.</summary>
        public static List<DeploymentRef> GetDeployments(SmsSite site, string id)
        {
            var list = new List<DeploymentRef>();
            foreach (var d in site.Query("SELECT * FROM SMS_DeploymentSummary WHERE CollectionID = '" + Wql.Escape(id) + "'"))
            {
                list.Add(new DeploymentRef
                {
                    SoftwareName = d.Str("SoftwareName"),
                    Required = WmiExt.ToInt(d.Prop("DeploymentIntent")) == 1,
                    Id = d.Str("DeploymentID"),
                    FeatureType = WmiExt.ToInt(d.Prop("FeatureType"))
                });
            }
            return list;
        }

        public static List<CollMember> GetMembers(SmsSite site, string id)
        {
            var list = new List<CollMember>();
            foreach (var m in site.Query("SELECT ResourceID, Name, IsDirect, IsClient FROM SMS_FullCollectionMembership WHERE CollectionID = '" + Wql.Escape(id) + "'").Consume())
            {
                list.Add(new CollMember
                {
                    ResourceId = WmiExt.ToUInt(m.Prop("ResourceID")),
                    Name = m.Str("Name"),
                    IsDirect = WmiExt.ToBool(m.Prop("IsDirect")),
                    IsClient = WmiExt.ToBool(m.Prop("IsClient"))
                });
            }
            return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    [DataContract]
    public sealed class TsDefinition
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public string PackageId { get; set; }
        [DataMember(Order = 3)] public string DeploymentId { get; set; }
        [DataMember(Order = 4)] public string PkgName { get; set; }
        public override string ToString() { return Name; }
    }

    public sealed class TsDefCheck
    {
        public bool Ok;
        public string Error = "";
        public string PackageId = "";
        public string PkgName = "";
        public string Text = "";
    }

    /// <summary>Test-TsDefinition: Package/Deployment doğrulama, deployment -> koleksiyon listesi.</summary>
    public static class TsDefinitionService
    {
        public static TsDefCheck Validate(SmsSite site, string packageId, string deploymentId)
        {
            packageId = (packageId ?? "").Trim().ToUpperInvariant();
            deploymentId = (deploymentId ?? "").Trim().ToUpperInvariant();
            var res = new TsDefCheck { PackageId = packageId };
            try
            {
                var scope = site.Scope();
                if (deploymentId.Length > 0)
                {
                    var a = site.Query(scope, "SELECT AdvertisementID, PackageID, CollectionID FROM SMS_Advertisement WHERE AdvertisementID = '" + Wql.Escape(deploymentId) + "'");
                    if (a.Count == 0) { res.Error = "Deployment bulunamadi: " + deploymentId; return res; }
                    string pk = a[0].Str("PackageID");
                    if (packageId.Length > 0 && !string.Equals(packageId, pk, StringComparison.OrdinalIgnoreCase)) { res.Error = "Deployment " + deploymentId + " baska pakete ait: " + pk; return res; }
                    res.PackageId = pk;
                }
                var p = site.Query(scope, "SELECT PackageID, Name FROM SMS_TaskSequencePackage WHERE PackageID = '" + Wql.Escape(res.PackageId) + "'");
                if (p.Count == 0) { res.Error = "Task Sequence paketi bulunamadi: " + res.PackageId; return res; }
                res.PkgName = p[0].Str("Name");
                string w = deploymentId.Length > 0 ? "AdvertisementID = '" + Wql.Escape(deploymentId) + "'" : "PackageID = '" + Wql.Escape(res.PackageId) + "'";
                var deps = site.Query(scope, "SELECT AdvertisementID, CollectionID FROM SMS_Advertisement WHERE " + w);
                var dl = new List<string>();
                foreach (var x in deps)
                {
                    string cn = "";
                    try { var cc = site.Query(scope, "SELECT Name FROM SMS_Collection WHERE CollectionID = '" + Wql.Escape(x.Str("CollectionID")) + "'"); if (cc.Count > 0) cn = cc[0].Str("Name"); } catch { }
                    dl.Add(x.Str("AdvertisementID") + " -> " + x.Str("CollectionID") + " (" + cn + ")");
                }
                res.Text = "TS: " + res.PkgName + " [" + res.PackageId + "]\r\nDeployment(lar): " + (dl.Count > 0 ? string.Join("; ", dl) : "(deployment yok)");
                res.Ok = true;
            }
            catch (Exception ex) { res.Error = WmiErrorClassifier.IsAccessError(ex.Message) ? "Yetki yok" : ex.Message; }
            return res;
        }
    }
}
