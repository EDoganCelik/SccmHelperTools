using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SccmTool.Core
{
    public sealed class UpdateItem
    {
        public string Name = "";
        public string ArticleId = "";
        public int StateCode;
        public string State = "";
        public string Percent = "";
        public long ErrorRaw;
        public string ErrorCode = "";
        public string Deadline = "";
        public bool IsPending;
        public bool IsError;
        public bool IsComplete;
        public bool IsRebootWaiting;
    }

    public sealed class UpdateStatus
    {
        public bool Ok;
        public string Error = "";
        public List<UpdateItem> Items = new List<UpdateItem>();
        public int Pending, Errors, Complete, Total, RebootWaiting;
        /// <summary>Yok | Bekliyor | Bekliyor (zorunlu) | Sorgulanamadi</summary>
        public string RebootPending = "";
        public string LoggedOnUser = "";
        public string Summary = "";
        public DateTime At = DateTime.Now;

        public string DetailText()
        {
            var L = new List<string> { "Guncelleme durumu (istemci, CCM_SoftwareUpdate): " + Summary, "Yeniden baslatma: " + RebootPending + "  | Oturum acan: " + LoggedOnUser };
            if (Error.Length > 0) L.Add("Hata: " + Error);
            foreach (var i in Items)
                L.Add("- " + i.Name + (i.ArticleId.Length > 0 ? " (KB" + i.ArticleId + ")" : "") + " | Durum=" + i.State + " | Yuzde=" + i.Percent +
                      " | ErrorCode=" + (i.ErrorCode.Length > 0 ? i.ErrorCode : "0") + (i.Deadline.Length > 0 ? " | Son tarih=" + i.Deadline : ""));
            if (Ok && Items.Count == 0) L.Add("(Update kaydi yok)");
            return string.Join("\r\n", L);
        }
    }

    /// <summary>
    /// Güncelleme durumu İSTEMCİDEN (SADECE OKUR; RemoteServiceManager PatchChecker ile aynı kaynak):
    /// root\ccm\ClientSDK:CCM_SoftwareUpdate + CCM_ClientUtilities.DetermineIfRebootPending + Win32_ComputerSystem.UserName.
    /// RemoteServiceManager'dan farkı: erişim hatası "Bekleyen update yok" diye GİZLENMEZ, "Sorgulanamadi" yazılır.
    /// </summary>
    public static class UpdateStatusReader
    {
        public static readonly string[] PatchServices = { "CcmExec", "wuauserv", "BITS", "CryptSvc" };

        private static readonly HashSet<string> PendingStates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Available", "Submitted", "Detecting", "PreDownload", "Downloading", "WaitInstall", "Installing", "Verifying", "PendingUpdate", "WaitingRetry"
        };

        public static string MapEvaluationState(int state)
        {
            // Microsoft resmi tablosu (CCM_SoftwareUpdate.EvaluationState / ciJobState).
            // NOT: RemoteServiceManager eslemesi 5'ten itibaren bir kaymisti (13=InstallComplete, 14=Error); burada duzeltildi.
            switch (state)
            {
                case 0: return "None";
                case 1: return "Available";
                case 2: return "Submitted";
                case 3: return "Detecting";
                case 4: return "PreDownload";
                case 5: return "Downloading";
                case 6: return "WaitInstall";
                case 7: return "Installing";
                case 8: return "PendingSoftReboot";
                case 9: return "PendingHardReboot";
                case 10: return "WaitReboot";
                case 11: return "Verifying";
                case 12: return "InstallComplete";
                case 13: return "Error";
                case 14: return "WaitServiceWindow";
                case 15: return "WaitUserLogon";
                case 16: return "WaitUserLogoff";
                case 17: return "WaitJobUserLogon";
                case 18: return "WaitUserReconnect";
                case 19: return "PendingUserLogoff";
                case 20: return "PendingUpdate";
                case 21: return "WaitingRetry";
                case 22: return "WaitPresModeOff";
                case 23: return "WaitForOrchestration";
                default: return "Bilinmiyor(" + state.ToString(CultureInfo.InvariantCulture) + ")";
            }
        }

        public static UpdateItem MakeItem(string name, string articleId, int state, string percent, long err, DateTime? deadline)
        {
            var i = new UpdateItem
            {
                Name = name ?? "", ArticleId = articleId ?? "", StateCode = state, State = MapEvaluationState(state), Percent = percent ?? "",
                ErrorRaw = err, ErrorCode = HexCode.Format(err),
                Deadline = deadline.HasValue ? deadline.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : ""
            };
            i.IsPending = PendingStates.Contains(i.State);
            i.IsError = err != 0 || state == 13;
            i.IsComplete = !i.IsError && state == 12;
            i.IsRebootWaiting = state == 8 || state == 9 || state == 10;
            return i;
        }

        /// <summary>Sayım ve özet (PatchChecker.GetPatchStatusDetails ile aynı kural).</summary>
        public static void Summarize(UpdateStatus s)
        {
            s.Total = s.Items.Count;
            s.Pending = s.Items.Count(i => i.IsPending);
            s.Errors = s.Items.Count(i => i.IsError);
            s.Complete = s.Items.Count(i => i.IsComplete);
            s.RebootWaiting = s.Items.Count(i => i.IsRebootWaiting);
            if (!s.Ok) s.Summary = "Sorgulanamadi";
            else if (s.Total == 0) s.Summary = "Update kaydi yok";
            else if (s.Pending == 0 && s.Errors == 0) s.Summary = "Bekleyen update yok";
            else s.Summary = string.Format(CultureInfo.InvariantCulture, "Bekleyen update: {0} | Hatali update: {1} | Tamamlanan: {2} | Toplam: {3}",
                s.Pending, s.Errors, s.Complete, s.Total);
        }

        public static UpdateStatus Read(string host)
        {
            var s = new UpdateStatus();
            try
            {
                var sdk = WmiConnector.Connect(host, "root\\ccm\\ClientSDK");
                foreach (var u in WmiConnector.Query(sdk, "SELECT * FROM CCM_SoftwareUpdate"))
                {
                    s.Items.Add(MakeItem(u.Str("Name"), u.Str("ArticleID"), WmiExt.ToInt(u.Prop("EvaluationState")), u.Str("PercentComplete"),
                        WmiExt.ToLong(u.Prop("ErrorCode")) ?? 0, WmiDate.Parse(u.Prop("Deadline"))));
                }
                s.Ok = true;
                try
                {
                    var o = WmiConnector.InvokeClassMethod(sdk, "CCM_ClientUtilities", "DetermineIfRebootPending", null);
                    bool pend = WmiExt.ToBool(o.Prop("RebootPending")), hard = WmiExt.ToBool(o.Prop("IsHardRebootPending"));
                    s.RebootPending = hard ? "Bekliyor (zorunlu)" : pend ? "Bekliyor" : "Yok";
                }
                catch { s.RebootPending = "Sorgulanamadi"; }
            }
            catch (Exception ex)
            {
                s.Ok = false;
                s.Error = WmiErrorClassifier.Classify(ex).Text;
                s.RebootPending = "Sorgulanamadi";
            }
            if (s.RebootPending == "Yok" && s.Items.Any(i => i.IsRebootWaiting)) s.RebootPending = "Bekliyor";
            try
            {
                foreach (var o in WmiConnector.Query(host, "root\\cimv2", "SELECT UserName FROM Win32_ComputerSystem"))
                {
                    s.LoggedOnUser = o.Str("UserName");
                    break;
                }
                if (s.LoggedOnUser.Length == 0) s.LoggedOnUser = "-";
            }
            catch { s.LoggedOnUser = "Okunamadi"; }
            s.Items = s.Items.OrderByDescending(i => i.IsError).ThenByDescending(i => i.IsPending || i.IsRebootWaiting).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Summarize(s);
            s.At = DateTime.Now;
            return s;
        }
    }
}
