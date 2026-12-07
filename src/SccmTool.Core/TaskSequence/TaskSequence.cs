using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace SccmTool.Core
{
    public sealed class TsStepRow
    {
        public DateTime? Time;
        public string Step = "";
        public string ActionName = "";
        public string GroupName = "";
        public object ExitCode;
        public string LastStatusMessageID = "";
        public string LastStatusMessageIDName = "";
        public string ActionOutput = "";

        public static TsStepRow From(ManagementBaseObject s)
        {
            return new TsStepRow
            {
                Time = WmiDate.Parse(s.Prop("ExecutionTime")),
                Step = s.Str("Step"),
                ActionName = s.Str("ActionName"),
                GroupName = s.Str("GroupName"),
                ExitCode = s.Prop("ExitCode"),
                LastStatusMessageID = s.Str("LastStatusMessageID"),
                LastStatusMessageIDName = s.Str("LastStatusMessageIDName"),
                ActionOutput = s.Str("ActionOutput")
            };
        }

        public string ExitCodeText { get { return ExitCode == null ? "" : Convert.ToString(ExitCode, CultureInfo.InvariantCulture); } }
    }

    public sealed class TsStepInfo
    {
        public string Error = "";
        public TsStepRow Last;
        public TsStepRow Fail;
        public int Count;
        public List<string> AdvIds = new List<string>();
    }

    public sealed class TsClientState
    {
        public bool Ok;
        public string Error = "";
        public bool Policy;
        public string Required = "";
        public List<string> AdvIds = new List<string>();
        public int HistCount;
        public RegValues Hist;
        public DateTime? HistTime;
        public bool Running;
        public bool RunningThis;
        public DateTime? RunStart;
        public TsStepInfo Step;
        public string Detail = "";

        public static TsClientState NotRead(string why) { return new TsClientState { Ok = false, Error = why, Detail = "TS durumu okunmadi: " + why }; }
    }

    /// <summary>Get-TsClientState / Get-TsClientDetail: TS durumu İSTEMCİDEN (SADECE OKUR).</summary>
    public static class TsClientReader
    {
        public const string HistoryBase = "SOFTWARE\\Microsoft\\SMS\\Mobile Client\\Software Distribution\\Execution History\\System\\";

        public static TsClientState GetState(string host, string packageId)
        {
            var r = new TsClientState();
            var L = new List<string>();
            try
            {
                string pk = Wql.Escape(packageId);
                var pol = WmiConnector.Query(host, "root\\ccm\\policy\\machine\\actualconfig", "SELECT * FROM CCM_TaskSequence WHERE PKG_PackageID = '" + pk + "'");
                r.Policy = pol.Count > 0;
                r.AdvIds = pol.Select(p => p.Str("ADV_AdvertisementID")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
                if (r.Policy)
                {
                    r.Required = pol[0].Str("ADV_MandatoryAssignments");
                    L.Add("Politika: var (Deployment=" + pol[0].Str("ADV_AdvertisementID") + "; Zorunlu=" + r.Required + "; Tekrar=" + pol[0].Str("ADV_RepeatRunBehavior") + ")");
                }
                else L.Add("Politika: yok (actualconfig CCM_TaskSequence)");

                var reg = new StdRegistry(host);
                string bas = HistoryBase + packageId;
                var subs = reg.EnumKeys(bas);
                foreach (var s in subs)
                {
                    var v = reg.GetAllValues(bas + "\\" + s);
                    r.HistCount++;
                    DateTime? t = null;
                    DateTime dt;
                    if (DateTime.TryParse(v["_RunStartTime"], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) t = dt;
                    L.Add("Gecmis [" + s + "]: " + v);
                    if (r.Hist == null || (t.HasValue && (!r.HistTime.HasValue || t.Value > r.HistTime.Value))) { r.Hist = v; r.HistTime = t; }
                }
                if (subs.Count == 0) L.Add("Calisma gecmisi yok (HKLM\\" + bas + ")");

                var cim = WmiConnector.Connect(host, "root\\cimv2");
                var tsm = WmiConnector.Query(cim, "SELECT Name, CreationDate FROM Win32_Process WHERE Name = 'TsManager.exe'");
                r.Running = tsm.Count > 0;
                if (r.Running)
                {
                    r.RunStart = WmiDate.Parse(tsm[0].Prop("CreationDate"));
                    try
                    {
                        // calisan TS bu paket mi? (istek nesnesinin herhangi bir alaninda PackageID geciyor mu)
                        foreach (var q in WmiConnector.Query(host, "root\\ccm\\SoftMgmtAgent", "SELECT * FROM CCM_TSExecutionRequest"))
                            foreach (PropertyData pp in q.Properties)
                                if (WmiExt.ValueText(pp.Value, " ").IndexOf(packageId, StringComparison.OrdinalIgnoreCase) >= 0) r.RunningThis = true;
                    }
                    catch { }
                    L.Add("TsManager.exe calisiyor; bu TS'e ait istek: " + (r.RunningThis ? "var" : "bulunamadi (baska TS olabilir)"));
                }
                r.Ok = true;
            }
            catch (Exception ex) { r.Error = ex.Message; L.Add("Hata: " + ex.Message); }
            r.Detail = string.Join("\r\n", L);
            return r;
        }

        public static string GetDetail(string host, string packageId)
        {
            var L = new List<string>();
            string pk = Wql.Escape(packageId);
            Action<string, Func<List<ManagementObject>>, string[]> dump = (title, get, only) =>
            {
                L.Add("== " + title);
                try
                {
                    var rows = get();
                    if (rows.Count == 0) L.Add("   (kayit yok)");
                    foreach (var o in rows)
                    {
                        foreach (var kv in o.Dump(only))
                            if (!string.IsNullOrEmpty(kv.Value)) L.Add(string.Format(CultureInfo.InvariantCulture, "   {0,-32}: {1}", kv.Key, kv.Value));
                        L.Add("   " + new string('-', 40));
                    }
                }
                catch (Exception ex) { L.Add("   HATA: " + ex.Message); }
            };
            dump("ClientSDK CCM_Program (Software Center gorunumu)", () => WmiConnector.Query(host, "root\\ccm\\ClientSDK", "SELECT * FROM CCM_Program WHERE PackageID = '" + pk + "'"), null);
            dump("Politika CCM_TaskSequence (actualconfig)", () => WmiConnector.Query(host, "root\\ccm\\policy\\machine\\actualconfig", "SELECT * FROM CCM_TaskSequence WHERE PKG_PackageID = '" + pk + "'"),
                new[] { "ADV_AdvertisementID", "PKG_PackageID", "PKG_Name", "ADV_MandatoryAssignments", "ADV_RepeatRunBehavior", "ADV_ActiveTime", "PRG_ProgramID" });
            dump("Calisan TS istegi (SoftMgmtAgent CCM_TSExecutionRequest)", () => WmiConnector.Query(host, "root\\ccm\\SoftMgmtAgent", "SELECT * FROM CCM_TSExecutionRequest"), null);
            dump("TS surecleri (TsManager / TSProgressUI)", () => WmiConnector.Query(host, "root\\cimv2", "SELECT Name, ProcessId, CreationDate FROM Win32_Process WHERE Name = 'TsManager.exe' OR Name = 'TSProgressUI.exe'"),
                new[] { "Name", "ProcessId", "CreationDate" });
            L.Add("== Kayit defteri / politika / calisan TS (Get-TsClientState)");
            L.Add(GetState(host, packageId).Detail);
            return string.Join("\r\n", L);
        }
    }

    /// <summary>TS adım adları SADECE SMS Provider'da (SMS_TaskSequenceExecutionStatus).</summary>
    public static class TsStepReader
    {
        public static uint? GetResourceId(SmsSite site, ManagementScope scope, string host)
        {
            string sh = Wql.Escape(HostName.Short(host));
            var dev = site.Query(scope, "SELECT ResourceId, Client, Obsolete FROM SMS_R_System WHERE Name = '" + sh + "'");
            var d = dev.FirstOrDefault(x => WmiExt.ToInt(x.Prop("Client")) == 1 && WmiExt.ToInt(x.Prop("Obsolete")) != 1) ?? dev.FirstOrDefault();
            if (d == null) return null;
            return WmiExt.ToUInt(d.Prop("ResourceId"));
        }

        public static List<string> GetAdvIds(SmsSite site, ManagementScope scope, string packageId, IEnumerable<string> known)
        {
            var ids = new List<string>((known ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrEmpty(x)));
            if (!string.IsNullOrEmpty(packageId))
            {
                try
                {
                    foreach (var a in site.Query(scope, "SELECT AdvertisementID FROM SMS_Advertisement WHERE PackageID = '" + Wql.Escape(packageId) + "'"))
                        ids.Add(a.Str("AdvertisementID"));
                }
                catch { }
            }
            return ids.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<TsStepRow> Rows(SmsSite site, ManagementScope scope, uint rid, IList<string> adv)
        {
            string w = string.Join(" OR ", adv.Select(a => "AdvertisementID = '" + Wql.Escape(a) + "'"));
            return site.Query(scope, "SELECT * FROM SMS_TaskSequenceExecutionStatus WHERE ResourceID = " + rid.ToString(CultureInfo.InvariantCulture) + " AND (" + w + ")")
                .Select(TsStepRow.From).ToList();
        }

        /// <summary>Get-TsStepInfo: Last (en son bildirilen adım), Fail (en son ExitCode≠0). Sadece ActionName dolu satırlar adımdır.</summary>
        public static TsStepInfo GetStepInfo(SmsSite site, string host, string packageId, IEnumerable<string> advIds, DateTime? since)
        {
            var r = new TsStepInfo();
            try
            {
                var scope = site.Scope();
                var rid = GetResourceId(site, scope, host);
                if (!rid.HasValue) { r.Error = "SCCM kaydi yok"; return r; }
                r.AdvIds = GetAdvIds(site, scope, packageId, advIds);
                if (r.AdvIds.Count == 0) { r.Error = "Deployment bulunamadi"; return r; }
                foreach (var s in Rows(site, scope, rid.Value, r.AdvIds))
                {
                    var t = s.Time;
                    if (since.HasValue && t.HasValue && t.Value < since.Value.AddMinutes(-2)) continue;   // onceki calismalar
                    r.Count++;
                    if (s.ActionName.Trim().Length == 0) continue;   // TS motorunun genel mesajlari (11140 / 11141 / 11171...)
                    if (r.Last == null || (t.HasValue && (!r.Last.Time.HasValue || t.Value > r.Last.Time.Value))) r.Last = s;
                    string ec = s.ExitCodeText;
                    if (s.ExitCode != null && ec != "0" && (r.Fail == null || (t.HasValue && (!r.Fail.Time.HasValue || t.Value > r.Fail.Time.Value)))) r.Fail = s;
                }
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        /// <summary>Get-TsStepHistory: cihazın bu TS için bildirdiği TÜM adımlar (en yeni üstte), metin.</summary>
        public static string GetHistory(SmsSite site, string host, string packageId, string deploymentId)
        {
            var L = new List<string>();
            try
            {
                var scope = site.Scope();
                var rid = GetResourceId(site, scope, host);
                if (!rid.HasValue) return "SCCM kaydi yok.";
                var adv = GetAdvIds(site, scope, packageId, new[] { deploymentId });
                if (adv.Count == 0) return "Bu paket icin deployment bulunamadi: " + packageId;
                var rows = Rows(site, scope, rid.Value, adv).OrderByDescending(x => x.Time ?? DateTime.MinValue).ToList();
                L.Add("ResourceID=" + rid.Value + "  Deployment(lar)=" + string.Join(", ", adv) + "  Kayit=" + rows.Count + "  (istemci adimi BITINCE bildirir; sunucuya gecikmeli yansiyabilir)");
                L.Add(string.Format(CultureInfo.InvariantCulture, "{0,-19}  {1,4}  {2,-12}  {3,-40}  {4,-25}  {5}", "Zaman", "Step", "ExitCode", "Adim", "Grup", "Mesaj"));
                foreach (var s in rows.Take(300))
                {
                    string hex = s.ExitCode != null && s.ExitCodeText != "0" ? HexCode.Always(WmiExt.ToLong(s.ExitCode) ?? 0) : "0";
                    L.Add(string.Format(CultureInfo.InvariantCulture, "{0,-19}  {1,4}  {2,-12}  {3,-40}  {4,-25}  {5} {6}",
                        s.Time.HasValue ? s.Time.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "", s.Step, hex, s.ActionName, s.GroupName, s.LastStatusMessageID, s.LastStatusMessageIDName));
                    string o = s.ActionOutput ?? "";
                    if (hex != "0" && o.Length > 0) L.Add("      Cikti: " + (o.Length > 1500 ? o.Substring(0, 1500) + " ..." : o));
                }
            }
            catch (Exception ex) { L.Add("Hata: " + ex.Message); }
            return string.Join("\r\n", L);
        }
    }

    public sealed class TsStateRule
    {
        public string Pattern = "";
        public string Value = "";
        public TsStateRule() { }
        public TsStateRule(string p, string v) { Pattern = p; Value = v; }
    }

    public sealed class TsView
    {
        public string Durum = "";
        public string Adim = "";
        public string Kod = "";
        public string Zaman = "";
        public string Detail = "";
        public string RawState = "";
    }

    /// <summary>ConvertTo-TsView + $script:TsStateMap (sıralı eşleme, yapılandırılabilir).</summary>
    public static class TsStateMapper
    {
        public static readonly string[] States = { "BASARILI", "HATA", "CALISIYOR", "BEKLIYOR", "HEDEF_DEGIL", "DURUM_YOK" };

        public static List<TsStateRule> DefaultMap()
        {
            return new List<TsStateRule>
            {
                new TsStateRule("Success", "BASARILI"),
                new TsStateRule("Fail|Error|Abort|Cancel", "HATA"),
                new TsStateRule("Run|Progress|Execut|Start|Reboot", "CALISIYOR"),
                new TsStateRule("Wait|Pending|Download|Content|Queue", "BEKLIYOR"),
            };
        }

        private static bool Rx(string s, string p)
        {
            try { return Regex.IsMatch(s ?? "", p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); } catch { return false; }
        }

        public static bool IsFailedHistory(RegValues h)
        {
            if (h == null) return false;
            string st = h["_State"];
            string code = h["SuccessOrFailureCode"];
            return Rx(st, "Fail|Error|Abort|Cancel") || (code != "" && code != "0" && !Rx(st, "Success"));
        }

        public static TsView Map(TsClientState s, IList<TsStateRule> map)
        {
            if (map == null || map.Count == 0) map = DefaultMap();
            var v = new TsView();
            string raw = "";
            if (s == null || !s.Ok) v.Durum = "DURUM_YOK";
            else
            {
                var h = s.Hist;
                if (h != null) raw = h["_State"];
                if (s.HistTime.HasValue) v.Zaman = s.HistTime.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                else if (h != null) v.Zaman = h["_RunStartTime"];
                if (s.RunningThis) v.Durum = "CALISIYOR";
                else if (h != null)
                {
                    foreach (var m in map) if (Rx(raw, m.Pattern)) { v.Durum = m.Value; break; }
                    if (v.Durum.Length == 0) v.Durum = HexCode.Format(h["SuccessOrFailureCode"]).Length > 0 ? "HATA" : "DURUM_YOK";
                }
                else if (s.Policy) v.Durum = "BEKLIYOR";
                else v.Durum = "HEDEF_DEGIL";

                if (v.Durum == "HATA" && h != null) v.Kod = HexCode.Format(h["SuccessOrFailureCode"]);
                var st = s.Step;
                if (st != null && v.Durum == "CALISIYOR" && st.Last != null) v.Adim = st.Last.ActionName;
                else if (st != null && v.Durum == "HATA")
                {
                    var f = st.Fail ?? st.Last;
                    if (f != null) { v.Adim = f.ActionName; if (v.Kod.Length == 0) v.Kod = HexCode.Format(f.ExitCode); }
                }
                if (v.Adim.Length == 0 && (v.Durum == "CALISIYOR" || v.Durum == "HATA"))
                {
                    if (st == null) v.Adim = "SCCM baglantisi yok";
                    else if (st.Error == "SCCM kaydi yok") v.Adim = "SCCM kaydi yok";
                    else if (st.Error.Length > 0) v.Adim = "Adim sorgulanamadi";
                    else v.Adim = "Adim henuz SCCM'de yok";
                }
            }
            v.RawState = raw;

            string d = "TS durumu (istemci): " + v.Durum;
            if (s != null && s.Ok)
            {
                d += "  | Politika: " + (s.Policy ? "var" : "yok") + "  | Calisma gecmisi: " + s.HistCount + " kayit";
                if (s.Hist != null)
                    d += "\r\n  En yeni: _State=" + raw + "  _RunStartTime=" + s.Hist["_RunStartTime"] + "  SuccessOrFailureCode=" + s.Hist["SuccessOrFailureCode"] +
                         " (" + HexCode.Format(s.Hist["SuccessOrFailureCode"]) + ")  SuccessOrFailureReason=" + s.Hist["SuccessOrFailureReason"];
            }
            if (s != null && s.Step != null)
            {
                var st = s.Step;
                d += "\r\n  Adim bilgisi (SMS Provider, istemci her adim BITINCE bildirir): " + st.Count + " kayit" + (st.Error.Length > 0 ? " - " + st.Error : "");
                foreach (var p in new[] { Tuple.Create("Son bildirilen adim", st.Last), Tuple.Create("Basarisiz adim", st.Fail) })
                {
                    var x = p.Item2;
                    if (x == null) continue;
                    string o = x.ActionOutput ?? "";
                    if (o.Length > 1500) o = o.Substring(0, 1500) + " ...";
                    d += "\r\n  " + p.Item1 + ": Step=" + x.Step + " '" + x.ActionName + "' Grup='" + x.GroupName + "' ExitCode=" + x.ExitCodeText + " (" + HexCode.Format(x.ExitCode) + ") Zaman=" +
                         (x.Time.HasValue ? x.Time.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "") +
                         "\r\n    Mesaj: " + x.LastStatusMessageID + " " + x.LastStatusMessageIDName + (o.Length > 0 ? "\r\n    Cikti: " + o : "");
                }
            }
            else if (v.Durum == "CALISIYOR" || v.Durum == "HATA") d += "\r\n  Adim bilgisi: SCCM'e bagli degil ('Baglan') - adim adi SMS Provider'dan okunur.";
            if (s != null && s.Step != null && s.Step.AdvIds.Count > 0) d += "\r\n  Adim sorgusundaki deployment(lar): " + string.Join(", ", s.Step.AdvIds);
            if (s != null && !string.IsNullOrEmpty(s.Detail)) d += "\r\n" + s.Detail;
            v.Detail = d;
            return v;
        }
    }

    public sealed class TsTriggerResult
    {
        public string Hostname = "";
        public string DnsStatus = "";
        public string OnlineText = "";
        public bool IsOnline;
        public string CcmExec = "";
        public string Code = "Hata";   // Tetiklendi | DryRun | Atlandi | Politika yok | Hata
        public string Reason = "";
        public string Detail = "";
    }

    /// <summary>
    /// Invoke-TsTrigger: Online + Doğrulandı + CcmExec Running şartı; CCM_Program yoksa Machine Policy + en fazla N sn bekleme;
    /// CCM_ProgramsManager.ExecuteProgram (Software Center "Yükle" ile aynı çağrı). İstemci politikası DEĞİŞTİRİLMEZ.
    /// </summary>
    public static class TsTrigger
    {
        public static TsTriggerResult Trigger(string host, string packageId, bool dryRun, int policyWaitSec, HostReachService reachSvc, CancellationToken ct)
        {
            var r = new TsTriggerResult { Hostname = host };
            var d = new List<string>();
            try
            {
                var reach = reachSvc.Check(host);
                r.DnsStatus = reach.DnsText; r.OnlineText = reach.OnlineText; r.IsOnline = reach.Online;
                if (!reach.Online) { r.Code = "Atlandi"; r.Reason = reach.Note.Length > 0 ? reach.Note : "Cevrimdisi"; return r; }
                if (reach.Identity != IdentityState.Verified) { r.Code = "Atlandi"; r.Reason = "Kimlik dogrulanamadi (sadece ping listesi)"; return r; }

                var svc = ServiceStatusReader.Check(host, new string[0], false);
                r.CcmExec = svc.CcmExec;
                if (svc.CcmExec == "Yok") { r.Code = "Atlandi"; r.Reason = "CcmExec servisi yok"; return r; }
                if (svc.CcmExec == "Erisilemedi") { r.Code = "Atlandi"; r.Reason = "CcmExec sorgulanamadi: " + svc.Note; return r; }
                if (svc.CcmExec != "Running") { r.Code = "Atlandi"; r.Reason = "CcmExec servisi " + svc.CcmExec; return r; }

                var sdk = WmiConnector.Connect(host, "root\\ccm\\ClientSDK");
                string q = "SELECT * FROM CCM_Program WHERE PackageID = '" + Wql.Escape(packageId) + "'";
                var p = WmiConnector.Query(sdk, q);
                if (p.Count == 0)
                {
                    if (dryRun) { r.Code = "Politika yok"; r.Reason = "TS istemcide yok (DRY-RUN: Machine Policy istenmedi)"; return r; }
                    var ccm = WmiConnector.Connect(host, "root\\ccm");
                    foreach (var sid in CcmActionCatalog.MachinePolicy)
                        WmiConnector.InvokeClassMethod(ccm, "SMS_Client", "TriggerSchedule", new Dictionary<string, object> { { "sScheduleID", sid } });
                    d.Add("TS istemcide yoktu; Machine Policy Retrieval + Evaluation tetiklendi, en fazla " + policyWaitSec + " sn beklendi.");
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (p.Count == 0 && sw.Elapsed.TotalSeconds < policyWaitSec)
                    {
                        if (ct.WaitHandle.WaitOne(10000)) ct.ThrowIfCancellationRequested();
                        p = WmiConnector.Query(sdk, q);
                    }
                    if (p.Count == 0) { r.Code = "Politika yok"; r.Reason = "TS politikasi " + policyWaitSec + " sn icinde istemciye ulasmadi"; r.Detail = string.Join("\r\n", d); return r; }
                }
                var p0 = p[0];
                d.Add("Istemcideki TS (CCM_Program): PackageID=" + p0.Str("PackageID") + " ProgramID=" + p0.Str("ProgramID") + " Ad=" + p0.Str("Name") +
                      " LastRunStatus=" + p0.Str("LastRunStatus") + " EvaluationState=" + p0.Str("EvaluationState") + " ErrorCode=" + p0.Str("ErrorCode"));
                if (dryRun) { r.Code = "DryRun"; r.Reason = "Tetiklenecekti"; r.Detail = string.Join("\r\n", d); return r; }

                var o = WmiConnector.InvokeClassMethod(sdk, "CCM_ProgramsManager", "ExecuteProgram", new Dictionary<string, object>
                {
                    { "PackageID", p0.Str("PackageID") },
                    { "ProgramID", p0.Str("ProgramID") }
                });
                long rv = WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0;
                d.Add("ExecuteProgram ReturnValue = " + HexCode.Always(rv));
                if (rv == 0) r.Code = "Tetiklendi";
                else { r.Code = "Hata"; r.Reason = "ExecuteProgram " + HexCode.Always(rv); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                r.Code = "Hata"; r.Reason = WmiErrorClassifier.Classify(ex).Text;
                d.Add("Hata: " + ex.Message);
            }
            r.Detail = string.Join("\r\n", d);
            return r;
        }
    }
}
