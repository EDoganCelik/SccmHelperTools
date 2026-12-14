using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace SccmTool.Core
{
    public sealed class DnsResult
    {
        public bool Ok;
        public string Text = "";
        public List<string> Ips = new List<string>();
    }

    /// <summary>
    /// DNS "joker" cevap tespiti: var olmayan RASTGELE bir ad çözülebiliyorsa dönen IP'ler gerçek kayıt sayılmaz.
    /// Uygulama genelinde tek önbellek (10 dk), iş parçacığı güvenli.
    /// </summary>
    public static class DnsWildcardCache
    {
        private static readonly object Gate = new object();
        private static DateTime _time = DateTime.MinValue;
        private static List<string> _ips = new List<string>();

        public static List<string> GetIps()
        {
            lock (Gate)
            {
                if ((DateTime.UtcNow - _time).TotalMinutes < 10) return new List<string>(_ips);
            }
            var ips = new List<string>();
            try
            {
                foreach (var a in Dns.GetHostAddresses("ct-yok-" + Guid.NewGuid().ToString("N").Substring(0, 12)))
                    ips.Add(a.ToString());
            }
            catch { }
            lock (Gate) { _ips = ips; _time = DateTime.UtcNow; }
            return new List<string>(ips);
        }
    }

    public static class DnsResolver
    {
        /// <summary>Resolve-HostDns: çözülemezse "No such host is known" (OS dilinden bağımsız). IPv4 önce.</summary>
        public static DnsResult Resolve(string name)
        {
            try
            {
                var addrs = Dns.GetHostAddresses(name);
                if (addrs.Length == 0) return new DnsResult { Ok = false, Text = "No such host is known" };
                var v4 = addrs.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList();
                var use = (v4.Count > 0 ? v4 : addrs.ToList()).Select(a => a.ToString()).ToList();
                var wc = DnsWildcardCache.GetIps();
                if (wc.Count > 0 && use.All(ip => wc.Contains(ip)))
                    return new DnsResult { Ok = false, Text = "No such host is known (DNS joker cevap: " + string.Join(", ", use) + ")" };
                return new DnsResult { Ok = true, Text = string.Join(", ", use), Ips = use };
            }
            catch (Exception ex)
            {
                Exception e = ex;
                while (e.InnerException != null) e = e.InnerException;
                var se = e as SocketException;
                if (se != null && se.SocketErrorCode == SocketError.HostNotFound)
                    return new DnsResult { Ok = false, Text = "No such host is known" };
                return new DnsResult { Ok = false, Text = "DNS hatasi: " + e.Message };
            }
        }
    }

    public static class PingProbe
    {
        /// <summary>ICMP (.NET Ping). WMI Win32_PingStatus kullanılmaz.</summary>
        public static bool Test(string address, int count = 2, int timeoutMs = 1000)
        {
            using (var p = new Ping())
            {
                for (int i = 0; i < count; i++)
                {
                    try { if (p.Send(address, timeoutMs).Status == IPStatus.Success) return true; }
                    catch { }
                }
            }
            return false;
        }
    }

    public static class TcpProbe
    {
        public static bool Test(string address, int port, int timeoutMs = 1500)
        {
            var c = new TcpClient();
            try
            {
                var ar = c.BeginConnect(address, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                c.EndConnect(ar);
                return true;
            }
            catch { return false; }
            finally { try { c.Close(); } catch { } }
        }
    }

    /// <summary>NetBIOS node status sorgusu (nbtstat -A, UDP 137). Kimlik doğrulama gerektirmez.</summary>
    public static class NetBiosClient
    {
        public static byte[] BuildQuery() { return BuildQuery(0x4E, 0x42); }

        /// <summary>Başlık (TxID, flags=0, QD=1) + '*' adının kodlanmış hâli (CKAAAA...) + NBSTAT(0x21) / IN(1).</summary>
        public static byte[] BuildQuery(byte id0, byte id1)
        {
            var q = new List<byte> { id0, id1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20, 0x43, 0x4B };
            for (int i = 0; i < 30; i++) q.Add(0x41);
            q.AddRange(new byte[] { 0, 0, 0x21, 0, 1 });
            return q.ToArray();
        }

        /// <summary>Yanıttan makine adı: sonek 0x00 (workstation) ve grup olmayan ilk ad. Yoksa null.</summary>
        public static string Parse(byte[] b)
        {
            if (b == null || b.Length < 57) return null;
            int n = b[56];
            for (int i = 0; i < n; i++)
            {
                int o = 57 + i * 18;
                if (o + 18 > b.Length) break;
                if (b[o + 15] == 0 && (b[o + 16] & 0x80) == 0)
                    return Encoding.ASCII.GetString(b, o, 15).Trim();
            }
            return null;
        }

        public static string QueryName(string ip, int timeoutMs = 1000)
        {
            var u = new UdpClient();
            try
            {
                u.Client.ReceiveTimeout = timeoutMs;
                // Her sorguda tahmin edilemeyen işlem kimliği: yanıt yalnız bu kimlikle ve sorgulanan IP'den kabul edilir
                var rnd = Guid.NewGuid().ToByteArray();
                byte id0 = rnd[0], id1 = rnd[1];
                var q = BuildQuery(id0, id1);
                u.Send(q, q.Length, ip, 137);
                var ep = new IPEndPoint(IPAddress.Any, 0);
                var b = u.Receive(ref ep);
                // Yalnız sorgulanan IP'den, aynı işlem kimliğiyle gelen yanıt kabul edilir (sahte yanıtla kimlik doğrulama atlatılamasın)
                IPAddress target;
                if (!IPAddress.TryParse(ip, out target) || !ep.Address.Equals(target) || b == null || b.Length < 2 || b[0] != id0 || b[1] != id1) return null;
                return Parse(b);
            }
            catch { return null; }
            finally { try { u.Close(); } catch { } }
        }
    }
}
