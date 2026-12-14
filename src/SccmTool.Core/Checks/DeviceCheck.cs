using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SccmTool.Core
{
    /// <summary>Kontrol profili: Hızlı (AD yapısı) / Standart (+ servisler) / Tam (+ OS Build anlık, TS durumu).</summary>
    public enum CheckProfile { Quick, Standard, Full }

    public sealed class CheckContext
    {
        public HostReachService Reach;
        public IList<string> Services = new List<string>();
        public CheckProfile Profile = CheckProfile.Standard;
        public string TsPackageId = "";
        public string TsDeploymentId = "";
        public SmsSite Site;
        /// <summary>Son açılış / son kapanma okunsun mu (Standart ve Tam profil, kimliği doğrulanmış cihaz).</summary>
        public bool ReadPower = true;
        /// <summary>Oturum açan kullanıcı + mavi ekran (Standart ve Tam profil, kimliği doğrulanmış cihaz).</summary>
        public bool ReadHostInfo = true;
        /// <summary>Dosya kontrolü (boşsa yapılmaz): yerel yol, ör. C:\Windows\System32\x.dll.</summary>
        public string FilePath = "";
        /// <summary>Registry kontrolü (yol boşsa yapılmaz): HKLM\... / HKU\... ve değer adı.</summary>
        public string RegPath = "";
        public string RegValue = "";
    }

    public sealed class DeviceCheckResult
    {
        public string Host = "";
        public ReachResult Reach;
        public ServiceCheck Services;
        public OsBuildInfo OsLive;
        public PowerInfo Power;
        public BsodInfo Bsod;
        public string LoggedOnUser;
        /// <summary>Dosya / registry kontrolü (istenmediyse ya da cihaz doğrulanmadıysa null).</summary>
        public ProbeResult File;
        public ProbeResult Registry;
        public TsClientState Ts;
        public string ErrorMessage = "";
        public OpState State = OpState.Fail;
        public DateTime At = DateTime.Now;
    }

    /// <summary>
    /// TEK kontrol servisi (Get-RemoteStatus, Get-AdStructureStatus, Get-ParserHostCheck, Get-TsHostCheck yerine).
    /// Reach iş başına BİR KEZ hesaplanır ve sonraki adımlara verilir. AD bilgisi sonuç uygulanırken bellekten okunur.
    /// </summary>
    public static class DeviceCheckService
    {
        public static DeviceCheckResult Run(string host, CheckContext ctx, CancellationToken ct)
        {
            var r = new DeviceCheckResult { Host = host };
            var reach = ctx.Reach.Check(host);
            r.Reach = reach;
            var notes = new List<string>();
            if (reach.Note.Length > 0) notes.Add(reach.Note);
            ct.ThrowIfCancellationRequested();

            if (ctx.Profile == CheckProfile.Quick)
            {
                r.State = !reach.Online ? OpState.Fail : (reach.Identity != IdentityState.Verified && reach.Identity != IdentityState.Exempt ? OpState.Warn : OpState.Ok);
                r.ErrorMessage = string.Join(" | ", notes);
                return r;
            }

            if (!reach.DnsOk) r.Services = ServiceCheck.NotChecked("Kontrol edilemedi (DNS)");
            else if (!reach.Online) r.Services = ServiceCheck.NotChecked("Kontrol edilemedi (cevrimdisi)");
            else
            {
                r.Services = ServiceStatusReader.Check(host, ctx.Services, reach.Identity == IdentityState.Exempt);
                if (r.Services.Note.Length > 0) notes.Add(r.Services.Note);
                ct.ThrowIfCancellationRequested();
                if (ctx.Profile == CheckProfile.Full && reach.Identity == IdentityState.Verified) r.OsLive = OsBuildReader.Read(host);
                ct.ThrowIfCancellationRequested();
                if (ctx.ReadPower && reach.Identity == IdentityState.Verified) r.Power = PowerStateReader.Read(host);
                if (ctx.ReadHostInfo && reach.Identity == IdentityState.Verified)
                {
                    ct.ThrowIfCancellationRequested();
                    r.LoggedOnUser = LoggedOnUserReader.Read(host);
                    ct.ThrowIfCancellationRequested();
                    r.Bsod = BsodReader.Read(host);
                }
                if (reach.Identity == IdentityState.Verified && !string.IsNullOrWhiteSpace(ctx.FilePath))
                {
                    ct.ThrowIfCancellationRequested();
                    r.File = RemoteFileReader.Read(host, ctx.FilePath);
                }
                if (reach.Identity == IdentityState.Verified && !string.IsNullOrWhiteSpace(ctx.RegPath))
                {
                    ct.ThrowIfCancellationRequested();
                    r.Registry = RemoteRegistryReader.Read(host, ctx.RegPath, ctx.RegValue);
                }
            }

            if (ctx.Profile == CheckProfile.Full && !string.IsNullOrEmpty(ctx.TsPackageId))
            {
                ct.ThrowIfCancellationRequested();
                if (reach.Online && reach.Identity == IdentityState.Verified)
                {
                    r.Ts = TsClientReader.GetState(host, ctx.TsPackageId);
                    bool failed = TsStateMapper.IsFailedHistory(r.Ts.Hist);
                    // Adim adi: sadece calisiyorsa ya da son calisma hatali ise SMS Provider'dan (SCCM'e bagliysa)
                    if (ctx.Site != null && r.Ts.Ok && (r.Ts.RunningThis || failed))
                    {
                        var adv = r.Ts.AdvIds.Concat(new[] { ctx.TsDeploymentId }).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        r.Ts.Step = TsStepReader.GetStepInfo(ctx.Site, host, ctx.TsPackageId, adv, r.Ts.RunningThis ? r.Ts.RunStart : null);
                    }
                }
                else
                {
                    string why = !reach.Online ? (reach.Note.Length > 0 ? reach.Note : "Cevrimdisi") : "Kimlik dogrulanamadi (sadece ping listesi)";
                    r.Ts = TsClientState.NotRead(why);
                }
            }

            if (!reach.Online) r.State = OpState.Fail;
            else if (reach.Identity == IdentityState.Exempt) r.State = OpState.Ok;
            else if (r.Services.NotRunning.Length > 0 || r.Services.CcmExec == "Yok" || reach.Identity != IdentityState.Verified) r.State = OpState.Warn;
            else r.State = OpState.Ok;
            r.ErrorMessage = string.Join(" | ", notes);
            return r;
        }
    }
}
