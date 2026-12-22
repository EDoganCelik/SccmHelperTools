using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;

namespace SccmTool.Core
{
    /// <summary>SMS_DeploymentSummary satırı (konsoldaki Monitoring > Deployments listesi).</summary>
    public sealed class DeploymentSummaryRow
    {
        public int FeatureType { get; set; }
        public string SoftwareName { get; set; }
        public string ProgramName { get; set; }
        public string CollectionId { get; set; }
        public string CollectionName { get; set; }
        public string DeploymentId { get; set; }
        public uint AssignmentId { get; set; }
        public string PackageId { get; set; }
        public uint CiId { get; set; }
        public int Intent { get; set; }
        public int Success { get; set; }
        public int InProgress { get; set; }
        public int Error { get; set; }
        public int Unknown { get; set; }
        public int Other { get; set; }
        public int Targeted { get; set; }
        public DateTime? DeploymentTime { get; set; }
        public DateTime? Deadline { get; set; }
        public DateTime? SummarizationTime { get; set; }

        public DeploymentSummaryRow() { SoftwareName = ""; ProgramName = ""; CollectionId = ""; CollectionName = ""; DeploymentId = ""; PackageId = ""; }

        public string DeploymentTimeText { get { return Fmt(DeploymentTime); } }
        public string DeadlineText { get { return Fmt(Deadline); } }
        public string SummarizationText { get { return Fmt(SummarizationTime); } }
        private static string Fmt(DateTime? d) { return d.HasValue ? d.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : ""; }
        public string TypeText { get { return DeploymentMonitorService.FeatureText(FeatureType); } }
        public string IntentText { get { return Intent == 1 ? "Zorunlu" : Intent == 2 ? "İsteğe bağlı" : Intent == 3 ? "Simülasyon" : Intent.ToString(CultureInfo.InvariantCulture); } }
        public string Name { get { return SoftwareName + (ProgramName.Length > 0 && FeatureType == 2 ? " / " + ProgramName : ""); } }
        /// <summary>Uygulama / güncelleme / baseline / ilke: AssignmentID ile; paket ve Task Sequence: Deployment (reklam) ID ile özetlenir.</summary>
        public bool CanSummarize
        {
            get
            {
                return FeatureType == 2 || FeatureType == 7 ? DeploymentId.Length > 0
                     : (FeatureType == 1 || FeatureType == 5 || FeatureType == 6 || FeatureType == 11) && AssignmentId != 0;
            }
        }
        public bool CanDrill { get { return FeatureType == 1 || FeatureType == 2 || FeatureType == 5 || FeatureType == 7; } }
        /// <summary>Başarı yüzdesi (hedeflenen = 0 ise boş).</summary>
        public string SuccessPct
        {
            get
            {
                int t = Targeted > 0 ? Targeted : Success + InProgress + Error + Unknown + Other;
                return t > 0 ? ((int)Math.Round(100.0 * Success / t)).ToString(CultureInfo.InvariantCulture) + "%" : "";
            }
        }
        /// <summary>ok | warn | fail (satır rengi).</summary>
        public string Kind { get { return Error > 0 ? "fail" : InProgress > 0 || Unknown > 0 ? "warn" : Success > 0 ? "ok" : ""; } }
    }

    public sealed class SummarizeResult
    {
        /// <summary>Yeniden özetlenen dağıtımların güncel satırları.</summary>
        public List<DeploymentSummaryRow> Fresh = new List<DeploymentSummaryRow>();
        /// <summary>İsteği gönderilmiş ama özeti süre içinde yenilenmemiş Deployment ID'ler.</summary>
        public List<string> Waiting = new List<string>();
        public Dictionary<string, string> Errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Bir dağıtımda tek cihazın durumu (Monitoring > Deployment Status sekmeleri).</summary>
    public sealed class DeploymentAssetRow
    {
        public string Device { get; set; }
        public uint ResourceId { get; set; }
        public string User { get; set; }
        /// <summary>1 Başarılı, 2 Devam ediyor, 3 Gereksinim karşılanmadı, 4 Bilinmiyor, 5 Hata.</summary>
        public int Status { get; set; }
        public string Detail { get; set; }
        public string ErrorCode { get; set; }
        public DateTime? Time { get; set; }
        // cihaz aramasında hangi dağıtım
        public string DeploymentName { get; set; }
        public string DeploymentType { get; set; }
        public string CollectionName { get; set; }
        public string DeploymentKey { get; set; }

