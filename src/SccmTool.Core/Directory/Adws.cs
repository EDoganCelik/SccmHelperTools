using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Security;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace SccmTool.Core
{
    /// <summary>ADWS hatası (kullanıcıya gösterilecek Türkçe metin).</summary>
    public sealed class AdwsException : Exception
    {
        /// <summary>true: bağlantı / kimlik / zaman aşımı — başka bir DC denenebilir. false: sorgu hatası (ör. OU yok).</summary>
        public bool Retryable { get; private set; }
        public AdwsException(string message, Exception inner = null, bool retryable = false) : base(message, inner) { Retryable = retryable; }
    }

    /// <summary>ADWS'ten dönen tek nesne: öznitelik adı (büyük/küçük harf duyarsız) -> değerler.</summary>
    public sealed class AdwsObject
    {
        public string ObjectClass = "";
        public readonly Dictionary<string, List<string>> Attributes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public string First(string name)
        {
            List<string> l;
            return Attributes.TryGetValue(name, out l) && l.Count > 0 ? l[0] : "";
        }
    }

    /// <summary>
    /// Active Directory Web Services (ADWS) istemcisi — PowerShell ActiveDirectory modülünün kullandığı yol.
    /// TAŞIMA: net.tcp://&lt;DC&gt;:9389/ActiveDirectoryWebServices/Windows/Enumeration (WCF NetTcpBinding, .NET Framework ile gelir),
    /// Windows tümleşik kimlik doğrulama (Kerberos/Negotiate), şifreli + imzalı (EncryptAndSign). İstemciden LDAP (389/636/3268) bağlantısı AÇILMAZ.
    /// PROTOKOL: WS-Enumeration Enumerate + Pull [MS-WSDS], veri modeli [MS-ADDM].
    /// Not: ad:instance başlığındaki "ldap:389" bir BAĞLANTI değil, ADWS'in hangi dizin örneğine (AD DS) soracağını belirten sabit kimliktir [MS-ADDM 2.5.1].
    /// </summary>
    public static class AdwsClient
    {
        public const int Port = 9389;
        private const string EnumerationPath = "/ActiveDirectoryWebServices/Windows/Enumeration";
        private const string NsWsen = "http://schemas.xmlsoap.org/ws/2004/09/enumeration";
        private const string NsAd = "http://schemas.microsoft.com/2008/1/ActiveDirectory";
        private const string NsAdData = "http://schemas.microsoft.com/2008/1/ActiveDirectory/Data";
        private const string NsAdlq = "http://schemas.microsoft.com/2008/1/ActiveDirectory/Dialect/LdapQuery";
        private const string DialectLdapQuery = "http://schemas.microsoft.com/2008/1/ActiveDirectory/Dialect/LdapQuery";
        private const string DialectXPath = "http://schemas.microsoft.com/2008/1/ActiveDirectory/Dialect/XPath-Level-1";
        private const string ActEnumerate = "http://schemas.xmlsoap.org/ws/2004/09/enumeration/Enumerate";
        private const string ActPull = "http://schemas.xmlsoap.org/ws/2004/09/enumeration/Pull";
        private const string ActRelease = "http://schemas.xmlsoap.org/ws/2004/09/enumeration/Release";
        /// <summary>AD DS örneğinin ADWS kimliği (sunucu tarafında yerel dizin örneğini seçer).</summary>
        private const string InstanceAdDs = "ldap:389";

        /// <summary>Pull başına nesne (Get-ADComputer varsayılan ResultPageSize ile aynı).</summary>
        public static int PageSize = 256;
        /// <summary>Tek ADWS çağrısı (Enumerate / Pull) için üst süre.</summary>
        public static TimeSpan CallTimeout = TimeSpan.FromSeconds(120);
        /// <summary>DC'de 9389 açık mı ön kontrolü.</summary>
        public static int ProbeTimeoutMs = 2000;

        [ServiceContract]
        /// <summary>Tipsiz istek/yanıt sözleşmesi (mesajlar elle kurulur).</summary>
        public interface IAdwsChannel
        {
            [OperationContract(Action = "*", ReplyAction = "*")]
            Message Process(Message request);
        }

        private static NetTcpBinding CreateBinding()
        {
            var b = new NetTcpBinding(SecurityMode.Transport)
            {
                MaxReceivedMessageSize = 64L * 1024 * 1024,
                MaxBufferSize = 64 * 1024 * 1024,
                ReaderQuotas = XmlDictionaryReaderQuotas.Max,
                OpenTimeout = TimeSpan.FromSeconds(30),
                SendTimeout = CallTimeout,
                ReceiveTimeout = CallTimeout,
                CloseTimeout = TimeSpan.FromSeconds(10),
                TransferMode = TransferMode.Buffered
            };
            b.Security.Transport.ClientCredentialType = TcpClientCredentialType.Windows;
            b.Security.Transport.ProtectionLevel = ProtectionLevel.EncryptAndSign;
            return b;
        }

        /// <summary>
        /// LDAP filtresiyle (ADWS LdapQuery diyalekti) alt ağaç araması; seçili öznitelikleri döndürür.
        /// <paramref name="server"/> ADWS çalışan DC'nin (tercihen FQDN) adıdır.
        /// </summary>
        public static List<AdwsObject> Search(string server, string baseDn, string filter, IList<string> attributes, CancellationToken ct, Action<int> progress = null)
        {
            var uri = new Uri("net.tcp://" + server + ":" + Port + EnumerationPath);
            // Kerberos hedefi: host/<sunucu> (WCF net.tcp + Windows varsayılanı ile aynı; açıkça yazıldı)
            var address = new EndpointAddress(uri, EndpointIdentity.CreateSpnIdentity("host/" + server));
            var factory = new ChannelFactory<IAdwsChannel>(CreateBinding(), address);
            // ADWS, sorguyu DC'de çağıranın kimliğine bürünerek çalıştırır: en az Impersonation gerekir
            // (Identification ile sunucu "ImpersonationLevelNotSetToImpersonate" / 8233 döndürür).
            // Delegation VERİLMEZ: kimlik yalnız bu DC'de kullanılabilir, başka sunucuya aktarılamaz.
            factory.Credentials.Windows.AllowedImpersonationLevel = TokenImpersonationLevel.Impersonation;
            IAdwsChannel ch = null;
            string context = null;
            bool finished = false;
            var result = new List<AdwsObject>();
            try
            {
                ch = factory.CreateChannel();
                ((IClientChannel)ch).OperationTimeout = CallTimeout;
                ((IClientChannel)ch).Open();

                var enumReply = Call(ch, BuildEnumerate(baseDn, filter, attributes), ActEnumerate, "Enumerate");
                context = ReadContext(enumReply);
                if (string.IsNullOrEmpty(context)) throw new AdwsException("ADWS Enumerate yanıtında EnumerationContext yok.");

                while (!finished)
                {
                    ct.ThrowIfCancellationRequested();
                    var pull = Call(ch, BuildPull(context), ActPull, "Pull");
                    var next = ReadContext(pull);
                    if (!string.IsNullOrEmpty(next)) context = next;
                    var items = pull.Elements().FirstOrDefault(e => e.Name.LocalName == "Items");
                    if (items != null) foreach (var o in items.Elements()) result.Add(ParseObject(o));
                    finished = pull.Elements().Any(e => e.Name.LocalName == "EndOfSequence") || items == null || !items.HasElements;
                    if (progress != null) progress(result.Count);
                }
                ((IClientChannel)ch).Close();
                ch = null;
                factory.Close();
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (AdwsException) { throw; }
            catch (EndpointNotFoundException ex) { throw new AdwsException("ADWS'e bağlanılamadı (" + server + ":" + Port + "): " + ex.Message, ex, true); }
            catch (System.Security.Authentication.AuthenticationException ex) { throw new AdwsException("ADWS kimlik doğrulaması başarısız (" + server + "): " + ex.Message, ex, true); }
            catch (SecurityNegotiationException ex) { throw new AdwsException("ADWS kimlik doğrulaması başarısız (" + server + "; Kerberos hedefi host/" + server + "): " + ex.Message, ex, true); }
            catch (FaultException ex) { throw new AdwsException("ADWS hatası (" + server + "): " + ex.Message, ex); }
            catch (TimeoutException ex) { throw new AdwsException("ADWS zaman aşımı (" + server + ", " + (int)CallTimeout.TotalSeconds + " sn): " + ex.Message, ex, true); }
            catch (CommunicationException ex) { throw new AdwsException("ADWS iletişim hatası (" + server + "): " + ex.Message, ex, true); }
            finally
            {
                if (ch != null)
                {
                    // Yarıda kalan numaralandırma sunucuda bekletilmesin (en iyi çaba)
                    if (!finished && !string.IsNullOrEmpty(context))
                        try { Call(ch, BuildRelease(context), ActRelease, "Release"); } catch { }
                    try { ((IClientChannel)ch).Abort(); } catch { }
                }
                try { factory.Abort(); } catch { }
            }
        }

        private static XElement Call(IAdwsChannel ch, string bodyXml, string action, string stage)
        {
            Message req;
            using (var sr = new StringReader(bodyXml))
            {
                var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                req = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, action, xr);
                req.Headers.MessageId = new UniqueId();
                req.Headers.ReplyTo = new EndpointAddress("http://www.w3.org/2005/08/addressing/anonymous");
                // ad:instance TÜM isteklerde (Enumerate / Pull / Release) gönderilir; ADWS sunucusu Pull'da da bu başlığı okur
                // (PowerShell AD modülü ve diğer ADWS istemcileri de böyle yapar). Yoksa sunucu "internal error" döndürür.
                req.Headers.Add(MessageHeader.CreateHeader("instance", NsAd, InstanceAdDs));
                var reply = ch.Process(req);
                using (reply)
                {
                    if (reply.IsFault)
                    {
                        var buf = reply.CreateBufferedCopy(8 * 1024 * 1024);
                        string raw = "";
                        try { raw = buf.CreateMessage().ToString(); } catch { }
                        var f = MessageFault.CreateFault(buf.CreateMessage(), 256 * 1024);
                        string reason = "";
                        try { reason = f.Reason.GetMatchingTranslation(CultureInfo.CurrentCulture).Text; } catch { try { reason = f.Reason.ToString(); } catch { } }
                        // ADWS ayrıntısı (ad:FaultDetail / ad:DirectoryError): ErrorCode, ExtendedErrorMessage, ShortMessage ... alan=değer olarak
                        string detail = "";
                        if (f.HasDetail)
                            try
                            {
                                using (var dr = f.GetReaderAtDetailContents())
                                    detail = string.Join("; ", ReadElement(dr).DescendantsAndSelf()
                                        .Where(e => !e.HasElements && e.Value.Trim().Length > 0)
                                        .Select(e => e.Name.LocalName + "=" + e.Value.Trim()));
                            }
                            catch { }
                        string file = SaveDiagnostic(stage, bodyXml, raw);
                        throw new AdwsException("ADWS hatası (" + stage + "): " + reason + (detail.Length > 0 ? " [" + detail + "]" : "") +
                                                (file != null ? " — istek/yanıt: " + file : ""));
                    }
                    // Gövde okuyucusu zarfın İÇİNDEdir (sonrasında </s:Body></s:Envelope> var): XElement.Load dosya sonu bekler ve
                    // "XmlReader state should be EndOfFile" hatası verir. Yalnız gövdedeki ilk elemanı okuyan ReadElement kullanılır.
                    using (var br = reply.GetReaderAtBodyContents())
                        return ReadElement(br);
                }
            }
        }

        /// <summary>Okuyucunun bulunduğu yerdeki TEK elemanı (alt ağacıyla) okur; okuyucunun dosya sonunda olmasını beklemez.</summary>
        private static XElement ReadElement(XmlReader r)
        {
            r.MoveToContent();
            using (var sub = r.ReadSubtree())
            {
                sub.MoveToContent();
                return XElement.Load(sub);
            }
        }

        /// <summary>Hata anında istek gövdesi + ADWS hata yanıtı veri klasörüne yazılır (kimlik bilgisi içermez).</summary>
        private static string SaveDiagnostic(string stage, string request, string response)
        {
            try
            {
                Directory.CreateDirectory(DataDir.Path);
                var p = Path.Combine(DataDir.Path, "AdwsHata_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + ".xml");
                File.WriteAllText(p, "<!-- ADWS " + stage + " istegi (govde) -->\r\n" + request + "\r\n\r\n<!-- ADWS yaniti -->\r\n" + response + "\r\n", new System.Text.UTF8Encoding(true));
                return p;
            }
            catch { return null; }
        }

        private static string ReadContext(XElement body)
        {
            var c = body.Elements().FirstOrDefault(e => e.Name.LocalName == "EnumerationContext");
            return c != null ? c.Value.Trim() : null;
        }

        private static AdwsObject ParseObject(XElement o)
        {
            var r = new AdwsObject { ObjectClass = o.Name.LocalName };
            foreach (var a in o.Elements())
            {
                var vals = a.Elements().Where(v => v.Name.LocalName == "value").Select(v => v.Value).ToList();
                if (vals.Count == 0 && !a.HasElements) vals.Add(a.Value);
                List<string> l;
                if (!r.Attributes.TryGetValue(a.Name.LocalName, out l)) { l = new List<string>(); r.Attributes[a.Name.LocalName] = l; }
                l.AddRange(vals);
            }
            return r;
        }

        // ---------- mesaj gövdeleri (XmlWriter ile; kullanıcı girdisi her zaman kaçışlı yazılır) ----------

        private static string Write(Action<XmlWriter> body)
        {
            var sb = new System.Text.StringBuilder();
            using (var w = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true }))
                body(w);
            return sb.ToString();
        }

        public static string BuildEnumerate(string baseDn, string filter, IList<string> attributes)
        {
            return Write(w =>
            {
                w.WriteStartElement("wsen", "Enumerate", NsWsen);
                w.WriteAttributeString("xmlns", "adlq", null, NsAdlq);
                w.WriteAttributeString("xmlns", "ad", null, NsAd);
                w.WriteAttributeString("xmlns", "addata", null, NsAdData);
                w.WriteStartElement("wsen", "Filter", NsWsen);
                w.WriteAttributeString("Dialect", DialectLdapQuery);
                w.WriteStartElement("adlq", "LdapQuery", NsAdlq);
                w.WriteElementString("adlq", "Filter", NsAdlq, filter);
                w.WriteElementString("adlq", "BaseObject", NsAdlq, baseDn);
                w.WriteElementString("adlq", "Scope", NsAdlq, "Subtree");
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteStartElement("ad", "Selection", NsAd);
                w.WriteAttributeString("xmlns", "addata", null, NsAdData);   // SelectionProperty içindeki "addata:" öneki bu kapsamda çözülür
                w.WriteAttributeString("Dialect", DialectXPath);
                foreach (var a in attributes) w.WriteElementString("ad", "SelectionProperty", NsAd, "addata:" + a);
                w.WriteEndElement();
                w.WriteEndElement();
            });
        }

        public static string BuildPull(string context)
        {
            return Write(w =>
            {
                w.WriteStartElement("wsen", "Pull", NsWsen);
                w.WriteElementString("wsen", "EnumerationContext", NsWsen, context);
                w.WriteElementString("wsen", "MaxElements", NsWsen, PageSize.ToString(CultureInfo.InvariantCulture));
                w.WriteEndElement();
            });
        }

        private static string BuildRelease(string context)
        {
            return Write(w =>
            {
                w.WriteStartElement("wsen", "Release", NsWsen);
                w.WriteElementString("wsen", "EnumerationContext", NsWsen, context);
                w.WriteEndElement();
            });
        }

        /// <summary>"OU=x,DC=a,DC=b" yoksa domain adından "DC=a,DC=b".</summary>
        public static string DomainDn(string domain)
        {
            return string.Join(",", (domain ?? "").Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries).Select(p => "DC=" + p));
        }
    }

    /// <summary>
    /// ADWS sunucusu (DC) bulma — YALNIZ DNS: _kerberos._tcp.dc._msdcs.&lt;domain&gt; SRV kayıtları (dnsapi.dll DnsQuery).
    /// DC bulucu (DsGetDcName) kullanılmaz; o, CLDAP (UDP 389) "ping" yapar.
    /// </summary>
    public static class AdwsLocator
    {
        private const ushort DnsTypeSrv = 0x0021;

        [StructLayout(LayoutKind.Sequential)]
        private struct DnsRecordSrv
        {
            public IntPtr pNext;
            public IntPtr pName;
            public ushort wType;
            public ushort wDataLength;
            public uint flags;
            public uint dwTtl;
            public uint dwReserved;
            public IntPtr pNameTarget;
            public ushort wPriority;
            public ushort wWeight;
            public ushort wPort;
            public ushort Pad;
        }

        [DllImport("dnsapi.dll", EntryPoint = "DnsQuery_W", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr results, IntPtr reserved);

        [DllImport("dnsapi.dll", ExactSpelling = true)]
        private static extern void DnsRecordListFree(IntPtr list, int freeType);

        /// <summary>Domain'in DC'leri (öncelik, sonra ağırlık sırasıyla). Bulunamazsa boş liste.</summary>
        public static List<string> FindDomainControllers(string domain, out string error)
        {
            error = "";
            var list = new List<Tuple<string, int, int>>();
            IntPtr res = IntPtr.Zero;
            string name = "_kerberos._tcp.dc._msdcs." + domain.Trim().TrimEnd('.');
            try
            {
                int rc = DnsQuery(name, DnsTypeSrv, 0, IntPtr.Zero, out res, IntPtr.Zero);
                if (rc != 0) { error = "DNS SRV sorgusu başarısız (" + name + "): " + new Win32Exception(rc).Message; return new List<string>(); }
                for (IntPtr p = res; p != IntPtr.Zero; )
                {
                    var r = (DnsRecordSrv)Marshal.PtrToStructure(p, typeof(DnsRecordSrv));
                    if (r.wType == DnsTypeSrv && r.pNameTarget != IntPtr.Zero)
                    {
                        var target = Marshal.PtrToStringUni(r.pNameTarget);
                        if (!string.IsNullOrEmpty(target)) list.Add(Tuple.Create(target.TrimEnd('.'), (int)r.wPriority, (int)r.wWeight));
                    }
                    p = r.pNext;
                }
            }
            catch (Exception ex) { error = "DNS SRV sorgusu yapılamadı (" + name + "): " + ex.Message; }
            finally { if (res != IntPtr.Zero) DnsRecordListFree(res, 1); }
            return list.OrderBy(t => t.Item2).ThenByDescending(t => t.Item3)
                .Select(t => t.Item1).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Aday ADWS sunucuları: açıkça girilen sunucu varsa yalnız o; yoksa DNS SRV'deki DC'ler (TCP 9389 açık olanlar önce).
        /// </summary>
        public static List<string> Candidates(string domain, string server, out string note)
        {
            note = "";
            if (!string.IsNullOrWhiteSpace(server)) return new List<string> { server.Trim() };
            string err;
            var dcs = FindDomainControllers(domain, out err);
            if (dcs.Count == 0)
            {
                note = err.Length > 0 ? err : "DNS'te DC kaydı yok";
                return new List<string>();
            }
            return dcs;
        }
    }
}
