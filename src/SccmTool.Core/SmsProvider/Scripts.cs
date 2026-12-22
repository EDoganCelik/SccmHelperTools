using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;
using System.Xml;

namespace SccmTool.Core
{
    public sealed class CmScript
    {
        public string Guid = "";
        public string Name = "";
        public string Author = "";
        public int Approval;
        public string ApprovalText = "";
        public string Version = "";
        public string RelPath = "";
        public bool IsApproved { get { return Approval == 3; } }
        public string Display { get { return Guid.Length == 0 ? Name : Name + "   [" + ApprovalText + "]  v" + Version; } }
        public override string ToString() { return Display; }
    }

    public sealed class RunScriptParam
    {
        public string Param = "";
        public bool HasParams;
    }

    /// <summary>SMS_Scripts kataloğu, içerik çözme, Run Script parametresi.</summary>
    public static class ScriptCatalog
    {
        public static List<CmScript> List(SmsSite site)
        {
            var list = new List<CmScript>();
            foreach (var s in site.Query("SELECT ScriptGuid, ScriptName, Author, ApprovalState, ScriptVersion FROM SMS_Scripts"))
            {
                int a = WmiExt.ToInt(s.Prop("ApprovalState"));
                string at;
                switch (a)
                {
                    case 0: at = "Onay bekliyor"; break;
                    case 1: at = "Reddedildi"; break;
                    case 3: at = "Onayli"; break;
                    default: at = "Durum " + a; break;
                }
                list.Add(new CmScript
                {
                    Guid = s.Str("ScriptGuid"), Name = s.Str("ScriptName"), Author = s.Str("Author"),
                    Approval = a, ApprovalText = at, Version = s.Str("ScriptVersion"), RelPath = s.Path.RelativePath
                });
            }
            return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Script / ParamsDefinition "lazy" özelliktir; tam nesne yol ile yeniden alınır.</summary>
        public static ManagementObject GetFull(SmsSite site, string relPath)
        {
            var mo = new ManagementObject(site.Scope(), new ManagementPath(relPath), null);
            mo.Get();
            return mo;
        }

        /// <summary>FF FE BOM ya da baytların ¼'ünden fazlası 0x00 ise UTF-16LE, aksi halde UTF-8.</summary>
        public static string DecodeContent(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            int nul = bytes.Count(b => b == 0);
            string text;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) text = Encoding.Unicode.GetString(bytes);
            else if (nul > bytes.Length / 4.0) text = Encoding.Unicode.GetString(bytes);
            else text = Encoding.UTF8.GetString(bytes);
            return text.TrimStart('﻿');
        }

        public static string GetText(SmsSite site, string relPath)
        {
            var full = GetFull(site, relPath);
            string b64 = full.Str("Script");
            if (string.IsNullOrWhiteSpace(b64)) return "(Script icerigi okunamadi)";
            return DecodeContent(Convert.FromBase64String(b64));
        }

        /// <summary>InitiateClientOperationEx 'Param': Base64(UTF8(XML)). ScriptHash SMS_Scripts'ten. Parametresiz.</summary>
        public static RunScriptParam BuildParam(SmsSite site, string relPath)
        {
            var full = GetFull(site, relPath);
            string xml = string.Format(CultureInfo.InvariantCulture,
                "<ScriptContent ScriptGuid='{0}'><ScriptVersion>{1}</ScriptVersion><ScriptType>{2}</ScriptType><ScriptHash ScriptHashAlg='SHA256'>{3}</ScriptHash><ScriptParameters></ScriptParameters><ParameterGroupHash ParameterHashAlg='SHA256'></ParameterGroupHash></ScriptContent>",
                full.Str("ScriptGuid"), full.Str("ScriptVersion"), full.Str("ScriptType"), full.Str("ScriptHash"));
            bool hasParams = false;
            try
            {
                string pd = full.Str("ParamsDefinition");
                if (!string.IsNullOrWhiteSpace(pd))
                {
                    string pxml = Encoding.UTF8.GetString(Convert.FromBase64String(pd)).TrimStart('﻿');
                    // DTD / dış varlık işlenmez (XXE ve varlık genişletme saldırılarına kapalı)
                    var doc = new XmlDocument { XmlResolver = null };
                    using (var xr = XmlReader.Create(new System.IO.StringReader(pxml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                        doc.Load(xr);
                    if (doc.DocumentElement != null && doc.DocumentElement.ChildNodes.Count > 0) hasParams = true;
                }
            }
            catch { }
            return new RunScriptParam { Param = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml)), HasParams = hasParams };
        }
    }

    public sealed class ScriptSendResult
    {
        public string Action = "";
        public OpState State = OpState.Fail;
        public string Result = "";
        public string Output = "";
        public int? ExitCode;
        public string Detail = "";
        public bool Pending;
        public uint? ResourceId;
        public uint? OperationId;
        public DateTime? SentAt;
    }

