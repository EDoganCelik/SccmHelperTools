using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace SccmTool.Core
{
    /// <summary>
    /// %USERPROFILE%\Desktop\ServiceStatus — bilerek Environment.GetFolderPath(Desktop) KULLANILMAZ
    /// (OneDrive klasör yönlendirmesinden etkilenmesin).
    /// </summary>
    public static class DataDir
    {
        public static string Path
        {
            get
            {
                string profile = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
                string dir = System.IO.Path.Combine(profile, "Desktop", "ServiceStatus");
                try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
                return dir;
            }
        }

        public static string UserDesktopSub(string name)
        {
            string profile = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
            return System.IO.Path.Combine(profile, "Desktop", name);
        }

        public static string ExpandVars(string path)
        {
            return string.IsNullOrEmpty(path) ? path : Environment.ExpandEnvironmentVariables(path);
        }
    }

    /// <summary>
    /// Tanılama günlüğü: beklenmeyen hatalar (arka plan işleri, arayüz geri çağrıları, yakalanmamış istisnalar)
    /// %USERPROFILE%\Desktop\ServiceStatus\SccmTool_Hata_yyyyMM.log dosyasına yazılır. Yalnız yerel dosya; hiçbir yere gönderilmez.
    /// Yazma hatası uygulamayı durdurmaz.
    /// </summary>
    public static class DiagLog
    {
        private static readonly object Gate = new object();

        public static string FileFor(DateTime t) { return System.IO.Path.Combine(DataDir.Path, "SccmTool_Hata_" + t.ToString("yyyyMM", CultureInfo.InvariantCulture) + ".log"); }

        public static void Write(string context, Exception ex)
        {
            Write(context, ex == null ? "(istisna yok)" : ex.ToString());
        }

        public static void Write(string context, string text)
        {
            try
            {
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] [" + Environment.UserName + "] " +
                              (context ?? "") + "\r\n" + (text ?? "") + "\r\n\r\n";
                lock (Gate) File.AppendAllText(FileFor(DateTime.Now), line, new UTF8Encoding(true));
            }
            catch { }
        }
    }

    /// <summary>Protect-CellText: formül enjeksiyonu önlemi ('=', '+', '@', TAB, CR, sayı olmayan '-').</summary>
    public static class CellSanitizer
    {
        private static readonly Regex Danger = new Regex(@"^[=+@\t\r]");
        private static readonly Regex Minus = new Regex(@"^-");
        private static readonly Regex NegNumber = new Regex(@"^-\d+([.,]\d+)?$");

        public static string Protect(string text)
        {
            text = text ?? "";
            if (Danger.IsMatch(text) || (Minus.IsMatch(text) && !NegNumber.IsMatch(text))) return "'" + text;
            return text;
        }
    }

    /// <summary>Write-FastCsv: UTF-8 BOM, ';' ayraç, tüm alanlar tırnaklı (Türkçe Excel'de doğrudan kolonlara ayrılır).</summary>
    public static class CsvWriter
    {
        public static void Write(string path, IList<string> header, IEnumerable<string[]> rows)
        {
            using (var w = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                w.WriteLine(Line(header));
                foreach (var r in rows) w.WriteLine(Line(r));
            }
        }

        public static string Line(IList<string> vals)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < vals.Count; i++)
            {
                if (i > 0) sb.Append(';');
                sb.Append('"').Append((vals[i] ?? "").Replace("\"", "\"\"")).Append('"');
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Kendi .xlsx yazıcımız: System.IO.Packaging (WindowsBase) + SpreadsheetML. Excel kurulu olması gerekmez.
    /// Başlık kalın, AutoFilter, kolon genişliği ≤ 60, tüm hücreler metin (inline string).
    /// </summary>
    public static class XlsxWriter
    {
        private const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string RelOfficeDoc = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
        private const string RelSheet = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
        private const string RelStyles = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";

        public static void Write(string path, IList<string> header, IList<string[]> rows, string sheetName = "Sayfa1")
        {
            if (File.Exists(path)) File.Delete(path);
            using (var pkg = Package.Open(path, FileMode.Create, FileAccess.ReadWrite))
            {
                var wbUri = new Uri("/xl/workbook.xml", UriKind.Relative);
                var shUri = new Uri("/xl/worksheets/sheet1.xml", UriKind.Relative);
                var stUri = new Uri("/xl/styles.xml", UriKind.Relative);

                var wb = pkg.CreatePart(wbUri, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", CompressionOption.Normal);
                pkg.CreateRelationship(wbUri, TargetMode.Internal, RelOfficeDoc, "rId1");
                var sh = pkg.CreatePart(shUri, "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml", CompressionOption.Normal);
                var st = pkg.CreatePart(stUri, "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml", CompressionOption.Normal);
                wb.CreateRelationship(new Uri("worksheets/sheet1.xml", UriKind.Relative), TargetMode.Internal, RelSheet, "rId1");
                wb.CreateRelationship(new Uri("styles.xml", UriKind.Relative), TargetMode.Internal, RelStyles, "rId2");

                var xs = new XmlWriterSettings { Encoding = new UTF8Encoding(false) };

                using (var s = wb.GetStream(FileMode.Create, FileAccess.Write))
                using (var w = XmlWriter.Create(s, xs))
                {
                    w.WriteStartDocument(true);
                    w.WriteStartElement("workbook", NsMain);
                    w.WriteAttributeString("xmlns", "r", null, NsRel);
                    w.WriteStartElement("sheets", NsMain);
                    w.WriteStartElement("sheet", NsMain);
                    w.WriteAttributeString("name", SafeSheetName(sheetName));
                    w.WriteAttributeString("sheetId", "1");
                    w.WriteAttributeString("id", NsRel, "rId1");
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteStartElement("definedNames", NsMain);
                    w.WriteStartElement("definedName", NsMain);
                    w.WriteAttributeString("name", "_xlnm._FilterDatabase");
                    w.WriteAttributeString("localSheetId", "0");
                    w.WriteAttributeString("hidden", "1");
                    w.WriteString("'" + SafeSheetName(sheetName).Replace("'", "''") + "'!$A$1:$" + ColName(Math.Max(1, header.Count)) + "$" + (rows.Count + 1));
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndDocument();
                }

                using (var s = st.GetStream(FileMode.Create, FileAccess.Write))
                using (var w = XmlWriter.Create(s, xs))
                {
                    w.WriteStartDocument(true);
                    w.WriteStartElement("styleSheet", NsMain);
                    w.WriteStartElement("fonts", NsMain); w.WriteAttributeString("count", "2");
                    WriteFont(w, false); WriteFont(w, true);
                    w.WriteEndElement();
                    w.WriteStartElement("fills", NsMain); w.WriteAttributeString("count", "2");
                    w.WriteStartElement("fill", NsMain); w.WriteStartElement("patternFill", NsMain); w.WriteAttributeString("patternType", "none"); w.WriteEndElement(); w.WriteEndElement();
                    w.WriteStartElement("fill", NsMain); w.WriteStartElement("patternFill", NsMain); w.WriteAttributeString("patternType", "gray125"); w.WriteEndElement(); w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteStartElement("borders", NsMain); w.WriteAttributeString("count", "1");
                    w.WriteStartElement("border", NsMain);
                    foreach (var b in new[] { "left", "right", "top", "bottom", "diagonal" }) { w.WriteStartElement(b, NsMain); w.WriteEndElement(); }
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteStartElement("cellStyleXfs", NsMain); w.WriteAttributeString("count", "1");
                    w.WriteStartElement("xf", NsMain); w.WriteAttributeString("numFmtId", "0"); w.WriteAttributeString("fontId", "0"); w.WriteAttributeString("fillId", "0"); w.WriteAttributeString("borderId", "0"); w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteStartElement("cellXfs", NsMain); w.WriteAttributeString("count", "2");
                    w.WriteStartElement("xf", NsMain); w.WriteAttributeString("numFmtId", "49"); w.WriteAttributeString("fontId", "0"); w.WriteAttributeString("fillId", "0"); w.WriteAttributeString("borderId", "0"); w.WriteAttributeString("xfId", "0"); w.WriteAttributeString("applyNumberFormat", "1"); w.WriteEndElement();
                    w.WriteStartElement("xf", NsMain); w.WriteAttributeString("numFmtId", "49"); w.WriteAttributeString("fontId", "1"); w.WriteAttributeString("fillId", "0"); w.WriteAttributeString("borderId", "0"); w.WriteAttributeString("xfId", "0"); w.WriteAttributeString("applyFont", "1"); w.WriteAttributeString("applyNumberFormat", "1"); w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteStartElement("cellStyles", NsMain); w.WriteAttributeString("count", "1");
                    w.WriteStartElement("cellStyle", NsMain); w.WriteAttributeString("name", "Normal"); w.WriteAttributeString("xfId", "0"); w.WriteAttributeString("builtinId", "0"); w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndDocument();
                }

                using (var s = sh.GetStream(FileMode.Create, FileAccess.Write))
                using (var w = XmlWriter.Create(s, xs))
                {
                    int cols = Math.Max(1, header.Count);
                    var widths = new double[cols];
                    for (int c = 0; c < header.Count; c++) widths[c] = Math.Max(widths[c], (header[c] ?? "").Length + 2);
                    foreach (var r in rows)
                        for (int c = 0; c < cols && c < r.Length; c++)
                            widths[c] = Math.Max(widths[c], Math.Min(60, (r[c] ?? "").Length + 1));

                    w.WriteStartDocument(true);
                    w.WriteStartElement("worksheet", NsMain);
                    w.WriteStartElement("sheetViews", NsMain);
                    w.WriteStartElement("sheetView", NsMain); w.WriteAttributeString("workbookViewId", "0");
                    w.WriteStartElement("pane", NsMain);
                    w.WriteAttributeString("ySplit", "1"); w.WriteAttributeString("topLeftCell", "A2"); w.WriteAttributeString("activePane", "bottomLeft"); w.WriteAttributeString("state", "frozen");
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteStartElement("cols", NsMain);
                    for (int c = 0; c < cols; c++)
                    {
                        w.WriteStartElement("col", NsMain);
                        w.WriteAttributeString("min", (c + 1).ToString(CultureInfo.InvariantCulture));
                        w.WriteAttributeString("max", (c + 1).ToString(CultureInfo.InvariantCulture));
                        w.WriteAttributeString("width", Math.Min(60, Math.Max(8, widths[c])).ToString("0.##", CultureInfo.InvariantCulture));
                        w.WriteAttributeString("customWidth", "1");
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                    w.WriteStartElement("sheetData", NsMain);
                    WriteRow(w, 1, header.ToArray(), 1);
                    int rn = 2;
                    foreach (var r in rows) WriteRow(w, rn++, r, 0);
                    w.WriteEndElement();
                    w.WriteStartElement("autoFilter", NsMain);
                    w.WriteAttributeString("ref", "A1:" + ColName(cols) + (rows.Count + 1).ToString(CultureInfo.InvariantCulture));
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndDocument();
                }
            }
        }

        private static void WriteFont(XmlWriter w, bool bold)
        {
            w.WriteStartElement("font", NsMain);
            if (bold) { w.WriteStartElement("b", NsMain); w.WriteEndElement(); }
            w.WriteStartElement("sz", NsMain); w.WriteAttributeString("val", "11"); w.WriteEndElement();
            w.WriteStartElement("name", NsMain); w.WriteAttributeString("val", "Calibri"); w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteRow(XmlWriter w, int rowNum, string[] vals, int style)
        {
            w.WriteStartElement("row", NsMain);
            w.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
            for (int c = 0; c < vals.Length; c++)
            {
                string v = vals[c] ?? "";
                w.WriteStartElement("c", NsMain);
                w.WriteAttributeString("r", ColName(c + 1) + rowNum.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("t", "inlineStr");
                w.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
                w.WriteStartElement("is", NsMain);
                w.WriteStartElement("t", NsMain);
                if (v.Length > 0 && (char.IsWhiteSpace(v[0]) || char.IsWhiteSpace(v[v.Length - 1])))
                    w.WriteAttributeString("xml", "space", null, "preserve");
                w.WriteString(XmlSafe(v.Length > 32000 ? v.Substring(0, 32000) : v));
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        public static string ColName(int n)
        {
            var sb = new StringBuilder();
            while (n > 0) { int m = (n - 1) % 26; sb.Insert(0, (char)('A' + m)); n = (n - 1) / 26; }
            return sb.ToString();
        }

        private static string XmlSafe(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
                if (ch == 0x9 || ch == 0xA || ch == 0xD || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD) || char.IsSurrogate(ch)) sb.Append(ch);
            return sb.ToString();
        }

        private static string SafeSheetName(string n)
        {
            n = Regex.Replace(n ?? "Sayfa1", @"[\[\]\*\?/\\:]", "_");
            if (n.Length == 0) n = "Sayfa1";
            return n.Length > 31 ? n.Substring(0, 31) : n;
        }
    }

    /// <summary>DataContractJsonSerializer ile okuma/yazma; atomik kaydetme (geçici dosya + File.Replace).</summary>
    public static class JsonStore
    {
        private static DataContractJsonSerializer Ser<T>()
        {
            return new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        }

        public static T Read<T>(string path) where T : class
        {
            string text = File.ReadAllText(path, Encoding.UTF8).TrimStart('﻿');
            using (var ms = new MemoryStream(new UTF8Encoding(false).GetBytes(text)))
                return Ser<T>().ReadObject(ms) as T;
        }

        public static void Write<T>(string path, T obj)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var jw = JsonReaderWriterFactory.CreateJsonWriter(fs, new UTF8Encoding(false), false, true, "  "))
            {
                Ser<T>().WriteObject(jw, obj);
                jw.Flush();
            }
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); }
                catch { File.Copy(tmp, path, true); File.Delete(tmp); }
            }
            else File.Move(tmp, path);
        }
    }

    public sealed class AuditEntry
    {
        public string Time = "";
        public string User = "";
        public string Module = "";
        public string Host = "";
        public string Action = "";
        public string State = "";
        public string Text = "";

        /// <summary>Yeni biçim 7 kolon; eski (ClientTool/TsTool) 6 kolon.</summary>
        public static AuditEntry Parse(string line, string legacyModule)
        {
            var p = line.Split('\t');
            var e = new AuditEntry();
            if (p.Length >= 7)
            {
                e.Time = p[0]; e.User = p[1]; e.Module = p[2]; e.Host = p[3]; e.Action = p[4]; e.State = p[5];
                e.Text = string.Join("\t", p.Skip(6));
            }
            else
            {
                if (p.Length > 0) e.Time = p[0];
                if (p.Length > 1) e.User = p[1];
                if (p.Length > 2) e.Host = p[2];
                if (p.Length > 3) e.Action = p[3];
                if (p.Length > 4) e.State = p[4];
                if (p.Length > 5) e.Text = p[5];
                e.Module = legacyModule ?? "";
            }
            return e;
        }
    }

    /// <summary>
    /// Aylık denetim kaydı (SccmTool_yyyyMM.log, UTF-8, sekmeyle ayrılmış):
    /// Zaman · Kullanıcı · Modül · Hostname · İşlem · Durum · Açıklama. Tek yazıcı kuyruğu (iş parçacığı güvenli).
    /// </summary>
    public sealed class AuditLog : IDisposable
    {
        private readonly BlockingCollection<string> _queue = new BlockingCollection<string>();
        private readonly Thread _writer;

        public event EventHandler<AuditEntry> Written;

        public AuditLog()
        {
            _writer = new Thread(WriterLoop) { IsBackground = true, Name = "AuditLog" };
            _writer.Start();
        }

        public static string FileFor(DateTime t) { return Path.Combine(DataDir.Path, "SccmTool_" + t.ToString("yyyyMM", CultureInfo.InvariantCulture) + ".log"); }

        public void Write(string module, string host, string action, string state, string text)
        {
            var e = new AuditEntry
            {
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                User = Environment.UserName,
                Module = Clean(module),
                Host = Clean(string.IsNullOrEmpty(host) ? "-" : host),
                Action = Clean(action),
                State = Clean(state),
                Text = ErrorText.Clean(text)
            };
            string line = string.Join("\t", e.Time, e.User, e.Module, e.Host, e.Action, e.State, e.Text);
            try { _queue.Add(line); } catch { }
            var h = Written;
            if (h != null) { try { h(this, e); } catch { } }
        }

        public void Write(string module, string host, string action, OpState state, string text)
        {
            Write(module, host, action, OpStateText.ToLegacy(state), text);
        }

        private static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        private void WriterLoop()
        {
            foreach (var line in _queue.GetConsumingEnumerable())
            {
                for (int i = 0; i < 5; i++)
                {
                    try
                    {
                        File.AppendAllText(FileFor(DateTime.Now), line + "\r\n", new UTF8Encoding(true));
                        break;
                    }
                    catch { Thread.Sleep(200); }
                }
            }
        }

        public void Flush(int timeoutMs = 3000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (_queue.Count > 0 && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(50);
        }

        public void Dispose()
        {
            try { _queue.CompleteAdding(); _writer.Join(3000); } catch { }
        }

        public static List<AuditEntry> ReadFile(string path)
        {
            string name = Path.GetFileName(path) ?? "";
            string legacy = name.StartsWith("ClientTool_", StringComparison.OrdinalIgnoreCase) ? "Eski: ClientTool"
                          : name.StartsWith("TsTool_", StringComparison.OrdinalIgnoreCase) ? "Eski: TsTool" : "";
            string[] lines = null;
            for (int i = 0; i < 3 && lines == null; i++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sr = new StreamReader(fs, Encoding.UTF8))
                        lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                }
                catch { Thread.Sleep(200); }
            }
            var res = new List<AuditEntry>();
            if (lines == null) return res;
            for (int i = lines.Length - 1; i >= 0; i--)
                if (!string.IsNullOrWhiteSpace(lines[i])) res.Add(AuditEntry.Parse(lines[i].TrimStart('﻿'), legacy));
            return res;
        }

        public static List<string> ListFiles()
        {
            try
            {
                var dir = new DirectoryInfo(DataDir.Path);
                return dir.GetFiles("*.log")
                    .Where(f => Regex.IsMatch(f.Name, @"^(SccmTool|ClientTool|TsTool)_\d{6}\.log$", RegexOptions.IgnoreCase))
                    .OrderByDescending(f => Regex.Match(f.Name, @"\d{6}").Value).ThenBy(f => f.Name)
                    .Select(f => f.Name).ToList();
            }
            catch { return new List<string>(); }
        }
    }
}