        public DeploymentAssetRow() { Device = ""; User = ""; Detail = ""; ErrorCode = ""; DeploymentName = ""; DeploymentType = ""; CollectionName = ""; DeploymentKey = ""; }

        public string StatusText { get { return DeploymentMonitorService.StatusText(Status); } }
        public string Kind { get { return Status == 1 ? "ok" : Status == 5 ? "fail" : Status == 2 || Status == 4 ? "warn" : ""; } }
        public string TimeText { get { return Time.HasValue ? Time.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : ""; } }
    }

    /// <summary>
    /// Dağıtım izleme — dağıtımlara dokunmaz (yalnız istenirse özet sayıları yeniden hesaplatılır). Konsolun Monitoring > Deployments ekranının kullandığı SMS Provider sınıfları:
    ///  özet: SMS_DeploymentSummary (FeatureType 1 Uygulama, 2 Paket/Program, 5 Güncelleme, 6 Baseline, 7 Task Sequence)
    ///  cihaz ayrıntısı: SMS_AppDeploymentAssetDetails (+ SMS_AppDeploymentErrorAssetDetails hata kodu),
    ///                   SMS_SUMDeploymentAssetDetails, SMS_ClassicDeploymentAssetDetails (yoksa SMS_ClientAdvertisementStatus).
    /// </summary>
    public static class DeploymentMonitorService
    {
        public static string FeatureText(int f)
        {
            switch (f)
            {
                case 1: return "Uygulama";
                case 2: return "Paket";
                case 3: return "Mobil program";
                case 4: return "Script";
                case 5: return "Güncelleme grubu";
                case 6: return "Baseline";
                case 7: return "Task Sequence";
                case 8: return "İçerik dağıtımı";
                case 11: return "Yapılandırma ilkesi";
                default: return "Tür " + f.ToString(CultureInfo.InvariantCulture);
            }
        }

        public static string StatusText(int s)
        {
            switch (s)
            {
                case 1: return "Başarılı";
                case 2: return "Devam ediyor";
                case 3: return "Gereksinim karşılanmadı";
                case 4: return "Bilinmiyor";
                case 5: return "Hata";
                default: return "Bilinmiyor";
            }
        }

        public const int MinQueryLength = 2;

        /// <summary>
        /// Arama metnine uyan dağıtım özetleri (TÜM dağıtımlar çekilmez; süzme SMS Provider tarafında, WQL ile yapılır).
        /// Eşleşme: yazılım / güncelleme grubu adı, program adı ya da koleksiyon adı İÇERİR; veya
        /// Koleksiyon ID / Deployment ID / Paket ID / Assignment ID TAM eşit.
        /// </summary>
        public static List<DeploymentSummaryRow> GetSummaries(SmsSite site, string query)
        {
            string q = (query ?? "").Trim();
            if (q.Length < MinQueryLength) throw new ArgumentException("Arama metni en az " + MinQueryLength + " karakter olmalı.");
            string like = Wql.Escape(LikeEscape(q));
            string eq = Wql.Escape(q);
            var where = new List<string>
            {
                "SoftwareName LIKE '%" + like + "%'",
                "CollectionName LIKE '%" + like + "%'",
                "ProgramName LIKE '%" + like + "%'",
                "CollectionID = '" + eq + "'",
                "DeploymentID = '" + eq + "'",
                "PackageID = '" + eq + "'"
            };
            uint n;
            if (uint.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out n)) where.Add("AssignmentID = " + n.ToString(CultureInfo.InvariantCulture));
            return site.Query("SELECT * FROM SMS_DeploymentSummary WHERE " + string.Join(" OR ", where)).Consume().Select(MapSummary).ToList();
        }