    /// <summary>Send-SccmScript: SMS_ClientOperation.InitiateClientOperationEx (Type 135). Sonucu BEKLEMEZ.</summary>
    public static class RunScriptService
    {
        public static ScriptSendResult Send(SmsSite site, string host, CmScript script, string paramB64, SccmDeviceInfo info)
        {
            var r = new ScriptSendResult { Action = "Script: " + script.Name };
            if (info == null)
            {
                try { info = DeviceRepository.Find(DeviceRepository.GetDeviceMap(site, new[] { host }), host); }
                catch (Exception ex) { info = new SccmDeviceInfo { Ok = false, Error = ex.Message }; }
            }
            if (info == null) { r.Result = "SCCM sorgusu basarisiz: kayit bilgisi yok"; return r; }
            if (!info.Ok) { r.Result = "SCCM sorgusu basarisiz: " + info.Error; return r; }
            if (info.Dev == null)
            {
                r.Result = info.Cands.Count > 0 ? "SCCM ajani bulunmuyor (cihaz kaydi var ama istemci yuklu degil/obsolete)." : "SCCM ajani bulunmuyor (cihaz SCCM'de kayitli degil).";
                return r;
            }
            uint rid = info.Dev.ResourceId;
            try
            {
                var o = WmiConnector.InvokeClassMethod(site.Scope(), "SMS_ClientOperation", "InitiateClientOperationEx", new Dictionary<string, object>
                {
                    { "Param", paramB64 },
                    { "RandomizationWindow", 0u },
                    { "TargetCollectionID", "" },
                    { "TargetResourceIDs", new uint[] { rid } },
                    { "Type", 135u }
                });
                long rv = WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0;
                if (rv != 0) { r.Result = "Script gonderilemedi (ReturnValue=" + rv + ")."; return r; }
                var op = o.Prop("OperationID");
                if (op != null) r.OperationId = WmiExt.ToUInt(op);
            }
            catch (Exception ex)
            {
                var why = WmiErrorClassifier.Classify(ex);
                r.Result = why.Kind == WmiFailKind.Access ? "Script gonderilemedi: SCCM yetkisi yok (Run Script izni gerekli)." : "Script gonderilemedi: " + ex.Message;
                return r;
            }
            r.Pending = true; r.ResourceId = rid; r.SentAt = DateTime.Now;
            r.State = OpState.Pending; r.Result = "Gonderildi, sonuc bekleniyor";
            return r;
        }
    }

    /// <summary>SMS_ScriptsExecutionStatus satırı (eşleşme için gereken alanlar).</summary>
    public sealed class ScriptStatusRow
    {
        public bool HasTaskId, HasOp, HasLut;
        public string TaskId = "";
        public uint ClientOperationId;
        public DateTime? LastUpdateTime;
        public int? ExitCode;
        public string Output = "";

        public static ScriptStatusRow From(ManagementBaseObject o)
        {
            var r = new ScriptStatusRow
            {
                HasTaskId = o.HasProp("TaskID"),
                HasOp = o.HasProp("ClientOperationId"),
                HasLut = o.HasProp("LastUpdateTime"),
                TaskId = o.Str("TaskID"),
                ClientOperationId = WmiExt.ToUInt(o.Prop("ClientOperationId")),
                LastUpdateTime = WmiDate.Parse(o.Prop("LastUpdateTime")),
                Output = o.Str("ScriptOutput")
            };
            var ec = o.Prop("ScriptExitCode");
            if (ec != null) r.ExitCode = WmiExt.ToInt(ec);
            return r;
        }
    }

    public sealed class ScriptRowMatch
    {
        public bool Seen;
        public ScriptStatusRow Status;
    }

    public sealed class PollItem
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Host = "";
        public SmsSite Site;
        public string ScriptGuid = "";
        public uint Rid;
        public uint? Op;
        public string TaskId = "";
        public DateTime Start;
        public int TimeoutSec;
        public DateTime Deadline;
        public bool Seen;
        public object Tag;
        internal int Phase;   // 0 yoklama, 1 analiz, 2 bitti
        public Action<PollItem, PollOutcome> OnComplete;
    }

    public sealed class PollOutcome
    {
        public bool HasStatus;
        public int? ExitCode;
        public string Output = "";
        public OpState VerdictState;
        public string VerdictText = "";
        public bool Cancelled;
    }

    public sealed class Verdict
    {
        public OpState State;
        public string Text = "";
    }

