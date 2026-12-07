using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using System.Text.RegularExpressions;

namespace SccmTool.Core
{
    public sealed class CcmAction
    {
        public string Name;
        public string[] ScheduleIds;
        public string Description;
        public string Glyph;
        public bool IsSpecial { get { return ScheduleIds.Length > 0 && ScheduleIds[0].StartsWith("@", StringComparison.Ordinal); } }
        public bool IsRepair { get { return ScheduleIds.Length > 0 && ScheduleIds[0] == "@REPAIR"; } }
        public bool IsRestart { get { return ScheduleIds.Length > 0 && ScheduleIds[0] == "@RESTART"; } }
        public override string ToString() { return Name; }
    }

    /// <summary>ScheduleID listesi TEK yerde ($script:ClientActions).</summary>
    public static class CcmActionCatalog
    {
        public static readonly string[] MachinePolicy = { "{00000000-0000-0000-0000-000000000021}", "{00000000-0000-0000-0000-000000000022}" };

        public static readonly IList<CcmAction> All = new List<CcmAction>
        {
            new CcmAction { Name = "Machine Policy (Retrieval + Evaluation)", ScheduleIds = MachinePolicy, Glyph = "\uE895", Description = "Politika al ve değerlendir (21 + 22)" },
            new CcmAction { Name = "Software Updates Scan (Update Scan)", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000113}" }, Glyph = "\uE721", Description = "Güncelleme taraması (113)" },
            new CcmAction { Name = "Software Updates Deployment Evaluation", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000108}" }, Glyph = "\uE9D5", Description = "Güncelleme dağıtım değerlendirmesi (108)" },
            new CcmAction { Name = "Update Scan + Update Deployment Evaluation", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000113}", "{00000000-0000-0000-0000-000000000108}" }, Glyph = "\uE895", Description = "Tarama + değerlendirme (113 + 108)" },
            new CcmAction { Name = "Application Deployment Evaluation", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000121}" }, Glyph = "\uE71D", Description = "Uygulama dağıtım değerlendirmesi (121)" },
            new CcmAction { Name = "Hardware Inventory", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000001}" }, Glyph = "\uE950", Description = "Donanım envanteri (1)" },
            new CcmAction { Name = "Software Inventory", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000002}" }, Glyph = "\uE74C", Description = "Yazılım envanteri (2)" },
            new CcmAction { Name = "Discovery Data Collection (DDR)", ScheduleIds = new[] { "{00000000-0000-0000-0000-000000000003}" }, Glyph = "\uE721", Description = "Keşif verisi (3)" },
            new CcmAction { Name = "Istemci Onarimi (RepairClient / ccmrepair)", ScheduleIds = new[] { "@REPAIR" }, Glyph = "\uE90F", Description = "ccmrepair arka planda (onay ister)" },
            new CcmAction { Name = "CcmExec (SMS Agent Host) Yeniden Baslat", ScheduleIds = new[] { "@RESTART" }, Glyph = "\uE72C", Description = "SMS Agent Host durdur/başlat (onay ister)" },
        };

        public static CcmAction Find(string name) { return All.FirstOrDefault(a => a.Name == name); }
    }

    public sealed class ActionResult
    {
        public string Hostname;
        public string Action;
        public OpState State = OpState.Fail;
        public string Result = "";
        public string Detail = "";
        public ReachResult Reach;
    }