        private static DeploymentSummaryRow MapSummary(ManagementObject o)
        {
            return new DeploymentSummaryRow
            {
                FeatureType = WmiExt.ToInt(o.Prop("FeatureType")),
                SoftwareName = FirstNonEmpty(o.Str("SoftwareName"), o.Str("ApplicationName"), o.Str("PackageID")),
                ProgramName = o.Str("ProgramName"),
                CollectionId = o.Str("CollectionID"),
                CollectionName = o.Str("CollectionName"),
                DeploymentId = o.Str("DeploymentID"),
                AssignmentId = (uint)(WmiExt.ToLong(o.Prop("AssignmentID")) ?? 0),
                PackageId = o.Str("PackageID"),
                CiId = (uint)(WmiExt.ToLong(o.Prop("CI_ID")) ?? 0),
                Intent = WmiExt.ToInt(o.Prop("DeploymentIntent")),
                Success = WmiExt.ToInt(o.Prop("NumberSuccess")),
                InProgress = WmiExt.ToInt(o.Prop("NumberInProgress")),
                Error = WmiExt.ToInt(o.Prop("NumberErrors")),
                Unknown = WmiExt.ToInt(o.Prop("NumberUnknown")),
                Other = WmiExt.ToInt(o.Prop("NumberOther")),
                Targeted = WmiExt.ToInt(o.Prop("NumberTargeted")),
                DeploymentTime = WmiDate.Parse(o.Prop("DeploymentTime")),
                Deadline = WmiDate.Parse(o.Prop("EnforcementDeadline")),
                SummarizationTime = WmiDate.Parse(o.Prop("SummarizationTime"))
            };
        }

        // ---------- özetlemeyi çalıştır (konsoldaki "Run Summarization") ----------

