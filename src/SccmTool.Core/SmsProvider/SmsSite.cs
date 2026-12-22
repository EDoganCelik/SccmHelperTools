using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;

namespace SccmTool.Core
{
    /// <summary>Bağlı SMS Provider + site kodu (değişmez; işler bağlantıyı yakalar, yeniden bağlanma uçuştaki işi bozmaz).</summary>
    public sealed class SmsSite
    {
        public string Server { get; private set; }
        public string SiteCode { get; private set; }
        public string Namespace { get { return "root\\SMS\\site_" + SiteCode; } }

        public SmsSite(string server, string siteCode) { Server = server; SiteCode = siteCode; }

        public ManagementScope Scope() { return WmiConnector.Connect(Server, Namespace, WmiConnector.ProviderTimeout); }

        public List<ManagementObject> Query(string wql) { return WmiConnector.Query(Scope(), wql, WmiConnector.ProviderTimeout); }

        public List<ManagementObject> Query(ManagementScope scope, string wql) { return WmiConnector.Query(scope, wql, WmiConnector.ProviderTimeout); }

        public override string ToString() { return Server + " (" + SiteCode + ")"; }
    }

    /// <summary>Get-CmSiteCode: root\SMS SMS_ProviderLocation (ProviderForLocalSite öncelikli).</summary>
    public static class SiteLocator
    {
        public static string Locate(string server)
        {
            var locs = WmiConnector.Query(server, "root\\SMS", "SELECT * FROM SMS_ProviderLocation", WmiConnector.ProviderTimeout);
            var loc = locs.FirstOrDefault(l => WmiExt.ToBool(l.Prop("ProviderForLocalSite"))) ?? locs.FirstOrDefault();
            if (loc == null) throw new InvalidOperationException("SMS_ProviderLocation bulunamadi (SMS Provider adini kontrol edin).");
            return loc.Str("SiteCode");
        }
    }

    public sealed class SmsSystem
    {
        public uint ResourceId;
        public string Name = "";
        public int Client;
        public int Active;
        public int Obsolete;
    }

    public sealed class SccmDeviceInfo
    {
        public bool Ok;
        public string Error = "";
        public List<SmsSystem> Cands = new List<SmsSystem>();
        public SmsSystem Dev;
        public string BoundaryGroups = "";
        public string OsBuild = "";
        /// <summary>SCCM'in istemci bildirim kanalı durumu (konsoldaki "Client Activity / Online": CNIsOnline). null: okunamadı.</summary>
        public bool? AgentOnline;
        public DateTime? LastOnline;
        public SmsSystem Ref { get { return Dev ?? Cands.FirstOrDefault(); } }
    }