    /// <summary>Get-NoResponseVerdict: cevrimdisi / IP baska cihazda / SCCM ajani yok / cevrimici ama calismadi.</summary>
    public static class ScriptVerdict
    {
        public static Verdict Analyze(string host, int timeoutSec, HostReachService reachSvc)
        {
            var reach = reachSvc.Check(host);
            if (!reach.DnsOk) return new Verdict { State = OpState.Fail, Text = "Cevrimdisi oldugu icin script calismadi (DNS: " + reach.DnsText + ")." };
            if (!reach.Online) return new Verdict { State = OpState.Fail, Text = "Cevrimdisi oldugu icin script calismadi. " + reach.Note };
            string pre = reach.Identity == IdentityState.Verified ? "Cevrimici" : reach.Identity == IdentityState.Exempt ? "Ping var (sadece ping)" : "Ping var (kimlik dogrulanamadi)";
            if (reach.Identity == IdentityState.Exempt) return new Verdict { State = OpState.Warn, Text = pre + " - script calismadi (" + timeoutSec + " sn icinde SCCM'den yanit gelmedi)." };
            string cc = ServiceStatusReader.Check(host, new string[0], false).CcmExec;
            if (cc == "Yok") return new Verdict { State = OpState.Fail, Text = "SCCM ajani bulunmuyor (CcmExec servisi yok)." };
            if (cc == "Erisilemedi") return new Verdict { State = OpState.Warn, Text = pre + " - script calismadi (CcmExec sorgulanamadi)." };
            if (cc != "Running") return new Verdict { State = OpState.Warn, Text = pre + " - script calismadi (CcmExec servisi " + cc + ")." };
            return new Verdict { State = OpState.Warn, Text = pre + " - script calismadi (" + timeoutSec + " sn icinde SCCM'den yanit gelmedi)." };
        }
    }

    /// <summary>
    /// TOPLU yoklama: tek arka plan döngüsü, en fazla 4 sn'de bir, tüm bekleyenler için grup başına tek sorgu
    /// (SMS_ScriptsExecutionTask + SMS_ScriptsExecutionStatus). Süresi dolanlar için "neden cevap gelmedi" analizi.
    /// </summary>
    public sealed class ScriptResultPoller : IDisposable
    {
        private readonly object _gate = new object();
        private readonly List<PollItem> _items = new List<PollItem>();
        private readonly IUiSink _sink;
        private readonly JobRunner _runner;
        private readonly HostReachService _reach;
        private readonly Thread _thread;
        private volatile bool _stop;
        private DateTime _lastPoll = DateTime.MinValue;

        public int PollCount { get; private set; }
        public string LastError { get; private set; }
        public int Count { get { lock (_gate) return _items.Count; } }
        public event EventHandler Changed;

        public ScriptResultPoller(IUiSink sink, JobRunner runner, HostReachService reach)
        {
            _sink = sink; _runner = runner; _reach = reach;
            LastError = "";
            _thread = new Thread(Loop) { IsBackground = true, Name = "ScriptPoller" };
            _thread.Start();
        }

        public void Add(PollItem item)
        {
            item.Deadline = item.Start.AddSeconds(item.TimeoutSec);
            lock (_gate) _items.Add(item);
            RaiseChanged();
        }

        /// <summary>İptal: bekleyenler listeden çıkarılır (gönderilmiş script geri ALINAMAZ).</summary>
        public List<PollItem> Cancel(Func<PollItem, bool> predicate)
        {
            List<PollItem> removed;
            lock (_gate)
            {
                removed = _items.Where(predicate).ToList();
                foreach (var i in removed) { i.Phase = 2; _items.Remove(i); }
            }
            RaiseChanged();
            return removed;
        }

        private void RaiseChanged()
        {
            var h = Changed;
            if (h != null) _sink.Post(() => h(this, EventArgs.Empty));
        }

        private void Complete(PollItem it, PollOutcome o)
        {
            lock (_gate)
            {
                if (it.Phase == 2) return;
                it.Phase = 2;
                _items.Remove(it);
            }
            var cb = it.OnComplete;
            _sink.Post(() => { if (cb != null) cb(it, o); });
            RaiseChanged();
        }

        private void Loop()
        {
            while (!_stop)
            {
                Thread.Sleep(1000);
                try { Tick(); } catch (Exception ex) { LastError = ex.Message; }
            }
        }

        private void Tick()
        {
            DateTime now = DateTime.Now;
            List<PollItem> expired, wait;
            lock (_gate)
            {
                expired = _items.Where(i => i.Phase == 0 && now >= i.Deadline).ToList();
                foreach (var i in expired) i.Phase = 1;
                wait = _items.Where(i => i.Phase == 0 && (now - i.Start).TotalSeconds >= 3).ToList();
            }
            foreach (var it in expired)
            {
                var item = it;
                _runner.EnqueueHostWork(() =>
                {
                    Verdict v;
                    try { v = ScriptVerdict.Analyze(item.Host, item.TimeoutSec, _reach); }
                    catch (Exception ex) { v = new Verdict { State = OpState.Warn, Text = item.TimeoutSec + " sn icinde yanit gelmedi; sebep analizi yapilamadi (" + ex.Message + ")." }; }
                    Complete(item, new PollOutcome { HasStatus = false, VerdictState = v.State, VerdictText = v.Text });
                });
            }
            if (wait.Count == 0 || (now - _lastPoll).TotalSeconds < 4) return;
            _lastPoll = now;
            PollCount++;
            Poll(wait);
        }

