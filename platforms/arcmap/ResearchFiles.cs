using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class ResearchFiles
    {
        internal static JObject Read(JObject request)
        {
            var path = Path.GetFullPath((string)request["path"] ?? throw new ArgumentException("请选择文件。"));
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("文件不存在。", path);
            var extension = info.Extension.ToLowerInvariant();
            if (info.Length > 64L * 1024 * 1024) throw new ArgumentException("文件超过64MB，请先导出需要阅读的部分。");
            JObject result;
            if (extension == ".xlsx") result = Spreadsheet(path, request);
            else if (extension == ".docx") result = Document(path, request);
            else if (extension == ".csv" || extension == ".tsv") result = Delimited(path, request, extension == ".tsv" ? '\t' : ',');
            else if (new[] { ".txt", ".md", ".py", ".r", ".rmd", ".json", ".geojson", ".ipynb", ".xml", ".yaml", ".yml", ".log", ".sql", ".prj", ".cpg", ".ini" }.Contains(extension))
                result = Text(path, request);
            else throw new ArgumentException("此文件不属于可直接阅读的文本、CSV/TSV、DOCX或XLSX。GIS数据请用数据检查工具；PDF请用PDF阅读工具。");
            result["source"] = path;
            result["sizeBytes"] = info.Length;
            result["modifiedUtc"] = info.LastWriteTimeUtc.ToString("O");
            return result;
        }

        private static int Offset(JObject request, string key) => Math.Max(1, Math.Min(1000000, (int?)request[key] ?? 1));
        private static int Limit(JObject request, string key, int fallback = 80) => Math.Max(1, Math.Min(300, (int?)request[key] ?? fallback));
        private static int CharacterLimit(JObject request) => Math.Max(512, Math.Min(24000, (int?)request["maxCharacters"] ?? 4000));
        private static StreamReader Reader(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Take(Math.Min(bytes.Length, 4096)).Count(value => value == 0) > 8 &&
                !(bytes.Length > 1 && (bytes[0] == 255 && bytes[1] == 254 || bytes[0] == 254 && bytes[1] == 255)))
                throw new ArgumentException("文件包含二进制内容，不能按普通文本阅读。");
            Encoding encoding = new UTF8Encoding(false, true);
            try { encoding.GetString(bytes); }
            catch (DecoderFallbackException) { encoding = Encoding.GetEncoding(54936); }
            return new StreamReader(new MemoryStream(bytes), encoding, true);
        }

        private static JObject Text(string path, JObject request)
        {
            using (var reader = Reader(path))
            {
                var lines = new List<string>();
                string line;
                var start = Offset(request, "startLine");
                var limit = Limit(request, "limit");
                var characterLimit = CharacterLimit(request);
                var index = 0;
                var count = 0;
                var more = false;
                var nextLine = start;
                var nextCharacter = Math.Max(0, (int?)request["startCharacter"] ?? 0);
                var endLine = start - 1;
                while ((line = reader.ReadLine()) != null)
                {
                    index++;
                    if (index < start) continue;
                    var offset = index == start ? Math.Min(nextCharacter, line.Length) : 0;
                    if (lines.Count >= limit || count + (lines.Count > 0 ? 1 : 0) >= characterLimit) { more = true; nextLine = index; nextCharacter = offset; break; }
                    var take = Math.Min(line.Length - offset, characterLimit - count - (lines.Count > 0 ? 1 : 0));
                    if (take > 0 && offset + take < line.Length && char.IsHighSurrogate(line[offset + take - 1])) take--;
                    count += take + (lines.Count > 0 ? 1 : 0); lines.Add(line.Substring(offset, take)); endLine = index;
                    if (offset + take < line.Length) { more = true; nextLine = index; nextCharacter = offset + take; break; }
                    nextLine = index + 1; nextCharacter = 0;
                }
                return new JObject { ["format"] = "text", ["encoding"] = reader.CurrentEncoding.WebName,
                    ["startLine"] = start, ["endLine"] = endLine,
                    ["text"] = string.Join("\n", lines), ["hasMore"] = more,
                    ["nextLine"] = more ? (JToken)nextLine : JValue.CreateNull(),
                    ["nextCharacter"] = more ? (JToken)nextCharacter : JValue.CreateNull() };
            }
        }

        private static IEnumerable<string[]> Records(TextReader reader, char delimiter)
        {
            var cells = new List<string>();
            var text = new StringBuilder();
            var quoted = false;
            var hasData = false;
            int current;
            while ((current = reader.Read()) >= 0)
            {
                var c = (char)current;
                hasData = true;
                if (c == '"')
                {
                    if (quoted && reader.Peek() == '"') { text.Append('"'); reader.Read(); }
                    else if (quoted || text.Length == 0) quoted = !quoted;
                    else text.Append(c);
                }
                else if (c == delimiter && !quoted) { cells.Add(text.ToString()); text.Clear(); }
                else if ((c == '\r' || c == '\n') && !quoted)
                {
                    if (c == '\r' && reader.Peek() == '\n') reader.Read();
                    cells.Add(text.ToString()); text.Clear();
                    yield return cells.ToArray(); cells.Clear(); hasData = false;
                }
                else text.Append(c);
                if (text.Length > 1000000 || cells.Count > 4096) throw new ArgumentException("表格单元格或列数超过阅读限制。");
            }
            if (quoted) throw new ArgumentException("CSV 引号未闭合。");
            if (hasData) { cells.Add(text.ToString()); yield return cells.ToArray(); }
        }

        private static JObject Delimited(string path, JObject request, char delimiter)
        {
            using (var reader = Reader(path))
            {
                var records = Records(reader, delimiter).GetEnumerator();
                if (!records.MoveNext()) return new JObject { ["format"] = "table", ["columns"] = new JArray(), ["rows"] = new JArray(), ["hasMore"] = false };
                var columns = records.Current;
                var start = Offset(request, "startRow");
                var limit = Limit(request, "limit", 30);
                var rows = new JArray();
                var index = 0;
                var more = false;
                var characters = 0;
                while (records.MoveNext())
                {
                    index++;
                    if (index < start) continue;
                    if (rows.Count >= limit || characters > 24000) { more = true; break; }
                    rows.Add(new JArray(records.Current));
                    characters += records.Current.Sum(value => value.Length);
                }
                return new JObject { ["format"] = "table", ["encoding"] = reader.CurrentEncoding.WebName,
                    ["columns"] = new JArray(columns), ["rows"] = rows, ["headerRow"] = 1,
                    ["startDataRow"] = start, ["endDataRow"] = start + rows.Count - 1,
                    ["hasMore"] = more, ["nextRow"] = more ? (JToken)(start + rows.Count) : JValue.CreateNull(),
                    ["note"] = "第一条记录为表头，行号按其后的数据记录计；这是分页预览，不是全表统计。" };
            }
        }

        private static XDocument Xml(ZipArchive archive, string name)
        {
            var entry = archive.GetEntry(name) ?? throw new ArgumentException("文档缺少内容文件：" + name);
            if (entry.Length > 32L * 1024 * 1024) throw new ArgumentException("文档内部内容超过阅读限制。");
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32L * 1024 * 1024 }))
                return XDocument.Load(reader);
        }

        private static JObject Document(string path, JObject request)
        {
            using (var archive = ZipFile.OpenRead(path))
            {
                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                var paragraphs = Xml(archive, "word/document.xml").Descendants(w + "p")
                    .Select(p => string.Concat(p.Descendants().Where(e => e.Name == w + "t" || e.Name == w + "tab" || e.Name == w + "br")
                        .Select(e => e.Name == w + "t" ? e.Value : e.Name == w + "tab" ? "\t" : "\n"))).ToList();
                var start = Offset(request, "startLine");
                var limit = Limit(request, "limit");
                var offset = Math.Max(0, (int?)request["startCharacter"] ?? 0);
                var page = new List<string>(); var budget = CharacterLimit(request); var next = start; var nextCharacter = offset; var last = start - 1; var clipped = false;
                for (var index = start - 1; index < paragraphs.Count && page.Count < limit; index++)
                {
                    var paragraph = paragraphs[index]; var begin = index == start - 1 ? Math.Min(offset, paragraph.Length) : 0;
                    var take = Math.Min(paragraph.Length - begin, budget);
                    if (take > 0 && begin + take < paragraph.Length && char.IsHighSurrogate(paragraph[begin + take - 1])) take--;
                    page.Add(paragraph.Substring(begin, take)); budget -= take + 1; last = index + 1;
                    if (begin + take < paragraph.Length) { clipped = true; next = index + 1; nextCharacter = begin + take; break; }
                    next = index + 2; nextCharacter = 0;
                    if (budget <= 0) break;
                }
                var text = string.Join("\n", page);
                return new JObject { ["format"] = "docx", ["paragraphCount"] = paragraphs.Count,
                    ["startParagraph"] = start, ["endParagraph"] = last,
                    ["text"] = text, ["textClipped"] = clipped, ["hasMore"] = next <= paragraphs.Count,
                    ["nextLine"] = next, ["nextCharacter"] = nextCharacter,
                    ["note"] = "按正文段落读取，包含表格内段落；段落号不等同于Word分页。" };
            }
        }

        private static JObject Spreadsheet(string path, JObject request)
        {
            using (var archive = ZipFile.OpenRead(path))
            {
                XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
                var sheets = Xml(archive, "xl/workbook.xml").Descendants(s + "sheet").ToList();
                var sheet = sheets.FirstOrDefault(item => (string)item.Attribute("name") == (string)request["sheet"]) ??
                    (request["sheet"] == null ? sheets.FirstOrDefault() : null);
                if (sheet == null) throw new ArgumentException("工作表不存在。可用工作表：" + string.Join("、", sheets.Select(item => (string)item.Attribute("name"))));
                var relations = Xml(archive, "xl/_rels/workbook.xml.rels");
                var relation = relations.Root.Elements().FirstOrDefault(item => (string)item.Attribute("Id") == (string)sheet.Attribute(r + "id"));
                if (relation == null || (string)relation.Attribute("TargetMode") == "External") throw new ArgumentException("不支持外部工作表引用。");
                var target = ((string)relation.Attribute("Target")).Replace('\\', '/');
                if (target.Contains("..")) throw new ArgumentException("工作表路径无效。");
                var member = target.StartsWith("/") ? target.TrimStart('/') : "xl/" + target;
                var shared = archive.GetEntry("xl/sharedStrings.xml") == null ? new List<string>() :
                    Xml(archive, "xl/sharedStrings.xml").Descendants(s + "si").Select(item => string.Concat(item.Descendants(s + "t").Select(t => t.Value))).ToList();
                var start = Offset(request, "startRow");
                var limit = Limit(request, "limit", 30);
                var rows = new JArray();
                var all = Xml(archive, member).Descendants(s + "row").ToList();
                var maximum = 0;
                var characters = 0;
                foreach (var row in all.Where(item => (int?)item.Attribute("r") >= start).Take(limit))
                {
                    var values = new JObject();
                    foreach (var cell in row.Elements(s + "c"))
                    {
                        var value = (string)cell.Element(s + "v") ?? string.Concat(cell.Descendants(s + "t").Select(t => t.Value));
                        if ((string)cell.Attribute("t") == "s" && int.TryParse(value, out var index) && index >= 0 && index < shared.Count) value = shared[index];
                        var reference = (string)cell.Attribute("r");
                        values[reference] = value;
                        if (cell.Element(s + "f") != null) values[reference + "_formula"] = (string)cell.Element(s + "f");
                        characters += value.Length;
                    }
                    if (characters > 24000 && rows.Count > 0) break;
                    maximum = (int?)row.Attribute("r") ?? start + rows.Count;
                    rows.Add(new JObject { ["row"] = maximum, ["cells"] = values });
                }
                return new JObject { ["format"] = "xlsx", ["sheet"] = (string)sheet.Attribute("name"),
                    ["sheets"] = new JArray(sheets.Select(item => (string)item.Attribute("name"))), ["rows"] = rows,
                    ["startRow"] = start, ["endRow"] = maximum, ["nextRow"] = Math.Max(start, maximum + 1),
                    ["hasMore"] = all.Any(item => (int?)item.Attribute("r") > maximum),
                    ["note"] = "保留单元格地址、原始值及公式缓存；日期可能为Excel序列数，未重新计算公式。" };
            }
        }
    }
}