    /// <summary>Invoke-SccmClientAction: root\ccm SMS_Client.TriggerSchedule / RepairClient, CcmExec restart (SCM).</summary>
    public static class CcmClientActions
    {
        public static ActionResult Execute(string host, CcmAction action, HostReachService reachSvc, ReachResult reach = null)
        {
            var r = new ActionResult { Hostname = host, Action = action.Name };
            if (reach == null) reach = reachSvc.Check(host);
            r.Reach = reach;
            if (!reach.DnsOk) { r.Result = "DNS: " + reach.DnsText + " - eylem gonderilemedi."; return r; }
            if (!reach.Online) { r.Result = "Cevrimdisi - eylem gonderilemedi. " + reach.Note; return r; }

            bool verified = reach.Identity == IdentityState.Verified;
            string suffix = verified ? "" : " (cihaz kimligi dogrulanamadi)";
            r.State = verified ? OpState.Ok : OpState.Warn;

            if (action.IsRepair)
            {
                try
                {
                    var sc = WmiConnector.Connect(host, "root\\ccm");
                    WmiConnector.InvokeClassMethod(sc, "SMS_Client", "RepairClient", null);
                    r.Result = "Onarim baslatildi" + suffix + " - ccmrepair arka planda calisir (birkac dakika surer, ajan bu sirada yeniden baslar).";
                    r.Detail = "root\\ccm SMS_Client.RepairClient cagrildi. Ilerleme: hedefte C:\\Windows\\CCM\\Logs\\ccmrepair.log";
                }
                catch (Exception ex)
                {
                    r.State = OpState.Fail;
                    r.Result = WmiErrorClassifier.Classify(ex).Text;
                    r.Detail = "RepairClient: " + ex.Message + "\r\nAjan WMI'si cevap vermiyorsa once 'CcmExec yeniden baslat' deneyin; ajan hic yoksa ccmsetup ile kurulum gerekir.";
                }
                return r;
            }

            if (action.IsRestart)
            {
                ServiceController sc = null;
                try
                {
                    sc = new ServiceController("CcmExec", host);
                    string before = sc.Status.ToString();
                    if (sc.Status != ServiceControllerStatus.Stopped)
                    {
                        // StopPending durumunda tekrar Stop() cagrilmaz
                        if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(90));
                    }
                    sc.Start();
                    try { sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60)); } catch { }
                    sc.Refresh();
                    string after = sc.Status.ToString();
                    if (after != "Running") r.State = OpState.Warn;
                    r.Result = "CcmExec: " + before + " -> " + after + suffix;
                    r.Detail = "SMS Agent Host (CcmExec) durdurulup baslatildi.";
                }
                catch (Exception ex)
                {
                    r.State = OpState.Fail;
                    string err = ErrorText.Innermost(ex);
                    r.Result = Regex.IsMatch(err, "was not found|bulunamad|1060", RegexOptions.IgnoreCase)
                        ? "SCCM ajani bulunmuyor (CcmExec servisi yok)."
                        : "CcmExec yeniden baslatilamadi: " + err;
                }
                finally { if (sc != null) sc.Dispose(); }
                return r;
            }

            var sent = new List<string>();
            System.Management.ManagementScope scope = null;
            foreach (var id in action.ScheduleIds)
            {
                try
                {
                    if (scope == null) scope = WmiConnector.Connect(host, "root\\ccm");
                    WmiConnector.InvokeClassMethod(scope, "SMS_Client", "TriggerSchedule", new Dictionary<string, object> { { "sScheduleID", id } });
                    sent.Add(id);
                }
                catch (Exception ex)
                {
                    r.State = OpState.Fail;
                    r.Result = WmiErrorClassifier.Classify(ex).Text;
                    r.Detail = "Basarisiz ScheduleID: " + id + "\r\n" + ex.Message;
                    if (sent.Count > 0) r.Detail += "\r\nOncesinde gonderilenler: " + string.Join(", ", sent);
                    return r;
                }
            }
            r.Result = "Gonderildi" + suffix;
            r.Detail = "Tetiklenen ScheduleID: " + string.Join(", ", sent);
            return r;
        }
    }

    public sealed class OsBuildInfo
    {
        public string Build = "";
        public string Detail = "";
    }

    /// <summary>Get-OsBuildLive: HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion -> Major.Minor.Build.UBR (SADECE OKUR).</summary>
    public static class OsBuildReader
    {
        public static OsBuildInfo Read(string host)
        {
            var r = new OsBuildInfo();
            try
            {
                var reg = new StdRegistry(host);
                const string key = "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion";
                string maj = reg.GetDwordText(key, "CurrentMajorVersionNumber");
                string min = reg.GetDwordText(key, "CurrentMinorVersionNumber");
                string build = reg.GetString(key, "CurrentBuildNumber");
                string ubr = reg.GetDwordText(key, "UBR");
                string disp = reg.GetString(key, "DisplayVersion");
                string prod = reg.GetString(key, "ProductName");
                if (string.IsNullOrEmpty(maj))
                {
                    var cv = reg.GetString(key, "CurrentVersion").Split('.');
                    maj = cv[0];
                    min = cv.Length > 1 ? cv[1] : "0";
                }
                r.Build = !string.IsNullOrEmpty(build) ? maj + "." + min + "." + build + (string.IsNullOrEmpty(ubr) ? "" : "." + ubr) : "Okunamadi";
                r.Detail = "OS Build (anlik, kayit defteri): " + r.Build + "  | " + prod + " " + disp;
            }
            catch (Exception ex) { r.Build = "Okunamadi"; r.Detail = "OS Build (anlik) okunamadi: " + ex.Message; }
            return r;
        }
    }
}