        private void Poll(List<PollItem> items)
        {
            string firstErr = "";
            foreach (var g in items.GroupBy(i => i.Site.Server + "|" + i.Site.SiteCode + "|" + i.ScriptGuid, StringComparer.OrdinalIgnoreCase))
            {
                var first = g.First();
                var site = first.Site;
                ManagementScope scope;
                try { scope = site.Scope(); }
                catch (Exception ex) { if (firstErr.Length == 0) firstErr = ex.Message; continue; }
                foreach (var part in Wql.Chunk(g.ToList(), 100))
                {
                    // TaskID'si henuz bilinmeyenler icin tek sorgu
                    var taskMap = new Dictionary<uint, string>();
                    var noTask = part.Where(p => string.IsNullOrEmpty(p.TaskId) && p.Op.HasValue && p.Op.Value != 0).ToList();
                    if (noTask.Count > 0)
                    {
                        try
                        {
                            foreach (var t in site.Query(scope, "SELECT TaskID, ClientOperationId FROM SMS_ScriptsExecutionTask WHERE " + Wql.OrClause(noTask.Select(p => p.Op.Value), "ClientOperationId")))
                                taskMap[WmiExt.ToUInt(t.Prop("ClientOperationId"))] = t.Str("TaskID");
                        }
                        catch { }
                    }

                    var byRid = new Dictionary<uint, List<ScriptStatusRow>>();
                    try
                    {
                        string q = "SELECT * FROM SMS_ScriptsExecutionStatus WHERE ScriptGuid = '" + Wql.Escape(first.ScriptGuid) + "' AND (" + Wql.OrClause(part.Select(p => p.Rid), "ResourceID") + ")";
                        foreach (var row in site.Query(scope, q).Consume())
                        {
                            uint k = WmiExt.ToUInt(row.Prop("ResourceID"));
                            List<ScriptStatusRow> l;
                            if (!byRid.TryGetValue(k, out l)) { l = new List<ScriptStatusRow>(); byRid[k] = l; }
                            l.Add(ScriptStatusRow.From(row));
                        }
                    }
                    catch (Exception ex) { if (firstErr.Length == 0) firstErr = ex.Message; continue; }

                    foreach (var it in part)
                    {
                        string tid = it.TaskId;
                        string mapped;
                        if (string.IsNullOrEmpty(tid) && it.Op.HasValue && taskMap.TryGetValue(it.Op.Value, out mapped)) { tid = mapped; it.TaskId = mapped; }
                        List<ScriptStatusRow> rows;
                        byRid.TryGetValue(it.Rid, out rows);
                        var m = SelectRow(rows, tid, it.Op, it.Start);
                        if (m.Seen) it.Seen = true;
                        if (m.Status != null)
                        {
                            bool stillPolling;
                            lock (_gate) stillPolling = it.Phase == 0;
                            if (stillPolling) Complete(it, new PollOutcome { HasStatus = true, ExitCode = m.Status.ExitCode, Output = m.Status.Output });
                        }
                    }
                }
            }
            LastError = firstErr;
        }

        /// <summary>
        /// Select-ScriptStatusRow: BU çalıştırmaya ait satır. Eşleşme sırası: TaskID -> ClientOperationId -> LastUpdateTime ≥ gönderim − 1 dk.
        /// </summary>
        public static ScriptRowMatch SelectRow(IList<ScriptStatusRow> rows, string taskId, uint? op, DateTime start)
        {
            var res = new ScriptRowMatch();
            if (rows == null) return res;
            foreach (var row in rows)
            {
                if (row == null) continue;
                bool mine = false;
                if (!string.IsNullOrEmpty(taskId) && row.HasTaskId && !string.IsNullOrEmpty(row.TaskId)) mine = string.Equals(row.TaskId, taskId, StringComparison.OrdinalIgnoreCase);
                else if (row.HasOp && row.ClientOperationId != 0 && op.HasValue && op.Value != 0) mine = row.ClientOperationId == op.Value;
                else if (row.HasLut && row.LastUpdateTime.HasValue) mine = row.LastUpdateTime.Value >= start.AddMinutes(-1);
                if (!mine) continue;
                res.Seen = true;
                if (row.ExitCode.HasValue || !string.IsNullOrEmpty(row.Output)) { res.Status = row; return res; }
            }
            return res;
        }

        public void Dispose() { _stop = true; }
    }
}
