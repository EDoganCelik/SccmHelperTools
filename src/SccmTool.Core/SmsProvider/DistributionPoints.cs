using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.Serialization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SccmTool.Core
{
    // =====================================================================
    //  Ayarlar (SccmToolSettings.json içinde, AppSettings.Dp)
    // =====================================================================

    /// <summary>DP ekranının hatırlanan değerleri: redist paketleri / bekleme / döngü + zamanlanmış DP ekleme görevleri.</summary>
    [DataContract]
    public sealed class DpSettings
    {
        [DataMember(Order = 1)] public string RedistPackages { get; set; }
        [DataMember(Order = 2)] public int RedistSleepMin { get; set; }
        [DataMember(Order = 3)] public int RedistCount { get; set; }
        [DataMember(Order = 4)] public List<DpTask> Tasks { get; set; }
        [DataMember(Order = 5)] public string MonitorQuery { get; set; }

        public void Normalize()
        {
            if (RedistPackages == null) RedistPackages = "";
            if (RedistSleepMin < 1 || RedistSleepMin > 1440) RedistSleepMin = 60;
            if (RedistCount < 1 || RedistCount > 1000) RedistCount = 24;
            if (Tasks == null) Tasks = new List<DpTask>();
            Tasks.RemoveAll(t => t == null || !DpTask.IsValidId(t.Id));
            foreach (var t in Tasks) t.Normalize();
            if (MonitorQuery == null) MonitorQuery = "";
        }
    }

    /// <summary>Hedef: DP grubu (Id = GroupID) ya da tek DP (Id = NALPath).</summary>
    [DataContract]
    public sealed class DpTarget
    {
        [DataMember(Order = 1)] public string Id { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public string SiteCode { get; set; }
    }

    /// <summary>Paket(ler)i DP grubuna / DP'ye ekleme görevi. Windows Görev Zamanlayıcı'da "SccmTool_DP_..." adıyla durur.</summary>
    [DataContract]
    public sealed class DpTask
    {
        public const string KindGroup = "Group", KindDp = "DP";
        public const string ModeOnce = "Once", ModeDaily = "Daily", ModeHours = "Hours";

        [DataMember(Order = 1)] public string Id { get; set; }
        [DataMember(Order = 2)] public List<string> PackageIds { get; set; }
        [DataMember(Order = 3)] public string TargetKind { get; set; }
        [DataMember(Order = 4)] public List<DpTarget> Targets { get; set; }
        [DataMember(Order = 5)] public string Mode { get; set; }
        /// <summary>İlk çalışma (yerel saat) "yyyy-MM-ddTHH:mm".</summary>
        [DataMember(Order = 6)] public string Start { get; set; }
        [DataMember(Order = 7)] public int IntervalHours { get; set; }
        [DataMember(Order = 8)] public string Server { get; set; }
        [DataMember(Order = 9)] public string SiteCode { get; set; }
        [DataMember(Order = 10)] public string CreatedBy { get; set; }
        [DataMember(Order = 11)] public string Created { get; set; }
        /// <summary>Paket ID -> paket adı (görev listesinde ve günlükte ad görünsün diye saklanır).</summary>
        [DataMember(Order = 12)] public Dictionary<string, string> PackageNames { get; set; }

        private static readonly Regex IdRx = new Regex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);
        public static bool IsValidId(string id) { return id != null && IdRx.IsMatch(id); }

        public void Normalize()
        {
            if (PackageIds == null) PackageIds = new List<string>();
            if (Targets == null) Targets = new List<DpTarget>();
            if (TargetKind != KindDp) TargetKind = KindGroup;
            if (Mode != ModeDaily && Mode != ModeHours) Mode = ModeOnce;
            if (IntervalHours < 1 || IntervalHours > 168) IntervalHours = 24;
            if (Start == null) Start = "";
            if (Server == null) Server = "";
            if (SiteCode == null) SiteCode = "";
            if (CreatedBy == null) CreatedBy = "";
            if (Created == null) Created = "";
            if (PackageNames == null) PackageNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            else if (!(PackageNames.Comparer is StringComparer)) PackageNames = new Dictionary<string, string>(PackageNames, StringComparer.OrdinalIgnoreCase);
        }

        public bool HasAllNames { get { return PackageIds.All(id => PackageNames.ContainsKey(id) && !string.IsNullOrEmpty(PackageNames[id])); } }

        public DateTime? StartTime
        {
            get
            {
                DateTime t;
                return DateTime.TryParseExact(Start ?? "", "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? t : (DateTime?)null;
            }
        }

        public string ScheduleText
        {
            get
            {
                var s = StartTime;
                string at = s.HasValue ? s.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "?";
                return Mode == ModeDaily ? "Her gün " + (s.HasValue ? s.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "?") + " (ilk: " + at + ")"
                     : Mode == ModeHours ? IntervalHours + " saatte bir (ilk: " + at + ")"
                     : "Bir kez: " + at;
            }
        }

        /// <summary>Şu andan sonraki ilk çalışma (bir kezlik ve geçmişse null).</summary>
        public DateTime? NextRun(DateTime now)
        {
            var s = StartTime;
            if (!s.HasValue) return null;
            if (s.Value >= now) return s.Value;
            if (Mode == ModeOnce) return null;
            double step = Mode == ModeDaily ? 24 : IntervalHours;
            double k = Math.Ceiling((now - s.Value).TotalHours / step);
            return s.Value.AddHours(k * step);
        }

        public string TargetText { get { return (TargetKind == KindDp ? "DP: " : "DP grubu: ") + string.Join(", ", Targets.Select(t => t.Name)); } }
        /// <summary>"Ad (ID), Ad (ID)" — ad bilinmiyorsa yalnız ID.</summary>
        public string PackagesText { get { return string.Join(", ", PackageIds.Select(id => SccmTool.Core.PackageNames.Label(PackageNames, id))); } }
    }

    // =====================================================================
    //  Satırlar
    // =====================================================================

    /// <summary>Paket / uygulama içerik durumu (konsoldaki Monitoring > Content Status).</summary>
    public sealed class DpContentRow
    {
        public string PackageId { get; set; }
        public string Name { get; set; }
        public string TypeText { get; set; }
        public double SizeMb { get; set; }
        public int Targeted { get; set; }
        public int Installed { get; set; }
        public int InProgress { get; set; }
        public int Failed { get; set; }
        public int Unknown { get; set; }
        public DateTime? LastUpdate { get; set; }
        public double Percent { get { return Targeted <= 0 ? 0 : Math.Round(100.0 * Installed / Targeted, 1); } }
        public string PercentText { get { return Targeted <= 0 ? "-" : Percent.ToString("0.0", CultureInfo.CurrentCulture) + " %"; } }
        public string LastUpdateText { get { return LastUpdate.HasValue ? LastUpdate.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
        public string Kind { get { return Failed > 0 ? "fail" : InProgress > 0 || Unknown > 0 ? "warn" : Targeted > 0 && Installed >= Targeted ? "ok" : ""; } }
    }

    /// <summary>Bir paketin tek DP'deki durumu (SMS_PackageStatusDistPointsSummarizer).</summary>
    public sealed class DpStatusRow
    {
        public string PackageId { get; set; }
        /// <summary>Yalnız DP envanterinde doldurulur (bir DP'deki içerik listesi).</summary>
        public string PackageName { get; set; }
        public string Server { get; set; }
        public string NalPath { get; set; }
        public string SiteCode { get; set; }
        public int State { get; set; }
        public DateTime? LastCopied { get; set; }
        public DateTime? SummaryDate { get; set; }
        public int SourceVersion { get; set; }
        public string StateText { get { return DpState.Text(State); } }
        public string Group { get { return DpState.Group(State); } }
        public string Kind { get { return DpState.Kind(State); } }
        public string LastCopiedText { get { return LastCopied.HasValue ? LastCopied.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
        public string SummaryDateText { get { return SummaryDate.HasValue ? SummaryDate.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
    }

    public static class DpState
    {
        public const string Success = "Başarılı", InProgress = "Devam ediyor", Failed = "Hata", Removal = "Kaldırma";

        public static string Text(int s)
        {
            switch (s)
            {
                case 0: return "Yüklendi";
                case 1: return "Yükleme bekliyor";
                case 2: return "Yükleme yeniden deneniyor";
                case 3: return "Yükleme başarısız";
                case 4: return "Kaldırma bekliyor";
                case 5: return "Kaldırma yeniden deneniyor";
                case 6: return "Kaldırma başarısız";
                case 7: return "İçerik güncelleniyor";
                case 8: return "İçerik izleniyor";
                default: return "Bilinmiyor (" + s + ")";
            }
        }

        public static string Group(int s)
        {
            switch (s)
            {
                case 0: return Success;
                case 3: return Failed;
                case 4: case 5: case 6: return Removal;
                default: return InProgress;
            }
        }

        public static string Kind(int s)
        {
            switch (s)
            {
                case 0: return "ok";
                case 3: case 6: return "fail";
                case 4: case 5: return "muted";
                default: return "warn";
            }
        }
    }

    public sealed class DpGroupInfo
    {
        public string GroupId { get; set; }
        public string Name { get; set; }
        public int MemberCount { get; set; }
        public string Description { get; set; }
        public override string ToString() { return Name; }
    }

    public sealed class DpInfo
    {
        public string Server { get; set; }
        public string NalPath { get; set; }
        public string SiteCode { get; set; }
        public bool IsPullDp { get; set; }
        public override string ToString() { return Server; }
    }

    // =====================================================================
    //  Günlük dosyaları (Masaüstü\ServiceStatus\DP\...)
    // =====================================================================

    public static class DpLog
    {
        public static string Folder
        {
            get
            {
                string d = Path.Combine(DataDir.Path, "DP");
                try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        /// <summary>area: "Redist" / "DpEkleme". Günlük dosya: yyyy-MM-dd-area.log</summary>
        public static string FileFor(string area, DateTime t) { return Path.Combine(Folder, t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-" + area + ".log"); }

        private static readonly object Gate = new object();

        public static void Write(string area, string line)
        {
            string text = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] " + (line ?? "").Replace("\r", " ").Replace("\n", " ") + "\r\n";
            lock (Gate)
            {
                for (int i = 0; i < 5; i++)
                {
                    try { File.AppendAllText(FileFor(area, DateTime.Now), text, new UTF8Encoding(true)); return; }
                    catch { Thread.Sleep(150); }
                }
            }
        }

        public static string LastResultFile(string taskId) { return Path.Combine(Folder, "Gorev_" + taskId + ".last"); }

        /// <summary>Zamanlanmış görevin son sonucu (tek satır): zaman TAB durum TAB metin.</summary>
        public static void WriteLast(string taskId, bool ok, string text)
        {
            try
            {
                File.WriteAllText(LastResultFile(taskId), DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) + "\t" + (ok ? "OK" : "HATA") + "\t" +
                                  (text ?? "").Replace("\r", " ").Replace("\n", " "), new UTF8Encoding(true));
            }
            catch { }
        }

        public static string ReadLast(string taskId)
        {
            try
            {
                string p = LastResultFile(taskId);
                if (!File.Exists(p)) return "";
                var parts = File.ReadAllText(p, Encoding.UTF8).Trim().Split('\t');
                return parts.Length >= 3 ? parts[0] + " · " + parts[1] + " · " + parts[2] : string.Join(" ", parts);
            }
            catch { return ""; }
        }
    }

    // =====================================================================
    //  DP İZLEME (salt okur)
    // =====================================================================

    public static class DpMonitorService
    {
        public const int MinQueryLength = 2;
        private static readonly Regex PkgIdRx = new Regex("^[A-Za-z0-9]{3}[0-9A-Fa-f]{5}$", RegexOptions.CultureInvariant);

        public static bool IsPackageId(string s) { return s != null && PkgIdRx.IsMatch(s.Trim()); }

        private static string LikeEscape(string s) { return s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]"); }

        public static string TypeText(int objectTypeId)
        {
            switch (objectTypeId)
            {
                case 2: return "Paket";
                case 14: return "OS yükleyici";
                case 18: return "OS imajı";
                case 19: return "Boot imajı";
                case 20: return "Task Sequence";
                case 21: return "Cihaz ayarı";
                case 23: return "Sürücü paketi";
                case 24: return "Güncelleme paketi";
                case 31: return "Uygulama";
                default: return objectTypeId == 0 ? "" : "Tür " + objectTypeId;
            }
        }

        /// <summary>
        /// Arama metnine uyan paketlerin içerik durumu. Önce SMS_ObjectContentInfo (konsolun Content Status kaynağı);
        /// bu sınıf yoksa SMS_PackageStatusRootSummarizer. Birden fazla paket ',' ile verilebilir (tam Paket ID).
        /// </summary>
        public static List<DpContentRow> GetContent(SmsSite site, string query)
        {
            string q = (query ?? "").Trim();
            if (q.Length < MinQueryLength) throw new ArgumentException("En az " + MinQueryLength + " karakter girin.");
            var ids = q.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
            bool idList = ids.Count > 1 && ids.All(IsPackageId);
            string where;
            if (idList) where = Wql.OrClause(ids.Select(x => x.ToUpperInvariant()), "PackageID");
            else
            {
                string like = Wql.Escape(LikeEscape(q));
                where = "SoftwareName LIKE '%" + like + "%'" + (IsPackageId(q) ? " OR PackageID = '" + Wql.Escape(q.ToUpperInvariant()) + "'" : "");
            }
            var scope = site.Scope();
            List<DpContentRow> rows = null;
            try
            {
                rows = site.Query(scope, "SELECT * FROM SMS_ObjectContentInfo WHERE " + where).Select(o => new DpContentRow
                {
                    PackageId = o.Str("PackageID"),
                    Name = o.Str("SoftwareName"),
                    TypeText = TypeText(WmiExt.ToInt(o.Prop("ObjectTypeID"))),
                    SizeMb = Math.Round((WmiExt.ToLong(o.Prop("SourceSize")) ?? 0) / 1024.0, 1),
                    Targeted = WmiExt.ToInt(o.Prop("Targeted")),
                    Installed = WmiExt.ToInt(o.Prop("NumberInstalled") ?? o.Prop("NumberSuccess")),
                    InProgress = WmiExt.ToInt(o.Prop("NumberInProgress")),
                    Failed = WmiExt.ToInt(o.Prop("NumberErrors")),
                    Unknown = WmiExt.ToInt(o.Prop("NumberUnknown")),
                    LastUpdate = WmiDate.Parse(o.Prop("LastUpdateDate"))
                }).GroupBy(r => r.PackageId, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            }
            catch (ManagementException ex)
            {
                if (ex.ErrorCode != ManagementStatus.InvalidClass && ex.ErrorCode != ManagementStatus.InvalidQuery && ex.ErrorCode != ManagementStatus.InvalidProperty) throw;
            }
            if (rows == null)
            {
                // yedek: eski sınıf (Name / Installed / Retrying / Failed / Targeted)
                string where2 = where.Replace("SoftwareName", "Name");
                rows = site.Query(scope, "SELECT * FROM SMS_PackageStatusRootSummarizer WHERE " + where2).Select(o => new DpContentRow
            {
                PackageId = o.Str("PackageID"),
                Name = o.Str("Name"),
                TypeText = "",
                SizeMb = Math.Round((WmiExt.ToLong(o.Prop("SourceCompressedSize")) ?? WmiExt.ToLong(o.Prop("SourceSize")) ?? 0) / 1024.0, 1),
                Targeted = WmiExt.ToInt(o.Prop("Targeted")),
                Installed = WmiExt.ToInt(o.Prop("Installed")),
                InProgress = WmiExt.ToInt(o.Prop("Retrying")),
                Failed = WmiExt.ToInt(o.Prop("Failed")),
                Unknown = Math.Max(0, WmiExt.ToInt(o.Prop("Targeted")) - WmiExt.ToInt(o.Prop("Installed")) - WmiExt.ToInt(o.Prop("Retrying")) - WmiExt.ToInt(o.Prop("Failed"))),
                LastUpdate = WmiDate.Parse(o.Prop("SummaryDate"))
                }).ToList();
            }
            ApplyDpCounts(site, scope, rows);
            return rows;
        }

        /// <summary>
        /// Sayılar ve yüzde, alt paneldeki DP listesiyle AYNI kaynaktan (SMS_PackageStatusDistPointsSummarizer) hesaplanır.
        /// İçerik özeti (SMS_ObjectContentInfo) ayrı ve gecikmeli özetlendiği için "üstte %0, altta Yüklendi" gibi çelişki oluşuyordu.
        /// Kaldırma durumundaki DP'ler hedeften sayılmaz. Okunamazsa içerik özetindeki değerler kalır.
        /// </summary>
        private static void ApplyDpCounts(SmsSite site, ManagementScope scope, List<DpContentRow> rows)
        {
            if (rows.Count == 0) return;
            var states = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var chunk in Wql.Chunk(rows.Select(r => r.PackageId).Where(IsPackageId).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), 40))
                {
                    foreach (var o in site.Query(scope, "SELECT PackageID, State FROM SMS_PackageStatusDistPointsSummarizer WHERE " + Wql.OrClause(chunk, "PackageID")))
                    {
                        string id = o.Str("PackageID");
                        List<int> l;
                        if (!states.TryGetValue(id, out l)) states[id] = l = new List<int>();
                        l.Add(o.Prop("State") != null ? WmiExt.ToInt(o.Prop("State")) : -1);
                    }
                }
            }
            catch (Exception) { return; }
            foreach (var r in rows)
            {
                List<int> l;
                if (!states.TryGetValue(r.PackageId, out l)) continue;
                var live = l.Where(s => DpState.Group(s) != DpState.Removal).ToList();
                r.Installed = live.Count(s => DpState.Group(s) == DpState.Success);
                r.Failed = live.Count(s => DpState.Group(s) == DpState.Failed);
                r.InProgress = live.Count(s => DpState.Group(s) == DpState.InProgress);
                r.Targeted = Math.Max(r.Targeted, live.Count);
                r.Unknown = Math.Max(0, r.Targeted - r.Installed - r.Failed - r.InProgress);
            }
        }

        /// <summary>"\\SERVER.domain\" kısmından sunucu adı (NAL yolunun son "\\" parçası).</summary>
        public static string ServerFromNal(string nal)
        {
            if (string.IsNullOrEmpty(nal)) return "UNKNOWN";
            var m = Regex.Match(nal, @"\\\\([^\\""\]]+)", RegexOptions.CultureInvariant);
            if (m.Success) return m.Groups[1].Value;
            var parts = nal.Split('\\');
            return parts.Length > 2 && parts[2].Length > 0 ? parts[2] : nal;
        }

        public static List<DpStatusRow> GetStatuses(SmsSite site, string packageId, ManagementScope scope = null)
        {
            if (!IsPackageId(packageId)) throw new ArgumentException("Geçersiz Paket ID: " + packageId);
            scope = scope ?? site.Scope();
            return site.Query(scope, "SELECT * FROM SMS_PackageStatusDistPointsSummarizer WHERE PackageID = '" + Wql.Escape(packageId.ToUpperInvariant()) + "'")
                .Select(o => new DpStatusRow
                {
                    PackageId = o.Str("PackageID"),
                    NalPath = o.Str("ServerNALPath"),
                    Server = ServerFromNal(o.Str("ServerNALPath")),
                    SiteCode = o.Str("SiteCode"),
                    State = o.Prop("State") != null ? WmiExt.ToInt(o.Prop("State")) : -1,
                    LastCopied = WmiDate.Parse(o.Prop("LastCopied")),
                    SummaryDate = WmiDate.Parse(o.Prop("SummaryDate")),
                    SourceVersion = WmiExt.ToInt(o.Prop("SourceVersion"))
                }).OrderBy(r => r.Server, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    // =====================================================================
    //  DP ENVANTERİ: tüm DP'ler, DP grupları ve üyeleri, DP'deki hatalı içerik (salt okur)
    // =====================================================================

    public sealed class DpDetailRow
    {
        public string Server { get; set; }
        public string NalPath { get; set; }
        public string SiteCode { get; set; }
        public string Description { get; set; }
        public bool IsPull { get; set; }
        public bool IsPxe { get; set; }
        public bool IsMulticast { get; set; }
        public int Installed { get; set; }
        public int InProgress { get; set; }
        public int Failed { get; set; }
        public int Unknown { get; set; }
        public int MessageState { get; set; }
        public DateTime? LastStatus { get; set; }
        public bool HasStatus { get; set; }
        public List<string> GroupNames { get; set; }
        public List<KeyValuePair<string, string>> Props { get; set; }

        public DpDetailRow() { GroupNames = new List<string>(); Props = new List<KeyValuePair<string, string>>(); Description = ""; }

        public int Total { get { return Installed + InProgress + Failed + Unknown; } }
        public string Groups { get { return string.Join(", ", GroupNames); } }
        public int GroupCount { get { return GroupNames.Count; } }
        public string TypeText { get { return (IsPull ? "Pull DP" : "DP") + (IsPxe ? " · PXE" : "") + (IsMulticast ? " · Multicast" : ""); } }
        public string StateText
        {
            get
            {
                if (!HasStatus) return "Durum bilgisi yok";
                if (Failed > 0) return "Hatalı içerik var";
                switch (MessageState) { case 1: return "Sağlıklı"; case 2: return "Devam ediyor"; case 3: case 4: return "Hata"; default: return InProgress > 0 ? "Devam ediyor" : "Sağlıklı"; }
            }
        }
        public string LastStatusText { get { return LastStatus.HasValue ? LastStatus.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : ""; } }
        public string Kind { get { return !HasStatus ? "muted" : Failed > 0 || MessageState == 3 || MessageState == 4 ? "fail" : InProgress > 0 || MessageState == 2 ? "warn" : "ok"; } }
    }

    public sealed class DpGroupRow
    {
        public string GroupId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public List<string> MemberNals { get; set; }
        public int Members { get; set; }
        public int FailedMembers { get; set; }
        public int FailedContent { get; set; }
        public string MembersText { get { return Members + " üye"; } }
        public string Kind { get { return FailedMembers > 0 ? "fail" : ""; } }
        public DpGroupRow() { MemberNals = new List<string>(); Description = ""; }
    }

    public sealed class DpInventory
    {
        public List<DpDetailRow> Dps = new List<DpDetailRow>();
        public List<DpGroupRow> Groups = new List<DpGroupRow>();
        public List<string> Notes = new List<string>();
    }

    public static class DpInventoryService
    {
        private static string Key(string nal) { return (nal ?? "").Trim(); }

        /// <summary>DP'ler (SMS_DistributionPointInfo) + durum sayıları (SMS_DPStatusInfo) + gruplar (SMS_DistributionPointGroup) + üyelikler (SMS_DPGroupMembers).</summary>
        public static DpInventory Load(SmsSite site, CancellationToken ct)
        {
            var inv = new DpInventory();
            var scope = site.Scope();
            var byNal = new Dictionary<string, DpDetailRow>(StringComparer.OrdinalIgnoreCase);
            Func<string, DpDetailRow> get = nal =>
            {
                DpDetailRow r;
                if (!byNal.TryGetValue(Key(nal), out r)) { r = new DpDetailRow { NalPath = Key(nal), Server = DpMonitorService.ServerFromNal(nal), SiteCode = "" }; byNal[Key(nal)] = r; }
                return r;
            };

            try
            {
                foreach (var o in site.Query(scope, "SELECT * FROM SMS_DistributionPointInfo"))
                {
                    string nal = o.Str("NALPath");
                    if (nal.Length == 0) continue;
                    var r = get(nal);
                    if (o.Str("ServerName").Length > 0) r.Server = o.Str("ServerName");
                    r.SiteCode = o.Str("SiteCode");
                    r.Description = o.Str("Description");
                    r.IsPull = WmiExt.ToBool(o.Prop("IsPullDP"));
                    r.IsPxe = WmiExt.ToBool(o.Prop("IsPXE"));
                    r.IsMulticast = WmiExt.ToBool(o.Prop("IsMulticast"));
                    r.Props.AddRange(o.Dump());
                }
            }
            catch (Exception ex) { inv.Notes.Add("DP listesi (SMS_DistributionPointInfo) okunamadı: " + ErrorText.Innermost(ex)); }
            ct.ThrowIfCancellationRequested();
            if (byNal.Count == 0)
            {
                try
                {
                    foreach (var o in site.Query(scope, "SELECT * FROM SMS_SystemResourceList WHERE RoleName = 'SMS Distribution Point'"))
                    {
                        var r = get(o.Str("NALPath"));
                        if (o.Str("ServerName").Length > 0) r.Server = o.Str("ServerName");
                        r.SiteCode = o.Str("SiteCode");
                        r.Props.AddRange(o.Dump());
                    }
                }
                catch (Exception ex) { inv.Notes.Add("DP rol listesi okunamadı: " + ErrorText.Innermost(ex)); }
            }

            try
            {
                foreach (var o in site.Query(scope, "SELECT * FROM SMS_DPStatusInfo"))
                {
                    string nal = o.Str("NALPath");
                    if (nal.Length == 0) continue;
                    var r = get(nal);
                    r.HasStatus = true;
                    r.Installed = WmiExt.ToInt(o.Prop("NumberInstalled"));
                    r.InProgress = WmiExt.ToInt(o.Prop("NumberInProgress"));
                    r.Failed = WmiExt.ToInt(o.Prop("NumberErrors"));
                    r.Unknown = WmiExt.ToInt(o.Prop("NumberUnknown"));
                    r.MessageState = WmiExt.ToInt(o.Prop("MessageState"));
                    r.LastStatus = WmiDate.Parse(o.Prop("LastStatusTime"));
                    if (o.Prop("IsPullDP") != null) r.IsPull = r.IsPull || WmiExt.ToBool(o.Prop("IsPullDP"));
                    if (o.Prop("IsPXE") != null) r.IsPxe = r.IsPxe || WmiExt.ToBool(o.Prop("IsPXE"));
                    if (o.Prop("IsMulticast") != null) r.IsMulticast = r.IsMulticast || WmiExt.ToBool(o.Prop("IsMulticast"));
                    foreach (var kv in o.Dump())
                        if (!r.Props.Any(x => string.Equals(x.Key, kv.Key, StringComparison.OrdinalIgnoreCase))) r.Props.Add(kv);
                }
            }
            catch (Exception ex) { inv.Notes.Add("DP durum özeti (SMS_DPStatusInfo) okunamadı: " + ErrorText.Innermost(ex)); }
            ct.ThrowIfCancellationRequested();

            var groups = new Dictionary<string, DpGroupRow>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var o in site.Query(scope, "SELECT * FROM SMS_DistributionPointGroup"))
                {
                    var g = new DpGroupRow { GroupId = o.Str("GroupID"), Name = o.Str("Name"), Description = o.Str("Description"), Members = WmiExt.ToInt(o.Prop("MemberCount")) };
                    if (g.GroupId.Length > 0) groups[g.GroupId] = g;
                }
            }
            catch (Exception ex) { inv.Notes.Add("DP grupları okunamadı: " + ErrorText.Innermost(ex)); }

            bool membersOk = false;
            try
            {
                foreach (var o in site.Query(scope, "SELECT GroupID, DPNALPath FROM SMS_DPGroupMembers"))
                {
                    DpGroupRow g;
                    if (!groups.TryGetValue(o.Str("GroupID"), out g)) continue;
                    string nal = Key(o.Str("DPNALPath"));
                    if (nal.Length == 0 || g.MemberNals.Contains(nal, StringComparer.OrdinalIgnoreCase)) continue;
                    g.MemberNals.Add(nal);
                    get(nal).GroupNames.Add(g.Name);
                }
                membersOk = true;
            }
            catch (Exception ex) { inv.Notes.Add("Grup üyelikleri (SMS_DPGroupMembers) okunamadı: " + ErrorText.Innermost(ex)); }

            foreach (var g in groups.Values)
            {
                if (membersOk) g.Members = g.MemberNals.Count;
                var mem = g.MemberNals.Select(n => byNal[n]).ToList();
                g.FailedMembers = mem.Count(m => m.Failed > 0);
                g.FailedContent = mem.Sum(m => m.Failed);
            }
            foreach (var r in byNal.Values) r.GroupNames.Sort(StringComparer.CurrentCultureIgnoreCase);
            inv.Dps = byNal.Values.OrderBy(r => r.Server, StringComparer.OrdinalIgnoreCase).ToList();
            inv.Groups = groups.Values.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return inv;
        }

        /// <summary>
        /// Bir DP'deki içerikler (SMS_PackageStatusDistPointsSummarizer). includeOk=false: yalnız Yüklendi DIŞINDAKİLER (hata / devam / kaldırma).
        /// Paket adları da doldurulur.
        /// </summary>
        public static List<DpStatusRow> ContentOnDp(SmsSite site, DpDetailRow dp, bool includeOk, CancellationToken ct)
        {
            var scope = site.Scope();
            string stateCond = includeOk ? "" : " AND State <> 0";
            List<ManagementObject> raw;
            try { raw = site.Query(scope, "SELECT * FROM SMS_PackageStatusDistPointsSummarizer WHERE ServerNALPath = '" + Wql.Escape(dp.NalPath) + "'" + stateCond); }
            catch (ManagementException)
            {
                // NAL yolu eşitliği sorun çıkarırsa: sunucu adıyla ara, NAL'ı burada eşle
                string like = Wql.Escape(dp.Server.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]"));
                raw = site.Query(scope, "SELECT * FROM SMS_PackageStatusDistPointsSummarizer WHERE ServerNALPath LIKE '%" + like + "%'" + stateCond)
                          .Where(o => string.Equals(Key(o.Str("ServerNALPath")), dp.NalPath, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            ct.ThrowIfCancellationRequested();
            var rows = raw.Select(o => new DpStatusRow
            {
                PackageId = o.Str("PackageID"),
                NalPath = o.Str("ServerNALPath"),
                Server = dp.Server,
                SiteCode = o.Str("SiteCode"),
                State = o.Prop("State") != null ? WmiExt.ToInt(o.Prop("State")) : -1,
                LastCopied = WmiDate.Parse(o.Prop("LastCopied")),
                SummaryDate = WmiDate.Parse(o.Prop("SummaryDate")),
                SourceVersion = WmiExt.ToInt(o.Prop("SourceVersion"))
            }).ToList();
            var names = PackageNames.Resolve(site, rows.Select(r => r.PackageId), scope);
            foreach (var r in rows) { string n; r.PackageName = names.TryGetValue(r.PackageId, out n) ? n : ""; }
            return rows.OrderByDescending(r => r.Kind == "fail").ThenBy(r => r.PackageName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    // =====================================================================
    //  PULL DP KAYNAKLARI (SQL'deki vPullDPFullmap karşılığı; salt okur)
    // =====================================================================

    /// <summary>Bir pull DP'nin bir kaynak DP'si (Rank: konsoldaki öncelik, 1 = ilk).</summary>
    public sealed class PullDpLink
    {
        public string PullServer { get; set; }
        public string PullNal { get; set; }
        public string SourceServer { get; set; }
        public string SourceNal { get; set; }
        public int Rank { get; set; }
        public string AllSources { get; set; }
        public string RankText { get { return Rank > 0 ? Rank.ToString(CultureInfo.InvariantCulture) : "-"; } }
    }

    /// <summary>Kaynak DP başına özet: kaç pull DP bu sunucudan içerik çekmeye çalışıyor.</summary>
    public sealed class PullSourceRow
    {
        public string SourceServer { get; set; }
        public string SourceNal { get; set; }
        public List<PullDpLink> Links { get; set; }
        public bool SourceIsPull { get; set; }
        public int Total { get { return Links.Count; } }
        public int Rank1 { get { return Links.Count(l => l.Rank == 1); } }
        public int OtherRank { get { return Links.Count(l => l.Rank != 1); } }
        public string TotalText { get { return Total + " pull DP"; } }
        public string Kind { get { return SourceIsPull ? "warn" : ""; } }
        public PullSourceRow() { Links = new List<PullDpLink>(); }
    }

    public sealed class PullDpMap
    {
        public List<PullDpLink> Links = new List<PullDpLink>();
        public List<string> PullWithoutSource = new List<string>();
        public int PullCount;
        public List<string> Notes = new List<string>();

        public List<PullSourceRow> BySource()
        {
            var pullServers = new HashSet<string>(Links.Select(l => l.PullServer), StringComparer.OrdinalIgnoreCase);
            return Links.GroupBy(l => l.SourceServer, StringComparer.OrdinalIgnoreCase).Select(g => new PullSourceRow
            {
                SourceServer = g.First().SourceServer,
                SourceNal = g.First().SourceNal,
                Links = g.OrderBy(l => l.Rank).ThenBy(l => l.PullServer, StringComparer.OrdinalIgnoreCase).ToList(),
                SourceIsPull = pullServers.Contains(g.Key)
            }).OrderByDescending(r => r.Total).ThenBy(r => r.SourceServer, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public static class PullDpService
    {
        /// <summary>
        /// Pull DP -> kaynak DP eşlemesi. Kaynak listesi, DP rolünün site ayarlarında (SMS_SCI_SysResUse, RoleName = 'SMS Distribution Point')
        /// "SourceDistributionPoints" ve "SourceDPRanks" listelerinde durur; bunlar tembel (lazy) alanlar olduğu için yalnız pull DP'ler için tek tek okunur.
        /// </summary>
        public static PullDpMap Load(SmsSite site, CancellationToken ct)
        {
            var map = new PullDpMap();
            var scope = site.Scope();
            HashSet<string> pullServers = null;
            try
            {
                pullServers = new HashSet<string>(site.Query(scope, "SELECT NALPath, ServerName, IsPullDP FROM SMS_DistributionPointInfo")
                    .Where(o => WmiExt.ToBool(o.Prop("IsPullDP")))
                    .Select(o => o.Str("ServerName").Length > 0 ? o.Str("ServerName") : DpMonitorService.ServerFromNal(o.Str("NALPath"))), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { map.Notes.Add("Pull DP listesi (SMS_DistributionPointInfo) okunamadı, tüm DP rolleri taranıyor: " + ErrorText.Innermost(ex)); }
            ct.ThrowIfCancellationRequested();

            var roles = site.Query(scope, "SELECT * FROM SMS_SCI_SysResUse WHERE RoleName = 'SMS Distribution Point'");
            foreach (var o in roles)
            {
                ct.ThrowIfCancellationRequested();
                string nal = o.Str("NALPath");
                string server = o.Str("NetworkOSPath").TrimStart('\\');
                if (server.Length == 0) server = DpMonitorService.ServerFromNal(nal);
                if (pullServers != null && !pullServers.Contains(server)) continue;
                try { o.Get(); }
                catch (Exception ex) { map.Notes.Add(server + ": ayrıntı okunamadı (" + ErrorText.Innermost(ex) + ")"); continue; }
                var lists = o.Prop("PropLists") as ManagementBaseObject[];
                string[] sources = null, ranks = null;
                if (lists != null)
                    foreach (var l in lists)
                    {
                        string name = l.Str("PropertyListName");
                        if (string.Equals(name, "SourceDistributionPoints", StringComparison.OrdinalIgnoreCase)) sources = l.Prop("Values") as string[];
                        else if (string.Equals(name, "SourceDPRanks", StringComparison.OrdinalIgnoreCase)) ranks = l.Prop("Values") as string[];
                    }
                if (pullServers == null && (sources == null || sources.Length == 0)) continue;   // pull DP değil
                map.PullCount++;
                if (sources == null || sources.Length == 0) { map.PullWithoutSource.Add(server); continue; }
                string all = string.Join(", ", sources.Select(DpMonitorService.ServerFromNal));
                for (int i = 0; i < sources.Length; i++)
                {
                    int rank = 0;
                    if (ranks != null && i < ranks.Length) int.TryParse(ranks[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out rank);
                    map.Links.Add(new PullDpLink
                    {
                        PullServer = server, PullNal = nal,
                        SourceNal = sources[i], SourceServer = DpMonitorService.ServerFromNal(sources[i]),
                        Rank = rank, AllSources = all
                    });
                }
            }
            if (pullServers != null)
                foreach (var s in pullServers.Where(s => !map.Links.Any(l => string.Equals(l.PullServer, s, StringComparison.OrdinalIgnoreCase)) && !map.PullWithoutSource.Contains(s, StringComparer.OrdinalIgnoreCase)))
                    if (!roles.Any(o => string.Equals(o.Str("NetworkOSPath").TrimStart('\\'), s, StringComparison.OrdinalIgnoreCase))) map.Notes.Add(s + ": DP rol kaydı bulunamadı");
            return map;
        }
    }

    // =====================================================================
    //  REDIST: hatalı DP'leri yeniden dağıt (redist.exe karşılığı)
    // =====================================================================

    /// <summary>Paket ID -> ad (SMS_PackageBaseClass; yoksa SMS_ObjectContentInfo). Site bazında önbellekli; okunamazsa boş döner.</summary>
    public static class PackageNames
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Cache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static Dictionary<string, string> Resolve(SmsSite site, IEnumerable<string> ids, ManagementScope scope = null)
        {
            var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var want = (ids ?? Enumerable.Empty<string>()).Where(DpMonitorService.IsPackageId).Select(x => x.ToUpperInvariant()).Distinct().ToList();
            var missing = new List<string>();
            foreach (var id in want)
            {
                string n;
                if (Cache.TryGetValue(site.SiteCode + "|" + id, out n)) res[id] = n; else missing.Add(id);
            }
            if (missing.Count == 0) return res;
            try
            {
                scope = scope ?? site.Scope();
                foreach (var chunk in Wql.Chunk(missing, 40))
                    foreach (var o in site.Query(scope, "SELECT PackageID, Name FROM SMS_PackageBaseClass WHERE " + Wql.OrClause(chunk, "PackageID")))
                        Put(res, site, o.Str("PackageID"), o.Str("Name"));
                var rest = missing.Where(id => !res.ContainsKey(id)).ToList();
                foreach (var chunk in Wql.Chunk(rest, 40))
                    foreach (var o in site.Query(scope, "SELECT PackageID, SoftwareName FROM SMS_ObjectContentInfo WHERE " + Wql.OrClause(chunk, "PackageID")))
                        Put(res, site, o.Str("PackageID"), o.Str("SoftwareName"));
            }
            catch (Exception) { }
            return res;
        }

        private static void Put(Dictionary<string, string> res, SmsSite site, string id, string name)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            res[id] = name;
            Cache[site.SiteCode + "|" + id] = name;
        }

        /// <summary>"Ad (ID)"; ad yoksa ID.</summary>
        public static string Label(IDictionary<string, string> names, string id)
        {
            string n;
            return names != null && id != null && names.TryGetValue(id, out n) && !string.IsNullOrEmpty(n) ? n + " (" + id + ")" : id;
        }
    }

    public sealed class RedistResult
    {
        public int FailedFound;
        public int Redistributed;
        public int Errors;
    }

    public static class DpRedistService
    {
        public const string LogArea = "Redist";

        /// <summary>Paketin "Yükleme başarısız" (State = 3) DP'leri.</summary>
        public static List<DpStatusRow> FailedDps(SmsSite site, string packageId, ManagementScope scope = null)
        {
            return DpMonitorService.GetStatuses(site, packageId, scope).Where(r => r.State == 3).ToList();
        }

        /// <summary>
        /// Verilen DP'lerde paketi yeniden dağıtır: SMS_DistributionPoint.RefreshNow = true + Put (konsoldaki "Redistribute").
        /// dryRun: yalnız günlüğe yazar. log: her satır için (iş parçacığından çağrılır).
        /// </summary>
        public static RedistResult Redistribute(SmsSite site, string packageId, IList<DpStatusRow> dps, bool dryRun, Action<string, bool> log, CancellationToken ct,
            ManagementScope scope = null, string label = null)
        {
            string P = string.IsNullOrEmpty(label) ? packageId : label;   // günlükte paket adı (ID)
            var res = new RedistResult { FailedFound = dps.Count };
            if (dps.Count == 0) return res;
            scope = scope ?? site.Scope();
            var objs = site.Query(scope, "SELECT * FROM SMS_DistributionPoint WHERE PackageID = '" + Wql.Escape(packageId.ToUpperInvariant()) + "'");
            foreach (var d in dps)
            {
                ct.ThrowIfCancellationRequested();
                var o = objs.FirstOrDefault(x => string.Equals(x.Str("ServerNALPath"), d.NalPath, StringComparison.OrdinalIgnoreCase));
                if (o == null)
                {
                    res.Errors++;
                    log(P + " · " + d.Server + ": SMS_DistributionPoint kaydı bulunamadı (paket bu DP'ye atanmamış olabilir)", false);
                    continue;
                }
                if (dryRun)
                {
                    res.Redistributed++;
                    log("[DRY-RUN] " + P + " · " + d.Server + " yeniden dağıtılacaktı", true);
                    continue;
                }
                try
                {
                    o.Get();   // tembel (lazy) alanlar da yüklensin: Put eksik nesne yazmasın
                    o["RefreshNow"] = true;
                    o.Put();
                    res.Redistributed++;
                    log(P + " · " + d.Server + " sunucusu için yeniden dağıtıldı (redist)", true);
                }
                catch (Exception ex)
                {
                    res.Errors++;
                    log(P + " · " + d.Server + ": redist başarısız — " + ErrorText.Innermost(ex), false);
                }
            }
            return res;
        }

        public static List<string> ParsePackages(string text)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return (text ?? "").Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0 && seen.Add(x)).ToList();
        }
    }

    // =====================================================================
    //  DP'YE / DP GRUBUNA EKLEME (SccmPackageDistributor karşılığı)
    // =====================================================================

    public sealed class DpAddResult
    {
        public int Added;
        public int Skipped;
        public int Errors;
        public string Summary { get { return Added + " eklendi, " + Skipped + " zaten ekliydi, " + Errors + " hata"; } }
    }

    public static class DpDistributorService
    {
        public const string LogArea = "DpEkleme";

        public static List<DpGroupInfo> LoadGroups(SmsSite site)
        {
            return site.Query("SELECT * FROM SMS_DistributionPointGroup").Select(o => new DpGroupInfo
            {
                GroupId = o.Str("GroupID"),
                Name = o.Str("Name"),
                MemberCount = WmiExt.ToInt(o.Prop("MemberCount")),
                Description = o.Str("Description")
            }).Where(g => g.GroupId.Length > 0).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static List<DpInfo> LoadDps(SmsSite site)
        {
            var list = new List<DpInfo>();
            try
            {
                list = site.Query("SELECT * FROM SMS_DistributionPointInfo").Select(o => new DpInfo
                {
                    Server = o.Str("ServerName"),
                    NalPath = o.Str("NALPath"),
                    SiteCode = o.Str("SiteCode"),
                    IsPullDp = WmiExt.ToBool(o.Prop("IsPullDP"))
                }).ToList();
            }
            catch (Exception) { list.Clear(); }
            if (list.Count == 0)   // yedek: rol listesi
                list = site.Query("SELECT * FROM SMS_SystemResourceList WHERE RoleName = 'SMS Distribution Point'").Select(o => new DpInfo
                {
                    Server = o.Str("ServerName"),
                    NalPath = o.Str("NALPath"),
                    SiteCode = o.Str("SiteCode")
                }).ToList();
            foreach (var d in list) if (d.Server.Length == 0) d.Server = DpMonitorService.ServerFromNal(d.NalPath);
            return list.Where(d => d.NalPath.Length > 0).GroupBy(d => d.NalPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                       .OrderBy(d => d.Server, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Görevi çalıştırır (arayüzden "Şimdi çalıştır" ya da Görev Zamanlayıcı'dan). Zaten ekli olanlar atlanır.</summary>
        public static DpAddResult Execute(SmsSite site, DpTask task, bool dryRun, Action<string, bool> log, CancellationToken ct)
        {
            var res = new DpAddResult();
            var scope = site.Scope();
            var pkgs = task.PackageIds.Where(DpMonitorService.IsPackageId).Select(p => p.ToUpperInvariant()).Distinct().ToList();
            if (pkgs.Count == 0) throw new InvalidOperationException("Görevde geçerli Paket ID yok.");
            if (task.Targets.Count == 0) throw new InvalidOperationException("Görevde hedef (DP / DP grubu) yok.");
            // günlükte paket adı görünsün: görevde saklı adlar + SCCM'den güncel adlar
            var names = new Dictionary<string, string>(task.PackageNames ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in PackageNames.Resolve(site, pkgs, scope)) names[kv.Key] = kv.Value;
            Func<string, string> L = id => PackageNames.Label(names, id);

            if (task.TargetKind == DpTask.KindGroup)
            {
                foreach (var g in task.Targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var grp = site.Query(scope, "SELECT * FROM SMS_DistributionPointGroup WHERE GroupID = '" + Wql.Escape(g.Id) + "'").FirstOrDefault();
                    if (grp == null) { res.Errors++; log("DP grubu bulunamadı: " + g.Name + " (" + g.Id + ")", false); continue; }
                    var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        foreach (var o in site.Query(scope, "SELECT PkgID FROM SMS_DPGroupPackages WHERE GroupID = '" + Wql.Escape(g.Id) + "'")) existing.Add(o.Str("PkgID"));
                    }
                    catch (Exception) { }   // sınıf yoksa hepsi eklenmeye çalışılır
                    var todo = pkgs.Where(p => !existing.Contains(p)).ToList();
                    foreach (var p in pkgs.Where(existing.Contains)) { res.Skipped++; log(L(p) + " zaten '" + g.Name + "' grubunda", true); }
                    if (todo.Count == 0) continue;
                    if (dryRun) { res.Added += todo.Count; log("[DRY-RUN] '" + g.Name + "' grubuna eklenecekti: " + string.Join(", ", todo.Select(L)), true); continue; }
                    try
                    {
                        var inp = grp.GetMethodParameters("AddPackages");
                        inp["PackageIDs"] = todo.ToArray();
                        var outp = grp.InvokeMethod("AddPackages", inp, null);
                        long rv = WmiExt.ToLong(outp != null ? outp.Prop("ReturnValue") : null) ?? 0;
                        if (rv != 0) { res.Errors += todo.Count; log("'" + g.Name + "' AddPackages ReturnValue " + rv + " (" + string.Join(", ", todo.Select(L)) + ")", false); }
                        else { res.Added += todo.Count; log("'" + g.Name + "' DP grubuna eklendi: " + string.Join(", ", todo.Select(L)), true); }
                    }
                    catch (Exception ex) { res.Errors += todo.Count; log("'" + g.Name + "' grubuna eklenemedi: " + ErrorText.Innermost(ex), false); }
                }
                return res;
            }

            foreach (var p in pkgs)
            {
                ct.ThrowIfCancellationRequested();
                var pkg = site.Query(scope, "SELECT * FROM SMS_PackageBaseClass WHERE PackageID = '" + Wql.Escape(p) + "'").FirstOrDefault();
                if (pkg == null) { res.Errors += task.Targets.Count; log("Paket bulunamadı: " + L(p), false); continue; }
                var existing = new HashSet<string>(site.Query(scope, "SELECT ServerNALPath FROM SMS_DistributionPoint WHERE PackageID = '" + Wql.Escape(p) + "'")
                                                         .Select(o => o.Str("ServerNALPath")), StringComparer.OrdinalIgnoreCase);
                var todo = task.Targets.Where(t => !existing.Contains(t.Id)).ToList();
                foreach (var t in task.Targets.Where(t => existing.Contains(t.Id))) { res.Skipped++; log(L(p) + " zaten " + t.Name + " DP'sinde", true); }
                if (todo.Count == 0) continue;
                if (dryRun) { res.Added += todo.Count; log("[DRY-RUN] " + L(p) + " eklenecekti: " + string.Join(", ", todo.Select(t => t.Name)), true); continue; }
                try
                {
                    var inp = pkg.GetMethodParameters("AddDistributionPoints");
                    inp["SiteCode"] = todo.Select(t => string.IsNullOrEmpty(t.SiteCode) ? site.SiteCode : t.SiteCode).ToArray();
                    inp["NALPath"] = todo.Select(t => t.Id).ToArray();
                    var outp = pkg.InvokeMethod("AddDistributionPoints", inp, null);
                    long rv = WmiExt.ToLong(outp != null ? outp.Prop("ReturnValue") : null) ?? 0;
                    if (rv != 0) { res.Errors += todo.Count; log(L(p) + " AddDistributionPoints ReturnValue " + rv, false); }
                    else { res.Added += todo.Count; log(L(p) + " DP'lere eklendi: " + string.Join(", ", todo.Select(t => t.Name)), true); }
                }
                catch (Exception ex) { res.Errors += todo.Count; log(L(p) + " DP'lere eklenemedi: " + ErrorText.Innermost(ex), false); }
            }
            return res;
        }
    }

    // =====================================================================
    //  Windows Görev Zamanlayıcı (schtasks.exe + XML; yerel, ağ / ek kütüphane yok)
    // =====================================================================

    public static class DpTaskScheduler
    {
        public const string Arg = "--dp-task";

        public static string TaskName(string id) { return "SccmTool_DP_" + id.Substring(0, 12); }

        private static string SchTasks { get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); } }

        private static int RunSchTasks(string args, out string output)
        {
            var psi = new ProcessStartInfo(SchTasks, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                StandardErrorEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } output = "schtasks yanıt vermedi"; return -1; }
                output = (o + " " + e).Trim();
                return p.ExitCode;
            }
        }

        private static string X(string s) { return SecurityElement.Escape(s ?? ""); }

        public static string BuildXml(DpTask t, string exePath)
        {
            var start = t.StartTime ?? DateTime.Now.AddMinutes(5);
            string sb = start.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            string trigger = t.Mode == DpTask.ModeDaily
                ? "<CalendarTrigger><StartBoundary>" + sb + "</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>"
                : "<TimeTrigger><StartBoundary>" + sb + "</StartBoundary><Enabled>true</Enabled>" +
                  (t.Mode == DpTask.ModeHours ? "<Repetition><Interval>PT" + t.IntervalHours.ToString(CultureInfo.InvariantCulture) + "H</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>" : "") +
                  "</TimeTrigger>";
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                   "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                   "<RegistrationInfo><Author>" + X(user) + "</Author><Description>" + X("SccmTool DP ekleme: " + t.PackagesText + " -> " + t.TargetText) + "</Description></RegistrationInfo>" +
                   "<Triggers>" + trigger + "</Triggers>" +
                   "<Principals><Principal id=\"Author\"><UserId>" + X(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                   "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                   "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>" +
                   "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>" +
                   "<ExecutionTimeLimit>PT2H</ExecutionTimeLimit><Priority>7</Priority></Settings>" +
                   "<Actions Context=\"Author\"><Exec><Command>" + X(exePath) + "</Command><Arguments>" + Arg + " " + t.Id + "</Arguments></Exec></Actions>" +
                   "</Task>";
        }

        /// <summary>Görevi (yeniden) oluşturur. Hata metni ya da null.</summary>
        public static string Register(DpTask t, string exePath)
        {
            if (!DpTask.IsValidId(t.Id)) return "Geçersiz görev kimliği";
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return "Uygulama yolu bulunamadı: " + exePath;
            string tmp = Path.Combine(Path.GetTempPath(), "SccmTool_DP_" + t.Id + ".xml");
            try
            {
                File.WriteAllText(tmp, BuildXml(t, exePath), Encoding.Unicode);
                string o;
                int rc = RunSchTasks("/Create /TN \"" + TaskName(t.Id) + "\" /XML \"" + tmp + "\" /F", out o);
                return rc == 0 ? null : "schtasks /Create çıkış kodu " + rc + ": " + o;
            }
            catch (Exception ex) { return ErrorText.Innermost(ex); }
            finally { try { File.Delete(tmp); } catch { } }
        }

        public static string Delete(string id)
        {
            if (!DpTask.IsValidId(id)) return "Geçersiz görev kimliği";
            try
            {
                string o;
                if (!Exists(id)) return null;
                int rc = RunSchTasks("/Delete /TN \"" + TaskName(id) + "\" /F", out o);
                return rc == 0 ? null : "schtasks /Delete çıkış kodu " + rc + ": " + o;
            }
            catch (Exception ex) { return ErrorText.Innermost(ex); }
        }

        public static bool Exists(string id)
        {
            if (!DpTask.IsValidId(id)) return false;
            try { string o; return RunSchTasks("/Query /TN \"" + TaskName(id) + "\"", out o) == 0; }
            catch { return false; }
        }

        public static string RunNow(string id)
        {
            if (!DpTask.IsValidId(id)) return "Geçersiz görev kimliği";
            try { string o; int rc = RunSchTasks("/Run /TN \"" + TaskName(id) + "\"", out o); return rc == 0 ? null : "schtasks /Run çıkış kodu " + rc + ": " + o; }
            catch (Exception ex) { return ErrorText.Innermost(ex); }
        }
    }
}