        /// <summary>
        /// SCCM'den bu dağıtımın özet sayılarını yeniden hesaplamasını ister: SMS_DeploymentSummary.UpdateDeployment(AssignmentID) ya da
        /// paket / Task Sequence için UpdateClassicDeployment(OfferID). Dağıtımın ayarları ve istemciler DEĞİŞMEZ.
        /// </summary>
        public static void RequestSummarization(SmsSite site, ManagementScope scope, DeploymentSummaryRow d)
        {
            if (!d.CanSummarize) throw new NotSupportedException(d.TypeText + " dağıtımları için özetleme isteği desteklenmiyor.");
            bool classic = d.FeatureType == 2 || d.FeatureType == 7;
            string method = classic ? "UpdateClassicDeployment" : "UpdateDeployment";
            var args = new Dictionary<string, object> { { classic ? "OfferID" : "AssignmentID", classic ? (object)d.DeploymentId : d.AssignmentId } };
            using (var o = WmiConnector.InvokeClassMethod(scope, "SMS_DeploymentSummary", method, args))
            {
                var rv = o != null ? WmiExt.ToLong(o.Prop("ReturnValue")) : null;
                if (rv.HasValue && rv.Value != 0) throw new InvalidOperationException(method + " ReturnValue=" + rv.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>Verilen Deployment ID'lerin güncel özetleri.</summary>
        public static List<DeploymentSummaryRow> GetSummariesById(SmsSite site, ManagementScope scope, IList<string> deploymentIds)
        {
            var list = new List<DeploymentSummaryRow>();
            foreach (var part in Wql.Chunk(deploymentIds, 40))
                list.AddRange(site.Query(scope, "SELECT * FROM SMS_DeploymentSummary WHERE " + Wql.OrClause(part, "DeploymentID")).Consume().Select(MapSummary));
            return list;
        }

        /// <summary>
        /// İstekleri gönderir, sonra özetleme zamanı (SummarizationTime) değişene kadar bekler. Süre dolarsa kalanlar Waiting'e yazılır:
        /// istek kabul edilmiştir, SCCM hesaplamayı henüz bitirmemiştir.
        /// </summary>
        public static SummarizeResult Summarize(SmsSite site, IList<DeploymentSummaryRow> rows, TimeSpan maxWait, System.Threading.CancellationToken ct)
        {
            var res = new SummarizeResult();
            var scope = site.Scope();
            var before = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in GetSummariesById(site, scope, rows.Select(x => x.DeploymentId).ToList())) before[r.DeploymentId] = r.SummarizationTime;
            foreach (var d in rows)
            {
                ct.ThrowIfCancellationRequested();
                try { RequestSummarization(site, scope, d); res.Waiting.Add(d.DeploymentId); }
                catch (Exception ex) { res.Errors[d.DeploymentId] = ErrorText.Innermost(ex); }
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (res.Waiting.Count > 0 && sw.Elapsed < maxWait)
            {
                if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) break;   // iptal: istekler gönderildi, yalnız bekleme biter
                List<DeploymentSummaryRow> now;
                try { now = GetSummariesById(site, scope, res.Waiting); } catch { continue; }
                foreach (var n in now)
                {
                    DateTime? old;
                    before.TryGetValue(n.DeploymentId, out old);
                    if (!n.SummarizationTime.HasValue || n.SummarizationTime == old) continue;
                    res.Fresh.Add(n);
                    res.Waiting.RemoveAll(x => string.Equals(x, n.DeploymentId, StringComparison.OrdinalIgnoreCase));
                }
            }
            return res;
        }

        /// <summary>WQL LIKE joker karakterleri (%, _, [) metin olarak aranır.</summary>
        private static string LikeEscape(string s) { return s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]"); }

        /// <summary>
        /// Seçili dağıtımın cihaz bazlı durumu. includeSuccess=false: başarılı cihazlar SMS Provider tarafında süzülür
        /// (WHERE ... AND StatusType &lt;&gt; 1) — binlerce başarılı cihazlı dağıtımda sorgu ve aktarım çok kısalır.
        /// </summary>
        public static List<DeploymentAssetRow> GetAssets(SmsSite site, DeploymentSummaryRow d, bool includeSuccess = true)
        {
            var scope = site.Scope();
            List<DeploymentAssetRow> rows;
            switch (d.FeatureType)
            {
                case 1: rows = AppAssets(site, scope, "AssignmentID = " + d.AssignmentId.ToString(CultureInfo.InvariantCulture), d.AssignmentId, includeSuccess); break;
                case 5: rows = SumAssets(site, scope, "AssignmentID = " + d.AssignmentId.ToString(CultureInfo.InvariantCulture), includeSuccess); break;
                case 2:
                case 7: rows = ClassicAssets(site, scope, d.DeploymentId, null, includeSuccess); break;
                default:
                    throw new NotSupportedException(d.TypeText + " dağıtımları için cihaz ayrıntısı bu ekranda desteklenmiyor (yalnız özet sayıları).");
            }
            // sunucu süzmesi bir sürümde desteklenmediyse (yedek sorgu) aynı kural burada da uygulanır
            if (!includeSuccess) rows.RemoveAll(r => r.Status == 1);
            return rows;
        }

        /// <summary>
        /// Süzgeçli sorgu: önce "WHERE (where) AND exclude"; sınıf bu alanı / sorguyu desteklemezse (InvalidQuery / InvalidProperty)
        /// süzgeçsiz sorguya düşer (satırlar sonra GetAssets'te süzülür). exclude null: süzgeç yok.
        /// </summary>
        private static List<ManagementObject> QueryExcluding(SmsSite site, ManagementScope scope, string cls, string where, string exclude)
        {
            string sql = "SELECT * FROM " + cls + " WHERE ";
            if (exclude == null) return site.Query(scope, sql + where);
            try { return site.Query(scope, sql + "(" + where + ") AND " + exclude); }
            catch (ManagementException ex)
            {
                if (ex.ErrorCode != ManagementStatus.InvalidQuery && ex.ErrorCode != ManagementStatus.InvalidProperty &&
                    ex.ErrorCode != ManagementStatus.NotSupported && ex.ErrorCode != ManagementStatus.InvalidParameter) throw;
                return site.Query(scope, sql + where);
            }
        }

        /// <summary>Bir cihazın TÜM dağıtımlardaki durumu (uygulama + güncelleme + paket / TS). Hata olan sınıf atlanır, notlara yazılır.</summary>
        public static List<DeploymentAssetRow> FindDevice(SmsSite site, string device, IList<DeploymentSummaryRow> summaries, List<string> notes)
        {
            var scope = site.Scope();
            string name = HostName.Short(device);
            var res = new List<DeploymentAssetRow>();
            var byAssign = new Dictionary<uint, DeploymentSummaryRow>();
            var byDeployId = new Dictionary<string, DeploymentSummaryRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in summaries ?? new List<DeploymentSummaryRow>())
            {
                if (s.AssignmentId != 0 && (s.FeatureType == 1 || s.FeatureType == 5) && !byAssign.ContainsKey(s.AssignmentId)) byAssign[s.AssignmentId] = s;
                if (s.DeploymentId.Length > 0 && !byDeployId.ContainsKey(s.DeploymentId)) byDeployId[s.DeploymentId] = s;
            }
            Action<DeploymentAssetRow, DeploymentSummaryRow, string> label = (r, s, fallback) =>
            {
                if (s != null) { r.DeploymentName = s.Name; r.DeploymentType = s.TypeText; r.CollectionName = s.CollectionName; }
                else if (r.DeploymentName.Length == 0) r.DeploymentName = fallback;
            };

            try
            {
                foreach (var t in AppAssetsRaw(site, scope, "MachineName = '" + Wql.Escape(name) + "'"))
                {
                    DeploymentSummaryRow s; byAssign.TryGetValue(t.Item2, out s);
                    t.Item1.DeploymentKey = "A|" + t.Item2.ToString(CultureInfo.InvariantCulture);
                    if (t.Item1.DeploymentType.Length == 0) t.Item1.DeploymentType = "Uygulama";
                    label(t.Item1, s, "Uygulama (AssignmentID " + t.Item2 + ")");
                    res.Add(t.Item1);
                }
            }
            catch (Exception ex) { notes.Add("Uygulamalar okunamadı: " + ex.Message); }

            try
            {
                foreach (var o in site.Query(scope, "SELECT * FROM SMS_SUMDeploymentAssetDetails WHERE DeviceName = '" + Wql.Escape(name) + "'"))
                {
                    var r = SumRow(o);
                    uint aid = (uint)(WmiExt.ToLong(o.Prop("AssignmentID")) ?? 0);
                    DeploymentSummaryRow s; byAssign.TryGetValue(aid, out s);
                    r.DeploymentKey = "A|" + aid.ToString(CultureInfo.InvariantCulture);
                    r.DeploymentType = "Güncelleme grubu";
                    label(r, s, FirstNonEmpty(o.Str("AssignmentName"), "Güncelleme (AssignmentID " + aid + ")"));
                    res.Add(r);
                }
            }
            catch (Exception ex) { notes.Add("Güncelleme dağıtımları okunamadı: " + ex.Message); }

            try
            {
                foreach (var r in ClassicAssets(site, scope, null, name))
                {
                    DeploymentSummaryRow s = null;
                    if (r.DeploymentKey.Length > 2) byDeployId.TryGetValue(r.DeploymentKey.Substring(2), out s);
                    if (r.DeploymentType.Length == 0) r.DeploymentType = s != null ? s.TypeText : "Paket / TS";
                    label(r, s, "Dağıtım " + r.DeploymentKey.Substring(Math.Min(2, r.DeploymentKey.Length)));
                    res.Add(r);
                }
            }
            catch (Exception ex) { notes.Add("Paket / TS dağıtımları okunamadı: " + ex.Message); }

            return res;
        }

        // ---------- Uygulama ----------

        private static List<DeploymentAssetRow> AppAssets(SmsSite site, ManagementScope scope, string where, uint assignmentId, bool includeSuccess)
        {
            var rows = AppAssetsRaw(site, scope, where, includeSuccess ? null : "AppStatusType <> 1").Select(t => t.Item1).ToList();
            // hata kodları ayrı sınıfta: yalnız hatalı satır varsa sorgulanır
            if (rows.Any(r => r.Status == 5))
            {
                try
                {
                    var codes = new Dictionary<uint, string>();
                    foreach (var e in site.Query(scope, "SELECT MachineID, ErrorCode FROM SMS_AppDeploymentErrorAssetDetails WHERE AssignmentID = " + assignmentId.ToString(CultureInfo.InvariantCulture)))
                    {
                        uint mid = (uint)(WmiExt.ToLong(e.Prop("MachineID")) ?? 0);
                        string c = HexCode.Format(e.Prop("ErrorCode"));
                        if (mid != 0 && c.Length > 0 && !codes.ContainsKey(mid)) codes[mid] = c;
                    }
                    foreach (var r in rows) { string c; if (r.ResourceId != 0 && codes.TryGetValue(r.ResourceId, out c)) r.ErrorCode = c; }
                }
                catch { /* hata kodu yalnız ek bilgi */ }
            }
            return rows;
        }

        private static List<Tuple<DeploymentAssetRow, uint>> AppAssetsRaw(SmsSite site, ManagementScope scope, string where, string exclude = null)
        {
            var list = new List<Tuple<DeploymentAssetRow, uint>>();
            foreach (var o in QueryExcluding(site, scope, "SMS_AppDeploymentAssetDetails", where, exclude))
            {
                int st = WmiExt.ToInt(o.Prop("AppStatusType"));
                if (st == 0) st = WmiExt.ToInt(o.Prop("StatusType"));
                string dt = o.Str("DTName");
                int enf = WmiExt.ToInt(o.Prop("EnforcementState"));
                var r = new DeploymentAssetRow
                {
                    Device = o.Str("MachineName"),
                    ResourceId = (uint)(WmiExt.ToLong(o.Prop("MachineID")) ?? 0),
                    User = o.Str("UserName"),
                    Status = st,
                    Detail = Join(dt.Length > 0 ? "DT: " + dt : "", enf != 0 ? "EnforcementState " + enf.ToString(CultureInfo.InvariantCulture) : ""),
                    Time = WmiDate.Parse(o.Prop("StartTime")),
                    DeploymentName = o.Str("AppName"),
                    CollectionName = o.Str("CollectionName")
                };
                list.Add(Tuple.Create(r, (uint)(WmiExt.ToLong(o.Prop("AssignmentID")) ?? 0)));
            }
            return list;
        }

        // ---------- Güncelleme (SUM) ----------

        private static List<DeploymentAssetRow> SumAssets(SmsSite site, ManagementScope scope, string where, bool includeSuccess)
        {
            return QueryExcluding(site, scope, "SMS_SUMDeploymentAssetDetails", where, includeSuccess ? null : "StatusType <> 1").Select(SumRow).ToList();
        }

        private static DeploymentAssetRow SumRow(ManagementObject o)
        {
            return new DeploymentAssetRow
            {
                Device = o.Str("DeviceName"),
                ResourceId = (uint)(WmiExt.ToLong(o.Prop("ResourceID")) ?? 0),
                User = o.Str("UserID"),
                Status = WmiExt.ToInt(o.Prop("StatusType")),
                Detail = FirstNonEmpty(o.Str("StatusDescription"), o.Str("LastComplianceMessageDesc")),
                ErrorCode = HexCode.Format(o.Prop("StatusErrorCode")),
                Time = WmiDate.Parse(o.Prop("StatusTime")),
                CollectionName = o.Str("CollectionName")
            };
        }

        // ---------- Paket / TS (klasik) ----------

        /// <summary>deploymentId ya da deviceName ile. Önce SMS_ClassicDeploymentAssetDetails; sınıf yoksa / hata verirse SMS_ClientAdvertisementStatus.</summary>
        private static List<DeploymentAssetRow> ClassicAssets(SmsSite site, ManagementScope scope, string deploymentId, string deviceName, bool includeSuccess = true)
        {
            var list = new List<DeploymentAssetRow>();
            try
            {
                string where = deploymentId != null ? "DeploymentID = '" + Wql.Escape(deploymentId) + "'" : "DeviceName = '" + Wql.Escape(deviceName) + "'";
                foreach (var o in QueryExcluding(site, scope, "SMS_ClassicDeploymentAssetDetails", where, includeSuccess ? null : "StatusType <> 1"))
                {
                    list.Add(new DeploymentAssetRow
                    {
                        Device = FirstNonEmpty(o.Str("DeviceName"), o.Str("MachineName")),
                        ResourceId = (uint)(WmiExt.ToLong(o.Prop("DeviceID")) ?? WmiExt.ToLong(o.Prop("ResourceID")) ?? 0),
                        Status = WmiExt.ToInt(o.Prop("StatusType")),
                        Detail = FirstNonEmpty(o.Str("StatusDescription"), o.Str("MessageDescription")),
                        ErrorCode = HexCode.Format(o.Prop("StatusErrorCode")),
                        Time = WmiDate.Parse(o.Prop("StatusTime")) ?? WmiDate.Parse(o.Prop("LastStatusTime")),
                        DeploymentKey = "C|" + o.Str("DeploymentID"),
                        DeploymentName = FirstNonEmpty(o.Str("PackageName"), o.Str("SoftwareName")),
                        CollectionName = o.Str("CollectionName")
                    });
                }
                return list;
            }
            catch { list.Clear(); }

            // yedek yol: SMS_ClientAdvertisementStatus + SMS_R_System adları
            string where2;
            if (deploymentId != null) where2 = "AdvertisementID = '" + Wql.Escape(deploymentId) + "'";
            else
            {
                var sys = site.Query(scope, "SELECT ResourceId, Name FROM SMS_R_System WHERE Name = '" + Wql.Escape(deviceName) + "'");
                if (sys.Count == 0) return list;
                where2 = Wql.OrClause(sys.Select(s => (uint)(WmiExt.ToLong(s.Prop("ResourceId")) ?? 0)).Where(x => x != 0).Distinct(), "ResourceID");
            }
            var raw = QueryExcluding(site, scope, "SMS_ClientAdvertisementStatus", where2, includeSuccess ? null : "LastStateName <> 'Succeeded'");
            var ids = raw.Select(o => (uint)(WmiExt.ToLong(o.Prop("ResourceID")) ?? 0)).Where(x => x != 0).Distinct().ToList();
            var names = new Dictionary<uint, string>();
            foreach (var part in Wql.Chunk(ids, 100))
                foreach (var s in site.Query(scope, "SELECT ResourceId, Name FROM SMS_R_System WHERE " + Wql.OrClause(part, "ResourceId")))
                {
                    uint rid = (uint)(WmiExt.ToLong(s.Prop("ResourceId")) ?? 0);
                    if (rid != 0) names[rid] = s.Str("Name");
                }
            foreach (var o in raw)
            {
                uint rid = (uint)(WmiExt.ToLong(o.Prop("ResourceID")) ?? 0);
                string state = o.Str("LastStateName");
                string nm; names.TryGetValue(rid, out nm);
                list.Add(new DeploymentAssetRow
                {
                    Device = nm ?? rid.ToString(CultureInfo.InvariantCulture),
                    ResourceId = rid,
                    Status = ClassicState(state),
                    Detail = Join(state, o.Str("LastStatusMessageIDName")),
                    ErrorCode = HexCode.Format(o.Prop("LastExecutionResult")),
                    Time = WmiDate.Parse(o.Prop("LastStatusTime")),
                    DeploymentKey = "C|" + o.Str("AdvertisementID")
                });
            }
            return list;
        }

        private static int ClassicState(string s)
        {
            s = (s ?? "").ToLowerInvariant();
            if (s.Length == 0 || s.Contains("no status")) return 4;
            if (s.Contains("succe")) return 1;
            if (s.Contains("fail") || s.Contains("reject") || s.Contains("cancel")) return 5;
            if (s.Contains("run") || s.Contains("wait") || s.Contains("retry") || s.Contains("progress") || s.Contains("accepted")) return 2;
            return 4;
        }

        private static string FirstNonEmpty(params string[] v) { return v.FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? ""; }

        private static string Join(params string[] v) { return string.Join(" · ", v.Where(x => !string.IsNullOrEmpty(x))); }
    }
}
