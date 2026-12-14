using System;
using System.Collections.Generic;
using System.Globalization;
using System.ComponentModel;
using System.Linq;
using System.Management;

namespace SccmTool.Core
{
    /// <summary>Uzak Yazılım Merkezi satırlarının ortak alanları (arayüz renkleri için Kind: ok | warn | fail | "").</summary>
    public abstract class ScItem : INotifyPropertyChanged
    {
        private bool _checked;
        private string _lastAction = "";
        public event PropertyChangedEventHandler PropertyChanged;

        public string Name { get; set; }
        public string StatusText { get; set; }
        public string ErrorCode { get; set; }
        public string Kind { get; set; }
        /// <summary>Tablodaki onay kutusu (toplu işlem seçimi).</summary>
        public bool IsChecked { get { return _checked; } set { if (_checked == value) return; _checked = value; Raise("IsChecked"); } }
        /// <summary>Son işlemin sonucu (bu oturumda; ör. "14:02 Yükleme istendi").</summary>
        public string LastAction { get { return _lastAction; } set { _lastAction = value ?? ""; Raise("LastAction"); } }
        protected ScItem() { Name = ""; StatusText = ""; ErrorCode = ""; Kind = ""; }
        private void Raise(string n) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(n)); }
    }

    public sealed class ScApp : ScItem
    {
        public string Id { get; set; }
        public string Revision { get; set; }
        public bool IsMachineTarget { get; set; }
        public string Publisher { get; set; }
        public string Version { get; set; }
        public string InstallState { get; set; }
        public int EvaluationState { get; set; }
        public string EvaluationText { get; set; }
        public string Applicability { get; set; }
        public string Deadline { get; set; }
        public string Percent { get; set; }
        public string Target { get { return IsMachineTarget ? "Cihaz" : "Kullanıcı"; } }
        public string[] AllowedActions { get; set; }
        public bool CanInstall { get { return Allowed("Install"); } }
        public bool CanUninstall { get { return Allowed("Uninstall"); } }
        public bool CanRepair { get { return AllowedActions != null && AllowedActions.Any(a => string.Equals(a, "Repair", StringComparison.OrdinalIgnoreCase)); } }
        public ScApp() { Id = ""; Revision = ""; Publisher = ""; Version = ""; InstallState = ""; EvaluationText = ""; Applicability = ""; Deadline = ""; Percent = ""; AllowedActions = new string[0]; }

        /// <summary>AllowedActions boşsa (eski istemci) Install / Uninstall serbest bırakılır; istemci yine de reddedebilir.</summary>
        private bool Allowed(string a)
        {
            if (AllowedActions == null || AllowedActions.Length == 0) return true;
            return AllowedActions.Any(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));
        }
    }

    public sealed class ScUpdate : ScItem
    {
        public string UpdateId { get; set; }
        public string Kb { get; set; }
        public string State { get; set; }
        public string Percent { get; set; }
        public string Deadline { get; set; }
        public bool IsInstalled { get; set; }
        public ScUpdate() { UpdateId = ""; Kb = ""; State = ""; Percent = ""; Deadline = ""; }
    }

    public sealed class ScProgram : ScItem
    {
        public string PackageId { get; set; }
        public string ProgramId { get; set; }
        public string PackageName { get; set; }
        public bool IsTaskSequence { get; set; }
        public string Type { get { return IsTaskSequence ? "Task Sequence" : "Paket / Program"; } }
        public string LastRunStatus { get; set; }
        public string LastRunTime { get; set; }
        public string Version { get; set; }
        /// <summary>
        /// true: istemcinin Yazılım Merkezi listesinde (ClientSDK CCM_Program) YOK, yalnız istemci politikasında
        /// (CCM_SoftwareDistribution / CCM_TaskSequence) var. Ör. gizli / zorunlu / kullanıcıya hedefli dağıtım.
        /// </summary>
        public bool PolicyOnly { get; set; }
        public string AdvertisementId { get; set; }
        /// <summary>Politika kaynağı: "Makine" ya da kullanıcı SID'i.</summary>
        public string PolicySource { get; set; }
        public ScProgram() { PackageId = ""; ProgramId = ""; PackageName = ""; LastRunStatus = ""; LastRunTime = ""; Version = ""; AdvertisementId = ""; PolicySource = ""; }
    }

    /// <summary>ListPrograms sonucu + kaynak özeti (ör. "Yazılım Merkezi 0 · makine politikası 4 · kullanıcı politikası 1").</summary>
    public sealed class ScProgramList : List<ScProgram>
    {
        public string Diag { get; set; }
        public ScProgramList() { Diag = ""; }
    }

    public sealed class ScBaseline : ScItem
    {
        public string BaselineName { get; set; }
        public string Version { get; set; }
        public bool IsMachineTarget { get; set; }
        public object PolicyType { get; set; }
        public int ComplianceCode { get; set; }
        public string LastEvaluation { get; set; }
        public string Target { get { return IsMachineTarget ? "Cihaz" : "Kullanıcı"; } }
        public ScBaseline() { BaselineName = ""; Version = ""; LastEvaluation = ""; }
    }

    public sealed class ScActionResult
    {
        public bool Ok;
        public string Text = "";
        public string Detail = "";
    }

    /// <summary>
    /// Uzak Yazılım Merkezi (Right Click Tools "Remote Software Center" karşılığı) — istemcinin kendi WMI SDK'sı, Software Center ile aynı çağrılar:
    ///  Uygulamalar: root\ccm\ClientSDK:CCM_Application (Install / Uninstall / Repair)
    ///  Güncelleştirmeler: CCM_SoftwareUpdate (RemoteServiceManager ile aynı kaynak) + CCM_SoftwareUpdatesManager.InstallUpdates
    ///  Task Sequence / Paketler: CCM_Program + CCM_ProgramsManager.ExecuteProgram
    ///  Uyumluluk: root\ccm\dcm:SMS_DesiredConfiguration.TriggerEvaluation
    /// Listeleme SALT OKUR. İstemci politikası değiştirilmez; yalnız istemcinin zaten sunduğu eylemler istenir.
    /// Not: uzaktan sorguda yalnız CİHAZA hedeflenen uygulamalar görünür (kullanıcıya hedeflenenler o kullanıcının oturumunda listelenir).
    /// </summary>
    public static class SoftwareCenterService
    {
        private const string Sdk = "root\\ccm\\ClientSDK";
        private const string Dcm = "root\\ccm\\dcm";

        // ---------- Uygulamalar ----------

        public static List<ScApp> ListApplications(string host)
        {
            var sc = WmiConnector.Connect(host, Sdk);
            var list = new List<ScApp>();
            foreach (var o in WmiConnector.Query(sc, "SELECT * FROM CCM_Application", TimeSpan.FromSeconds(90)))
            {
                int ev = WmiExt.ToInt(o.Prop("EvaluationState"));
                long err = WmiExt.ToLong(o.Prop("ErrorCode")) ?? 0;
                var allowed = o.Prop("AllowedActions") as string[];
                var a = new ScApp
                {
                    Id = o.Str("Id"), Revision = o.Str("Revision"), IsMachineTarget = WmiExt.ToBool(o.Prop("IsMachineTarget")),
                    Name = FirstNonEmpty(o.Str("FullName"), o.Str("Name")), Publisher = o.Str("Publisher"), Version = o.Str("SoftwareVersion"),
                    InstallState = o.Str("InstallState"), EvaluationState = ev, EvaluationText = AppEvaluationText(ev),
                    Applicability = o.Str("ApplicabilityState"), Percent = o.Str("PercentComplete"),
                    ErrorCode = err != 0 ? HexCode.Format(err) : "", AllowedActions = allowed ?? new string[0]
                };
                var dl = WmiDate.Parse(o.Prop("Deadline"));
                if (dl.HasValue && dl.Value.Year > 1990) a.Deadline = dl.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                a.StatusText = AppStatusText(a);
                a.Kind = AppKind(a, err);
                list.Add(a);
            }
            return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>action: Install | Uninstall | Repair. Software Center ile aynı parametreler (hemen, öncelik High, yeniden başlatmaya ZORLANMAZ).</summary>
        public static ScActionResult AppAction(string host, ScApp app, string action)
        {
            var r = new ScActionResult();
            try
            {
                var sc = WmiConnector.Connect(host, Sdk);
                var o = WmiConnector.InvokeClassMethod(sc, "CCM_Application", action, new Dictionary<string, object>
                {
                    { "Id", app.Id },
                    { "Revision", app.Revision },
                    { "IsMachineTarget", app.IsMachineTarget },
                    { "EnforcePreference", 0u },          // 0 = Immediate
                    { "Priority", "High" },
                    { "IsRebootIfNeeded", false }
                });
                long rv = WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0;
                string job = o.HasProp("JobId") ? o.Str("JobId") : "";
                r.Ok = rv == 0;
                r.Text = (r.Ok ? ActionName(action) + " istendi" : ActionName(action) + " reddedildi " + HexCode.Always(rv));
                r.Detail = "CCM_Application." + action + " Id=" + app.Id + " Rev=" + app.Revision + " Cihaz=" + app.IsMachineTarget + " -> ReturnValue=" + HexCode.Always(rv) + (job.Length > 0 ? " JobId=" + job : "");
            }
            catch (Exception ex) { Fail(r, ex, "CCM_Application." + action); }
            return r;
        }

        // ---------- Güncelleştirmeler ----------

        public static List<ScUpdate> ListUpdates(string host)
        {
            var sc = WmiConnector.Connect(host, Sdk);
            var list = new List<ScUpdate>();
            foreach (var u in WmiConnector.Query(sc, "SELECT * FROM CCM_SoftwareUpdate", TimeSpan.FromSeconds(90)))
            {
                var i = UpdateStatusReader.MakeItem(u.Str("Name"), u.Str("ArticleID"), WmiExt.ToInt(u.Prop("EvaluationState")), u.Str("PercentComplete"),
                    WmiExt.ToLong(u.Prop("ErrorCode")) ?? 0, WmiDate.Parse(u.Prop("Deadline")));
                var s = new ScUpdate
                {
                    UpdateId = u.Str("UpdateID"), Name = i.Name, Kb = i.ArticleId.Length > 0 ? "KB" + i.ArticleId : "", State = i.State,
                    StatusText = UpdateStatusText(i), Percent = i.Percent, ErrorCode = i.ErrorRaw != 0 ? i.ErrorCode : "", Deadline = i.Deadline,
                    IsInstalled = i.IsComplete,
                    Kind = i.IsError ? "fail" : (i.IsPending || i.IsRebootWaiting) ? "warn" : i.IsComplete ? "ok" : ""
                };
                list.Add(s);
            }
            return list.OrderByDescending(x => x.Kind == "fail").ThenBy(x => x.IsInstalled).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Seçilen güncelleştirmeleri yükler (Software Center "Yükle" / "Tümünü yükle"). Örnekler istemciden yeniden okunur.</summary>
        public static ScActionResult InstallUpdates(string host, ICollection<string> updateIds)
        {
            var r = new ScActionResult();
            try
            {
                var sc = WmiConnector.Connect(host, Sdk);
                var want = new HashSet<string>(updateIds, StringComparer.OrdinalIgnoreCase);
                var items = WmiConnector.Query(sc, "SELECT * FROM CCM_SoftwareUpdate", TimeSpan.FromSeconds(90))
                    .Where(u => want.Contains(u.Str("UpdateID"))).Cast<ManagementBaseObject>().ToArray();
                if (items.Length == 0) { r.Text = "Güncelleştirme istemcide bulunamadı (yüklenmiş ya da kaldırılmış olabilir)"; return r; }
                var o = WmiConnector.InvokeClassMethod(sc, "CCM_SoftwareUpdatesManager", "InstallUpdates", new Dictionary<string, object> { { "CCMUpdates", items } });
                long rv = WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0;
                r.Ok = rv == 0;
                r.Text = r.Ok ? items.Length + " güncelleştirme için yükleme istendi" : "InstallUpdates reddedildi " + HexCode.Always(rv);
                r.Detail = "CCM_SoftwareUpdatesManager.InstallUpdates (" + items.Length + "/" + want.Count + ") -> ReturnValue=" + HexCode.Always(rv) +
                           "\r\n" + string.Join("\r\n", items.Select(i => "- " + i.Str("Name") + " (KB" + i.Str("ArticleID") + ")"));
            }
            catch (Exception ex) { Fail(r, ex, "InstallUpdates"); }
            return r;
        }

        // ---------- Task Sequence / Paketler ----------

        /// <summary>
        /// Paket / TS listesi iki kaynaktan birleştirilir:
        ///  1) ClientSDK CCM_Program (Yazılım Merkezi'nin gösterdiği liste). Bu sağlayıcı oturum açmış kullanıcı
        ///     bağlamında çalışır: cihazda oturum YOKSA hata verir ya da boş döner.
        ///  2) İstemci politikası (root\ccm\Policy\Machine\ActualConfig) — Right Click Tools'un kullandığı kaynak;
        ///     kullanıcı oturumu gerektirmez.
        /// Eskiden 1) hata verince tüm liste hataya düşüyor, 2) hiç okunmuyordu: oturum yokken TS'ler görünmüyordu.
        /// Artık 1) okunamazsa 2) ile devam edilir; ikisi de okunamazsa hata verilir.
        /// </summary>
        public static ScProgramList ListPrograms(string host)
        {
            var list = new ScProgramList();
            string sdkError = null;
            List<ManagementObject> sdkRows;
            try { sdkRows = WmiConnector.Query(WmiConnector.Connect(host, Sdk), "SELECT * FROM CCM_Program", TimeSpan.FromSeconds(90)); }
            catch (Exception ex) { sdkRows = new List<ManagementObject>(); sdkError = WmiErrorClassifier.Classify(ex).Text; }
            foreach (var o in sdkRows)
            {
                long err = WmiExt.ToLong(o.Prop("ErrorCode")) ?? 0;
                var p = new ScProgram
                {
                    PackageId = o.Str("PackageID"), ProgramId = o.Str("ProgramID"), Name = FirstNonEmpty(o.Str("FullName"), o.Str("Name")),
                    PackageName = o.Str("PackageName"), IsTaskSequence = WmiExt.ToBool(o.Prop("TaskSequence")), LastRunStatus = o.Str("LastRunStatus"),
                    Version = o.Str("Version"), ErrorCode = err != 0 ? HexCode.Format(err) : ""
                };
                var lr = WmiDate.Parse(o.Prop("LastRunTime"));
                if (lr.HasValue && lr.Value.Year > 1990) p.LastRunTime = lr.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                int ev = WmiExt.ToInt(o.Prop("EvaluationState"));
                p.StatusText = ProgramStatusText(p, ev);
                p.Kind = err != 0 || p.LastRunStatus.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ? "fail"
                       : p.LastRunStatus.IndexOf("succe", StringComparison.OrdinalIgnoreCase) >= 0 ? "ok"
                       : IsRunningStatus(p.LastRunStatus) ? "warn" : "";
                list.Add(p);
            }
            int sdkCount = list.Count;
            bool policyOk;
            // SDK okunamadıysa ya da hiç kayıt dönmediyse (oturum yok) politika kayıtları "Yazılım Merkezi'nde yok" diye işaretlenmez
            string polDiag = AddPolicyPrograms(host, list, sdkError == null && sdkCount > 0, out policyOk);
            if (sdkError != null && !policyOk)
                throw new InvalidOperationException("Yazılım Merkezi listesi okunamadı (" + sdkError + ") ve istemci politikası da okunamadı (" + polDiag + ")");
            string sdkDiag = sdkError != null ? "Yazılım Merkezi listesi okunamadı (cihazda oturum yok olabilir: " + sdkError + ")"
                           : sdkCount == 0 ? "Yazılım Merkezi listesi boş (cihazda oturum yok olabilir)"
                           : "Yazılım Merkezi listesi " + sdkCount;
            var sorted = new ScProgramList { Diag = sdkDiag + (polDiag.Length > 0 ? " · " + polDiag : "") };
            sorted.AddRange(list.OrderByDescending(x => x.IsTaskSequence).ThenBy(x => x.PolicyOnly).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase));
            return sorted;
        }

        private const string PolicyRoot = "root\\ccm\\Policy";

        /// <summary>
        /// SALT OKUR. ClientSDK CCM_Program yalnız Yazılım Merkezi'nde gösterilen paket / TS dağıtımlarını döndürür.
        /// Gizli, zorunlu ya da kullanıcıya hedefli dağıtımlar orada görünmeyebilir; bunlar istemcinin politika
        /// deposundan (root\ccm\Policy\Machine\ActualConfig ve root\ccm\Policy\&lt;SID&gt;\ActualConfig,
        /// CCM_SoftwareDistribution ve alt sınıfı CCM_TaskSequence) okunup "PolicyOnly" olarak eklenir.
        /// Hata olursa liste bozulmaz; özet metnine yazılır.
        /// </summary>
        private static string AddPolicyPrograms(string host, List<ScProgram> list, bool sdkListed, out bool machineOk)
        {
            machineOk = false;
            var seen = new HashSet<string>(list.Select(x => x.PackageId + "|" + x.ProgramId), StringComparer.OrdinalIgnoreCase);
            var notes = new List<string>();

            // kaynaklar: Machine + kullanıcı SID'leri
            var sources = new List<string> { "Machine" };
            try
            {
                var root = WmiConnector.Connect(host, PolicyRoot);
                foreach (var n in WmiConnector.Query(root, "SELECT Name FROM __NAMESPACE", TimeSpan.FromSeconds(30)))
                {
                    string name = n.Str("Name");
                    if (name.StartsWith("S_1_5_21", StringComparison.OrdinalIgnoreCase) || name.StartsWith("S-1-5-21", StringComparison.OrdinalIgnoreCase)) sources.Add(name);
                }
            }
            catch { /* ad alanı listelenemezse yalnız Machine denenir */ }

            foreach (var src in sources)
            {
                bool machine = src == "Machine";
                int added = 0;
                try
                {
                    var ps = WmiConnector.Connect(host, PolicyRoot + "\\" + src + "\\ActualConfig");
                    foreach (var o in WmiConnector.Query(ps, "SELECT * FROM CCM_SoftwareDistribution", TimeSpan.FromSeconds(90)))
                    {
                        string pkg = o.Str("PKG_PackageID"), prg = o.Str("PRG_ProgramID");
                        if (pkg.Length == 0) continue;
                        if (!seen.Add(pkg + "|" + prg)) continue;
                        bool ts = string.Equals(o.ClassPath.ClassName, "CCM_TaskSequence", StringComparison.OrdinalIgnoreCase) || prg == "*";
                        bool mandatory = WmiExt.ToBool(o.Prop("ADV_MandatoryAssignments"));
                        object pubRaw = o.Prop("ADV_ADF_Published");
                        var hints = new List<string>();
                        if (!machine) hints.Add("kullanıcıya hedefli");
                        if (mandatory) hints.Add("zorunlu (Required)");
                        if (pubRaw != null && !WmiExt.ToBool(pubRaw)) hints.Add("ADV_ADF_Published=False");
                        var p = new ScProgram
                        {
                            PackageId = pkg, ProgramId = prg, IsTaskSequence = ts,
                            PackageName = o.Str("PKG_Name"),
                            Name = FirstNonEmpty(o.Str("PKG_Name"), pkg) + (ts || prg.Length == 0 ? "" : " / " + FirstNonEmpty(o.Str("PRG_ProgramName"), prg)),
                            AdvertisementId = o.Str("ADV_AdvertisementID"), PolicySource = machine ? "Makine" : src,
                            PolicyOnly = true, Kind = "warn",
                            StatusText = "Yazılım Merkezi listesinde yok, yalnız istemci politikasında" + (hints.Count > 0 ? " (" + string.Join(", ", hints) + ")" : "")
                        };
                        if (!sdkListed)
                            p.StatusText = "İstemci politikasından (Yazılım Merkezi listesi bu cihazda okunamadı)" + (hints.Count > 0 ? " (" + string.Join(", ", hints) + ")" : "");
                        list.Add(p); added++;
                    }
                    if (machine) machineOk = true;
                    notes.Add((machine ? "makine politikası +" : "kullanıcı politikası (" + src + ") +") + added);
                }
                catch (Exception ex)
                {
                    if (machine) notes.Add("makine politikası okunamadı: " + WmiErrorClassifier.Classify(ex).Text);
                }
            }
            return string.Join(" · ", notes);
        }

        /// <summary>
        /// Right Click Tools "Rerun Deployment" ile aynı yöntem (paket / Task Sequence). CİHAZDA DEĞİŞİKLİK YAPAR:
        ///  1) root\ccm\Policy\Machine\ActualConfig içindeki CCM_SoftwareDistribution / CCM_TaskSequence politikasında
        ///     ADV_RepeatRunBehavior = RerunAlways ve ADV_MandatoryAssignments = true yapılır (Put),
        ///  2) dağıtımın zamanlama kimliği root\ccm\scheduler CCM_Scheduler_History'den (yoksa
        ///     CCM_Scheduler_ScheduledMessage'tan) bulunur,
        ///  3) root\ccm SMS_Client.TriggerSchedule(sScheduleID) çağrılır.
        /// Yazılım Merkezi'nde görünmeyen (zorunlu / gizli) dağıtımlar da böyle çalıştırılır.
        /// Politika değişikliği istemcinin bir sonraki makine politikası güncellemesinde sunucudaki değerlere döner.
        /// </summary>
        public static ScActionResult RerunDeployment(string host, ScProgram p)
        {
            var r = new ScActionResult();
            var steps = new List<string>();
            try
            {
                var ps = WmiConnector.Connect(host, PolicyRoot + "\\Machine\\ActualConfig");
                var cands = WmiConnector.Query(ps, "SELECT * FROM CCM_SoftwareDistribution WHERE PKG_PackageID='" + Wql.Escape(p.PackageId) + "'", TimeSpan.FromSeconds(90))
                    .Where(o => p.IsTaskSequence || p.ProgramId.Length == 0 || string.Equals(o.Str("PRG_ProgramID"), p.ProgramId, StringComparison.OrdinalIgnoreCase))
                    .Where(o => p.AdvertisementId.Length == 0 || string.Equals(o.Str("ADV_AdvertisementID"), p.AdvertisementId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (cands.Count == 0)
                {
                    r.Text = "Makine politikasında bu dağıtım yok (kullanıcıya hedefli olabilir); yeniden çalıştırılamadı";
                    r.Detail = "Rerun: CCM_SoftwareDistribution PKG_PackageID=" + p.PackageId + " ProgramID=" + p.ProgramId + " bulunamadi";
                    return r;
                }

                // zamanlaması olan ilk advertisement seçilir
                ManagementObject pol = null; string sched = null;
                foreach (var c in cands)
                {
                    sched = FindSchedule(host, c.Str("ADV_AdvertisementID"), p.PackageId);
                    if (sched != null) { pol = c; break; }
                }
                if (pol == null)
                {
                    r.Text = "Dağıtımın istemci zamanlaması bulunamadı (hiç çalışmamış 'Available' dağıtım olabilir; Çalıştır'ı deneyin)";
                    r.Detail = "Rerun: " + string.Join(", ", cands.Select(c => c.Str("ADV_AdvertisementID"))) + " icin CCM_Scheduler_History / ScheduledMessage kaydi yok";
                    return r;
                }
                string adv = pol.Str("ADV_AdvertisementID");

                pol["ADV_RepeatRunBehavior"] = "RerunAlways";
                pol["ADV_MandatoryAssignments"] = true;
                pol.Put();
                steps.Add("politika " + adv + ": ADV_RepeatRunBehavior=RerunAlways, ADV_MandatoryAssignments=True");

                var cc = WmiConnector.Connect(host, "root\\ccm");
                var res = WmiConnector.InvokeClassMethod(cc, "SMS_Client", "TriggerSchedule", new Dictionary<string, object> { { "sScheduleID", sched } });
                long rv = res != null ? (WmiExt.ToLong(res.Prop("ReturnValue")) ?? 0) : 0;
                steps.Add("SMS_Client.TriggerSchedule(" + sched + ") -> " + HexCode.Always(rv));
                r.Ok = rv == 0;
                r.Text = r.Ok ? "Yeniden çalıştırma istendi (" + adv + ")" : "TriggerSchedule reddedildi " + HexCode.Always(rv);
                r.Detail = "Rerun " + (p.IsTaskSequence ? "TS " : "paket ") + p.PackageId + "/" + p.ProgramId + ": " + string.Join(" | ", steps);
            }
            catch (Exception ex)
            {
                Fail(r, ex, "Rerun (" + string.Join(" | ", steps) + ")");
            }
            return r;
        }

        /// <summary>Zamanlama kimliği: "ADVID-PKGID-xxxxxxxx" biçimi; önce geçmiş, sonra politika.</summary>
        private static string FindSchedule(string host, string adv, string pkg)
        {
            if (string.IsNullOrEmpty(adv)) return null;
            Func<string, bool> match = id => id.IndexOf(adv, StringComparison.OrdinalIgnoreCase) >= 0 && id.IndexOf(pkg, StringComparison.OrdinalIgnoreCase) >= 0;
            try
            {
                var s = WmiConnector.Connect(host, "root\\ccm\\scheduler");
                foreach (var o in WmiConnector.Query(s, "SELECT ScheduleID FROM CCM_Scheduler_History WHERE ScheduleID LIKE '%" + Wql.Escape(adv) + "%'", TimeSpan.FromSeconds(60)))
                {
                    string id = o.Str("ScheduleID");
                    if (match(id)) return id;
                }
            }
            catch { }
            try
            {
                var ps = WmiConnector.Connect(host, PolicyRoot + "\\Machine\\ActualConfig");
                foreach (var o in WmiConnector.Query(ps, "SELECT ScheduledMessageID FROM CCM_Scheduler_ScheduledMessage WHERE ScheduledMessageID LIKE '%" + Wql.Escape(adv) + "%'", TimeSpan.FromSeconds(60)))
                {
                    string id = o.Str("ScheduledMessageID");
                    if (match(id)) return id;
                }
            }
            catch { }
            return null;
        }

        public static ScActionResult RunProgram(string host, ScProgram p)
        {
            var r = new ScActionResult();
            try
            {
                var sc = WmiConnector.Connect(host, Sdk);
                var o = WmiConnector.InvokeClassMethod(sc, "CCM_ProgramsManager", "ExecuteProgram", new Dictionary<string, object>
                {
                    { "PackageID", p.PackageId },
                    { "ProgramID", p.ProgramId }
                });
                long rv = WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0;
                r.Ok = rv == 0;
                r.Text = r.Ok ? "Çalıştırma istendi" : "ExecuteProgram reddedildi " + HexCode.Always(rv);
                r.Detail = "CCM_ProgramsManager.ExecuteProgram PackageID=" + p.PackageId + " ProgramID=" + p.ProgramId + " (" + p.Type + ") -> ReturnValue=" + HexCode.Always(rv);
            }
            catch (Exception ex)
            {
                Fail(r, ex, "ExecuteProgram");
                // Yazılım Merkezi listesinde olmayan (yalnız politikadaki) dağıtımı istemci çalıştırmayı reddedebilir
                if (p.PolicyOnly && WmiErrorClassifier.Classify(ex).Kind == WmiFailKind.Access)
                    r.Text = "ExecuteProgram reddedildi (dağıtım Yazılım Merkezi'nde görünmüyor); 'Yeniden çalıştır' kullanın.";
            }
            return r;
        }

        // ---------- Uyumluluk (Configuration Baselines) ----------

        public static List<ScBaseline> ListBaselines(string host)
        {
            var sc = WmiConnector.Connect(host, Dcm);
            var list = new List<ScBaseline>();
            foreach (var o in WmiConnector.Query(sc, "SELECT * FROM SMS_DesiredConfiguration", TimeSpan.FromSeconds(60)))
            {
                int code = o.Prop("LastComplianceStatus") == null ? -1 : WmiExt.ToInt(o.Prop("LastComplianceStatus"));
                var b = new ScBaseline
                {
                    BaselineName = o.Str("Name"), Name = FirstNonEmpty(o.Str("DisplayName"), o.Str("Name")), Version = o.Str("Version"),
                    IsMachineTarget = WmiExt.ToBool(o.Prop("IsMachineTarget")), PolicyType = o.HasProp("PolicyType") ? o.Prop("PolicyType") : null,
                    ComplianceCode = code, StatusText = ComplianceText(code)
                };
                var le = WmiDate.Parse(o.Prop("LastEvalTime"));
                if (le.HasValue && le.Value.Year > 1990) b.LastEvaluation = le.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                b.Kind = code == 1 ? "ok" : code == 0 ? "fail" : code == 2 || code == 4 ? "warn" : "";
                list.Add(b);
            }
            return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>SMS_DesiredConfiguration.TriggerEvaluation (Software Center "Değerlendir" ile aynı). PolicyType tanımlıysa gönderilir.</summary>
        public static ScActionResult EvaluateBaseline(string host, ScBaseline b)
        {
            var r = new ScActionResult();
            try
            {
                var sc = WmiConnector.Connect(host, Dcm);
                var args = new Dictionary<string, object>
                {
                    { "Name", b.BaselineName },
                    { "Version", b.Version },
                    { "IsMachineTarget", b.IsMachineTarget },
                    { "IsEnforced", true }
                };
                if (b.PolicyType != null) args["PolicyType"] = b.PolicyType;
                var o = WmiConnector.InvokeClassMethod(sc, "SMS_DesiredConfiguration", "TriggerEvaluation", args);
                long rv = WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0;
                r.Ok = rv == 0;
                r.Text = r.Ok ? "Değerlendirme istendi" : "TriggerEvaluation reddedildi " + HexCode.Always(rv);
                r.Detail = "SMS_DesiredConfiguration.TriggerEvaluation Name=" + b.BaselineName + " Version=" + b.Version + " Cihaz=" + b.IsMachineTarget +
                           (b.PolicyType != null ? " PolicyType=" + b.PolicyType : "") + " -> ReturnValue=" + HexCode.Always(rv);
            }
            catch (Exception ex) { Fail(r, ex, "TriggerEvaluation"); }
            return r;
        }

        // ---------- metinler ----------

        public static string ActionName(string action)
        {
            switch (action)
            {
                case "Install": return "Yükleme";
                case "Uninstall": return "Kaldırma";
                case "Repair": return "Onarma";
                default: return action;
            }
        }

        /// <summary>CCM_SoftwareBase.EvaluationState (Microsoft tablosu, 0-27).</summary>
        public static string AppEvaluationText(int s)
        {
            switch (s)
            {
                case 0: return "Durum bilgisi yok";
                case 1: return "Uygulandı";
                case 2: return "Gerekli değil";
                case 3: return "Uygulanabilir";
                case 4: return "Uygulama başarısız";
                case 5: return "Değerlendiriliyor";
                case 6: return "İçerik indiriliyor";
                case 7: return "Bağımlılıklar indiriliyor";
                case 8: return "Bakım penceresi bekleniyor";
                case 9: return "Önceki yeniden başlatma bekleniyor";
                case 10: return "Sırada";
                case 11: return "Bağımlılıklar uygulanıyor";
                case 12: return "Uygulanıyor";
                case 13: return "Yeniden başlatma bekliyor (soft)";
                case 14: return "Yeniden başlatma bekliyor (hard)";
                case 15: return "Güncelleme bekliyor";
                case 16: return "Değerlendirme başarısız";
                case 17: return "Kullanıcı oturumu bekleniyor";
                case 18: return "Kullanıcıların çıkışı bekleniyor";
                case 19: return "Kullanıcı girişi bekleniyor";
                case 20: return "Yeniden denenecek";
                case 21: return "Sunum modunun kapanması bekleniyor";
                case 22: return "İçerik önceden indiriliyor";
                case 23: return "Bağımlılıklar önceden indiriliyor";
                case 24: return "İndirme başarısız";
                case 25: return "Önceden indirme başarısız";
                case 26: return "İndirme tamamlandı";
                case 27: return "Uygulama sonrası değerlendirme";
                default: return "Bilinmiyor (" + s.ToString(CultureInfo.InvariantCulture) + ")";
            }
        }

        private static bool IsInProgress(int s) { return (s >= 5 && s <= 15) || (s >= 17 && s <= 23) || s == 26 || s == 27; }

        private static string AppStatusText(ScApp a)
        {
            if (IsInProgress(a.EvaluationState)) return a.EvaluationText + (a.Percent.Length > 0 && a.Percent != "0" ? " (%" + a.Percent + ")" : "");
            if (a.EvaluationState == 4 || a.EvaluationState == 16 || a.EvaluationState == 24 || a.EvaluationState == 25) return a.EvaluationText;
            switch (a.InstallState)
            {
                case "Installed": return "Yüklü";
                case "NotInstalled": return a.Deadline.Length > 0 ? "Yüklü değil (zorunlu, son tarih " + a.Deadline + ")" : "Yüklü değil";
                case "Error": return "Hata";
                case "NotUpdated": return "Güncel değil";
                case "Unknown": return "Bilinmiyor";
                default: return a.InstallState.Length > 0 ? a.InstallState : a.EvaluationText;
            }
        }

        private static string AppKind(ScApp a, long err)
        {
            if (err != 0 || a.InstallState == "Error" || a.EvaluationState == 4 || a.EvaluationState == 16 || a.EvaluationState == 24 || a.EvaluationState == 25) return "fail";
            if (IsInProgress(a.EvaluationState)) return "warn";
            if (a.InstallState == "Installed") return "ok";
            return "";
        }

        private static string UpdateStatusText(UpdateItem i)
        {
            if (i.IsError) return "Hata";
            if (i.IsComplete) return "Yüklendi";
            if (i.IsRebootWaiting) return "Yeniden başlatma bekliyor";
            switch (i.StateCode)
            {
                case 0: return "Yüklenebilir";
                case 1: return "Yüklenebilir";
                case 2: return "Sıraya alındı";
                case 3: return "Algılanıyor";
                case 4:
                case 5: return "İndiriliyor";
                case 6: return "Yükleme bekliyor";
                case 7: return "Yükleniyor";
                case 11: return "Doğrulanıyor";
                case 14: return "Bakım penceresi bekleniyor";
                default: return i.State;
            }
        }

        /// <summary>
        /// Paket / Task Sequence durumu. ÖNEMLİ: CCM_Program.EvaluationState için Microsoft bir değer tablosu yayımlamıyor;
        /// uygulama tablosu (CCM_SoftwareBase, 0-27) programlara UYGULANMAZ. Eskiden bu tabloyla çevrildiği için
        /// ör. 17 değeri yanlışlıkla "Kullanıcı oturumu bekleniyor" olarak görünüyordu. Artık yalnız istemcinin kendi
        /// LastRunStatus metni gösterilir; EvaluationState ham sayı olarak eklenir (yorum yapılmaz).
        /// </summary>
        private static string ProgramStatusText(ScProgram p, int ev)
        {
            string raw = ev != 0 ? " [EvaluationState=" + ev.ToString(CultureInfo.InvariantCulture) + "]" : "";
            if (p.LastRunStatus.Length > 0) return p.LastRunStatus + (p.LastRunTime.Length > 0 ? " (" + p.LastRunTime + ")" : "") + raw;
            return "Henüz çalışmadı" + raw;
        }

        private static bool IsRunningStatus(string s)
        {
            return s.IndexOf("running", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("progress", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("waiting", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// İstemci SMS_DesiredConfiguration.LastComplianceStatus. Yaygın eşleme (Software Center ile uyumlu):
        /// 0 Uyumsuz, 1 Uyumlu, 2 Gönderildi, 3 Bilinmiyor, 4 Algılanıyor, 5 Değerlendirilmedi. Ham kod her zaman yanında gösterilir.
        /// </summary>
        public static string ComplianceText(int code)
        {
            switch (code)
            {
                case -1: return "Değerlendirilmedi";
                case 0: return "Uyumsuz (0)";
                case 1: return "Uyumlu (1)";
                case 2: return "Gönderildi (2)";
                case 3: return "Bilinmiyor (3)";
                case 4: return "Algılanıyor (4)";
                case 5: return "Değerlendirilmedi (5)";
                default: return "Kod " + code.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string FirstNonEmpty(params string[] v) { return v.FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? ""; }

        private static void Fail(ScActionResult r, Exception ex, string what)
        {
            r.Ok = false;
            r.Text = WmiErrorClassifier.Classify(ex).Text;
            r.Detail = what + " hata: " + ex.Message;
        }
    }
}