    /// <summary>Get-SccmDeviceMap: SMS_R_System 100'lük OR parçaları + SMS_CombinedDeviceResources (Boundary / OS Build).</summary>
    public static class DeviceRepository
    {
        public static Dictionary<string, SccmDeviceInfo> GetDeviceMap(SmsSite site, IEnumerable<string> names, int chunk = 100)
        {
            var map = NameMap.Create<SccmDeviceInfo>();
            var shorts = names.Select(HostName.Short).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (shorts.Count == 0) return map;
            ManagementScope scope = null;
            string scopeErr = "";
            try { scope = site.Scope(); } catch (Exception ex) { scopeErr = ex.Message; }
            // ilk hatada BoundaryGroups (ConfigMgr 2002 oncesi), sonra CNIsOnline / CNLastOnlineTime birakilir
            var cdrTries = new Queue<string>(new[]
            {
                "ResourceID, Name, BoundaryGroups, DeviceOSBuild, CNIsOnline, CNLastOnlineTime",
                "ResourceID, Name, DeviceOSBuild, CNIsOnline, CNLastOnlineTime",
                "ResourceID, Name, DeviceOSBuild"
            });
            string cdrCols = cdrTries.Dequeue();
            foreach (var part in Wql.Chunk(shorts, chunk))
            {
                string w = Wql.OrClause(part, "Name");
                var byName = NameMap.Create<List<SmsSystem>>();
                string err = scopeErr;
                if (err.Length == 0)
                {
                    try
                    {
                        foreach (var o in site.Query(scope, "SELECT ResourceId, Name, Client, Active, Obsolete FROM SMS_R_System WHERE " + w).Consume())
                        {
                            var s = new SmsSystem
                            {
                                ResourceId = WmiExt.ToUInt(o.Prop("ResourceId")),
                                Name = o.Str("Name"),
                                Client = WmiExt.ToInt(o.Prop("Client")),
                                Active = WmiExt.ToInt(o.Prop("Active")),
                                Obsolete = WmiExt.ToInt(o.Prop("Obsolete"))
                            };
                            List<SmsSystem> l;
                            if (!byName.TryGetValue(s.Name, out l)) { l = new List<SmsSystem>(); byName[s.Name] = l; }
                            l.Add(s);
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                }

                var cdr = new Dictionary<uint, string[]>();
                var online = new Dictionary<uint, Tuple<bool?, DateTime?>>();
                string cdrErr = "";
                if (err.Length == 0)
                {
                    while (true)
                    {
                        try
                        {
                            foreach (var o in site.Query(scope, "SELECT " + cdrCols + " FROM SMS_CombinedDeviceResources WHERE " + w).Consume())
                            {
                                string bg = o.HasProp("BoundaryGroups") ? o.Str("BoundaryGroups") : "(bu SCCM surumunde yok)";
                                uint rid = WmiExt.ToUInt(o.Prop("ResourceID"));
                                cdr[rid] = new[] { bg, o.Str("DeviceOSBuild") };
                                if (o.HasProp("CNIsOnline"))
                                    online[rid] = Tuple.Create(o.Prop("CNIsOnline") != null ? WmiExt.ToBool(o.Prop("CNIsOnline")) : (bool?)null, WmiDate.Parse(o.Prop("CNLastOnlineTime")));
                            }
                            break;
                        }
                        catch (Exception ex)
                        {
                            if (cdrTries.Count > 0) { cdrCols = cdrTries.Dequeue(); cdr.Clear(); online.Clear(); continue; }
                            cdrErr = ex.Message;
                            break;
                        }
                    }
                }

                foreach (var n in part)
                {
                    if (err.Length > 0) { map[n] = new SccmDeviceInfo { Ok = false, Error = err, BoundaryGroups = "(sorgulanamadi)", OsBuild = "(sorgulanamadi)" }; continue; }
                    List<SmsSystem> c;
                    if (!byName.TryGetValue(n, out c)) c = new List<SmsSystem>();
                    var info = new SccmDeviceInfo { Ok = true, Cands = c, Dev = c.FirstOrDefault(x => x.Client == 1 && x.Obsolete != 1) };
                    if (c.Count == 0) { info.BoundaryGroups = "(SCCM kaydi yok)"; info.OsBuild = "(SCCM kaydi yok)"; }
                    else if (cdrErr.Length > 0) { info.BoundaryGroups = "(sorgulanamadi)"; info.OsBuild = "(sorgulanamadi)"; }
                    else
                    {
                        string[] v;
                        if (cdr.TryGetValue(info.Ref.ResourceId, out v)) { info.BoundaryGroups = v[0]; info.OsBuild = v[1]; }
                        Tuple<bool?, DateTime?> on;
                        if (online.TryGetValue(info.Ref.ResourceId, out on)) { info.AgentOnline = on.Item1; info.LastOnline = on.Item2; }
                    }
                    map[n] = info;
                }
            }
            return map;
        }

        public static SccmDeviceInfo Find(Dictionary<string, SccmDeviceInfo> map, string host)
        {
            SccmDeviceInfo i;
            return map != null && map.TryGetValue(HostName.Short(host), out i) ? i : null;
        }

        /// <summary>Get-SccmRegistration (Parser / Script ekranı biçimi).</summary>
        public static string RegistrationText(SccmDeviceInfo q)
        {
            if (q == null) return "Sorgulanmadi (SCCM baglantisi yok)";
            if (!q.Ok) return "Sorgulanamadi: " + q.Error;
            if (q.Cands.Count == 0) return "SCCM de kayitli degil";
            if (q.Dev != null) return ClientText(q);
            return "Kayit var, client yok / obsolete";
        }

        /// <summary>Get-SccmKayitText (TS / Koleksiyon / Kontrol biçimi).</summary>
        public static string KayitText(SccmDeviceInfo info)
        {
            if (info == null || !info.Ok) return "Sorgulanamadi";
            if (info.Cands.Count == 0) return "SCCM kaydi yok";
            if (info.Dev != null) return ClientText(info);
            return "Kayit var, client yok";
        }

        public const string ActiveText = "Client yuklu (Active)";
        public const string AgentOfflineText = "Ajan cevrimdisi";

        /// <summary>
        /// "Active" yalnız SCCM'in istemciyi son günlerde aktif saydığını söyler; ajanın şu an bağlı olup olmadığını SÖYLEMEZ.
        /// Konsoldaki çevrimiçi durumu (CNIsOnline) da eklenir: "Client yuklu (Active) · Ajan cevrimdisi (son: ...)".
        /// </summary>
        private static string ClientText(SccmDeviceInfo i)
        {
            string s = i.Dev.Active == 1 ? ActiveText : "Client yuklu (Inactive)";
            if (!i.AgentOnline.HasValue) return s;
            if (i.AgentOnline.Value) return s + " · Ajan cevrimici";
            return s + " · " + AgentOfflineText + (i.LastOnline.HasValue ? " (son: " + i.LastOnline.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + ")" : "");
        }
    }
}
