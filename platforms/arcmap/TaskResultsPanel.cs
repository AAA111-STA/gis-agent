using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    // Presentation is derived from reported tool results, never from filenames
    // guessed by the model or from a fixed task/card template.
    internal sealed class TaskResultsPanel : UserControl
    {
        internal sealed class Item
        {
            internal string Key, Kind, Title, Path, Detail, Diff, BackupId, LocateButtonText, PreviewImagePath, RepairLayer;
            internal bool AddedToMap, CanMap, NeedsReproject;
            internal JObject LocatePayload;
            internal readonly List<(string Label, JObject Payload)> ExtraLocates = new List<(string Label, JObject Payload)>();
        }
        private readonly List<ResultRow> rows = new List<ResultRow>();
        private readonly Button more = new Button { FlatStyle = FlatStyle.Flat, AutoSize = false };
        private bool expanded;
        private bool colorful = true;
        internal bool Colorful { get => colorful; set { if (colorful == value) return; colorful = value; foreach (var row in rows) row.ApplyColorful(value); Invalidate(); } }
        private string HeaderCaption { get { var files = rows.Count(row => !SourceKind(row.Item.Kind)); var sources = rows.Count - files; return files == 0 ? "来源 · " + sources + "项" : sources == 0 ? "本轮结果 · " + files + "项" : "本轮结果 · " + files + "项 · 来源 " + sources + "项"; } }
        private static bool SourceKind(string kind) => kind == "search" || kind == "source" || kind == "reference";
        private static string StringValue(JToken value) => value?.Type == JTokenType.String ? value.Value<string>() : null;
        internal event Action Changed;
        internal int ResultCount => rows.Count;
        internal TaskResultsPanel(IReadOnlyList<Item> items, Action<string> addMap, Action<string> openAnalytics = null, Action<string> rollbackBackup = null, Action<JObject> locateFeature = null, bool colorful = true, Action<string> repairGeometry = null, Action<string> unifyCrs = null)
        {
            this.colorful = colorful;
            BackColor = SystemColors.Window; SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
            foreach (var item in items) { var row = new ResultRow(item, addMap, openAnalytics, rollbackBackup, locateFeature, colorful, repairGeometry, unifyCrs); rows.Add(row); Controls.Add(row); }
            more.FlatAppearance.BorderSize = 0; more.ForeColor = SystemColors.GrayText; more.Click += (_, e) => { expanded = !expanded; Reflow(); Changed?.Invoke(); };
            Controls.Add(more); AccessibleName = "本轮实际结果，共" + rows.Count + "项";
        }
        internal static List<Item> Collect(JArray observations, string workspace)
        {
            var found = new Dictionary<string, Item>(StringComparer.Ordinal);
            Action<Item> add = item => { if (found.TryGetValue(item.Key, out var previous)) { if (previous.Kind == "source" && item.Kind == "search") return; if (!string.IsNullOrEmpty(previous.Diff) && !string.IsNullOrEmpty(item.Diff)) item.Diff = previous.Diff + "\r\n\r\n--- 后续变更 ---\r\n" + item.Diff; } found[item.Key] = item; };
            Func<string, string> absolute = path => { try { if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathRooted(path) && string.IsNullOrWhiteSpace(workspace)) return null; return System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(workspace, path)); } catch (ArgumentException) { return null; } catch (NotSupportedException) { return null; } catch (IOException) { return null; } };
            foreach (var observation in observations.OfType<JObject>())
            {
                if ((bool?)observation["failed"] == true) continue;
                var name = (string)observation["name"]; var args = observation["arguments"] as JObject ?? new JObject(); var result = observation["result"] as JObject ?? new JObject();
                var analyticsFile = absolute(StringValue(result["analyticsFile"]));
                if (analyticsFile != null && File.Exists(analyticsFile))
                {
                    var tabs = (result["chartTabs"] as JArray)?.Values<string>().ToArray() ?? new string[0];
                    add(new Item
                    {
                        Key = "analytics:" + analyticsFile.ToUpperInvariant(),
                        Kind = "analytics",
                        Path = analyticsFile,
                        Title = StringValue(result["analyticsTitle"]) ?? "空间统计可视化",
                        Detail = "交互式统计图表" + (tabs.Length > 0 ? " · " + string.Join(" / ", tabs) : ""),
                    });
                }
                var backupId = StringValue((result["backup"] as JObject)?["backupId"]);
                foreach (var output in (result["outputs"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    var path = absolute(StringValue(output["value"])); if (path == null) continue;
                    var check = output["validation"] as JObject ?? result["validation"] as JObject;
                    var status = StringValue(check?["status"]) ?? StringValue(result["validationStatus"]);
                    var dataset = output["dataset"] as JObject; var parts = new List<string>();
                    var sr = dataset?["spatialReference"] as JObject; var wkid = sr?["wkid"] ?? sr?["factoryCode"];
                    if (wkid != null && wkid.Type == JTokenType.Integer && (long)wkid > 0) parts.Add("WKID " + wkid); else if (StringValue(sr?["name"]) != null) parts.Add(StringValue(sr["name"]));
                    if (dataset?["width"]?.Type == JTokenType.Integer && dataset?["height"]?.Type == JTokenType.Integer) parts.Add(dataset["width"] + " × " + dataset["height"]);
                    if (status == "passed" || status == "verified") parts.Add("检查通过"); else if (status == "failed") parts.Add("检查未通过"); else if (!string.IsNullOrEmpty(status)) parts.Add("待核对");
                    var band = ((check?["details"] as JObject)?["bands"] as JArray)?.OfType<JObject>().FirstOrDefault();
                    if (band?["validPixels"] != null && band["invalidPixels"] != null) parts.Add("有效像元 " + band["validPixels"] + " · 无效 " + band["invalidPixels"]);
                    var mapped = output["addedToMap"]?.Type == JTokenType.Boolean && output["addedToMap"].Value<bool>(); if (mapped) parts.Add("已加入地图");
                    var outItem = new Item { Key = "file:" + path.ToUpperInvariant(), Kind = dataset == null ? "file" : "gis", Path = path, Title = System.IO.Path.GetFileName(path), Detail = string.Join(" · ", parts), AddedToMap = mapped, CanMap = !mapped && status == "passed" && Mappable(path), BackupId = backupId };
                    if (string.Equals(System.IO.Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                        outItem.PreviewImagePath = path;
                    if (mapped && dataset != null)
                    {
                        outItem.LocatePayload = new JObject { ["layerName"] = path };
                        outItem.LocateButtonText = "定位图层";
                    }
                    add(outItem);
                }
                if (name == "gis_prepare_inputs")
                {
                    foreach (var inp in (result["inputs"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        var path = absolute(StringValue(inp["source"]));
                        if (path == null) continue;
                        var key = "file:" + path.ToUpperInvariant();
                        if (found.ContainsKey(key)) continue;
                        var layerTarget = StringValue(inp["mapLayer"]?["name"]) ?? path;
                        var geomType = StringValue(inp["dataset"]?["geometryType"]);
                        add(new Item
                        {
                            Key = key,
                            Kind = "gis",
                            Path = path,
                            Title = System.IO.Path.GetFileName(path),
                            Detail = string.IsNullOrEmpty(geomType) ? "已打开并加入地图" : "矢量 (" + geomType + ") · 已打开并加入地图",
                            AddedToMap = true,
                            CanMap = false,
                            LocatePayload = new JObject { ["layerName"] = layerTarget },
                            LocateButtonText = "定位图层",
                        });
                    }
                }
                if (name == "gis_add_to_map" && result["addedToMap"]?.Type == JTokenType.Boolean && result["addedToMap"].Value<bool>())
                {
                    var path = absolute(StringValue(result["source"]));
                    if (path != null)
                        add(new Item
                        {
                            Key = "file:" + path.ToUpperInvariant(),
                            Kind = "gis",
                            Path = path,
                            Title = System.IO.Path.GetFileName(path),
                            Detail = "检查通过 · 已加入地图",
                            AddedToMap = true,
                            CanMap = false,
                            LocatePayload = new JObject { ["layerName"] = StringValue(result["name"]) ?? path },
                            LocateButtonText = "定位图层",
                        });
                }
                if (name == "gis_preview_table" && StringValue(result["format"]) == "attribute-table")
                {
                    var path = absolute(StringValue(result["source"]) ?? StringValue(args["path"]));
                    var rowsArr = (result["rows"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
                    if (path != null && rowsArr.Count > 0 && !TabularFile(path)
                        && !path.EndsWith(".vat.dbf", StringComparison.OrdinalIgnoreCase)
                        && !(path.EndsWith(".dbf", StringComparison.OrdinalIgnoreCase) && !File.Exists(System.IO.Path.ChangeExtension(path, ".shp"))))
                    {
                        var oidCol = StringValue(result["oidField"]) ?? FindOidColumn(rowsArr[0]);
                        var oids = new List<int>();
                        if (!string.IsNullOrEmpty(oidCol))
                        {
                            foreach (var rowObj in rowsArr)
                            {
                                var tok = rowObj[oidCol];
                                if (tok != null && int.TryParse(tok.ToString(), out var oid) && !oids.Contains(oid)) oids.Add(oid);
                            }
                        }
                        var whereClause = StringValue(args["where"]);
                        if (oids.Count > 0 || !string.IsNullOrWhiteSpace(whereClause))
                        {
                            var previewItem = new Item
                            {
                                Key = "preview:" + path.ToUpperInvariant() + ":" + (whereClause ?? ""),
                                Kind = "gis",
                                Path = path,
                                Title = System.IO.Path.GetFileName(path) + " · 矢量属性结果",
                                Detail = "命中 " + rowsArr.Count + " 条要素" + (oids.Count > 0 ? " · " + (oidCol ?? "FID") + ": " + string.Join(", ", oids.Take(5)) + (oids.Count > 5 ? "…" : "") : ""),
                                LocatePayload = new JObject { ["layerName"] = path },
                                LocateButtonText = oids.Count > 0 ? "高亮定位 (" + oids.Count + "个要素)" : "高亮定位筛选要素",
                            };
                            if (oids.Count > 0) previewItem.LocatePayload["objectIds"] = new JArray(oids.Take(50));
                            if (!string.IsNullOrWhiteSpace(whereClause)) previewItem.LocatePayload["where"] = whereClause;
                            if (oids.Count > 1)
                            {
                                foreach (var oid in oids.Take(3))
                                    previewItem.ExtraLocates.Add(("定位 " + (oidCol ?? "FID") + " " + oid, new JObject { ["layerName"] = path, ["objectIds"] = new JArray(oid) }));
                            }
                            add(previewItem);
                        }
                    }
                }
                if (name == "gis_health_check")
                {
                    foreach (var ds in (result["datasets"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        var path = absolute(StringValue(ds["source"]));
                        var geom = ds["geometryHealth"] as JObject;
                        if (path == null || geom == null) continue;
                        var defectOids = (geom["defectOids"] as JArray)?.Values<int>().ToList() ?? new List<int>();
                        var probs = (int?)geom["geometryProblems"] ?? 0;
                        if (defectOids.Count > 0 || probs > 0)
                        {
                            var healthItem = new Item
                            {
                                Key = "health:" + path.ToUpperInvariant(),
                                Kind = "gis",
                                Path = path,
                                Title = System.IO.Path.GetFileName(path) + " · 几何检查异常",
                                Detail = "发现 " + Math.Max(probs, defectOids.Count) + " 处几何拓扑问题" + (defectOids.Count > 0 ? "（含 FID " + string.Join(", ", defectOids.Take(5)) + (defectOids.Count > 5 ? "…" : "") + "）" : ""),
                                LocatePayload = defectOids.Count > 0 ? new JObject { ["layerName"] = path, ["objectIds"] = new JArray(defectOids.Take(50)) } : null,
                                LocateButtonText = defectOids.Count > 0 ? "高亮定位问题要素 (" + defectOids.Count + ")" : null,
                                RepairLayer = StringValue(ds["name"]) ?? path,
                            };
                            if (defectOids.Count > 1)
                            {
                                foreach (var oid in defectOids.Take(2))
                                    healthItem.ExtraLocates.Add(("定位 FID " + oid, new JObject { ["layerName"] = path, ["objectIds"] = new JArray(oid) }));
                            }
                            add(healthItem);
                        }
                    }
                    var warnings = (result["warnings"] as JArray)?.Values<string>().ToList() ?? new List<string>();
                    if (warnings.Any(w => !string.IsNullOrEmpty(w) && (w.Contains("坐标系") || w.Contains("投影"))))
                    {
                        add(new Item
                        {
                            Key = "health:crs-mismatch",
                            Kind = "gis",
                            Path = "",
                            Title = "工程坐标系不一致",
                            Detail = string.Join("；", warnings.Where(w => !string.IsNullOrEmpty(w) && (w.Contains("坐标系") || w.Contains("投影"))).Take(2)),
                            NeedsReproject = true,
                        });
                    }
                }
                if (name == "gis_locate_feature" && (bool?)result["located"] == true)
                {
                    var layer = StringValue(result["layer"]) ?? StringValue(args["layerName"]);
                    if (!string.IsNullOrWhiteSpace(layer))
                    {
                        var resOids = (result["objectIds"] as JArray)?.Values<int>().ToList() ?? (args["objectIds"] as JArray)?.Values<int>().ToList() ?? new List<int>();
                        var cnt = (int?)result["matchedCount"] ?? resOids.Count;
                        var payload = new JObject { ["layerName"] = layer };
                        if (resOids.Count > 0) payload["objectIds"] = new JArray(resOids.Take(50));
                        if (!string.IsNullOrWhiteSpace(StringValue(args["where"]))) payload["where"] = StringValue(args["where"]);
                        add(new Item
                        {
                            Key = "locate:" + layer.ToUpperInvariant() + ":" + string.Join(",", resOids.Take(10)) + ":" + (StringValue(args["where"]) ?? ""),
                            Kind = "locate",
                            Path = layer,
                            Title = layer + " · 地图定位",
                            Detail = cnt > 0 ? "已高亮选中 " + cnt + " 个矢量要素" + (resOids.Count > 0 ? "（" + (StringValue(result["oidField"]) ?? "FID") + ": " + string.Join(", ", resOids.Take(5)) + (resOids.Count > 5 ? "…" : "") + "）" : "") : "已缩放至图层范围",
                            LocatePayload = payload,
                            LocateButtonText = "再次闪烁定位",
                        });
                    }
                }
                if (name == "mkdir" || name == "write" || name == "edit" || name == "web_fetch" && result["path"] != null)
                {
                    var path = absolute(StringValue(result["path"]) ?? (name == "web_fetch" ? StringValue(args["output"]) : StringValue(args["path"])));
                    if (path != null)
                    {
                        var folder = name == "mkdir"; var diff = StringValue(result["diff"]) ?? StringValue((result["details"] as JObject)?["diff"]);
                        add(new Item { Key = "file:" + path.ToUpperInvariant(), Kind = folder ? "directory" : name == "edit" ? "edit" : "file", Path = path, Title = System.IO.Path.GetFileName(path), Diff = diff,
                            Detail = folder ? (bool?)result["created"] == false ? "使用现有文件夹" : "创建文件夹" : name == "edit" ? "编辑文件" : name == "write" ? "写入文件" : "下载文件" });
                    }
                }
                foreach (var source in ((name == "web_search" ? result["results"] as JArray : null) ?? new JArray()).OfType<JObject>())
                {
                    var url = WebUrl(StringValue(source["url"])); if (url != null) add(new Item { Key = "web:" + url, Kind = "search", Path = url, Title = StringValue(source["title"]) ?? new Uri(url).Host, Detail = "搜索结果 · " + new Uri(url).Host });
                }
                if (name == "web_fetch" && result["path"] == null && !string.IsNullOrWhiteSpace(StringValue(result["text"])))
                {
                    var url = WebUrl(StringValue(result["url"]) ?? StringValue(args["url"])); if (url != null) add(new Item { Key = "web:" + url, Kind = "source", Path = url, Title = StringValue(result["title"]) ?? new Uri(url).Host, Detail = "已读取来源 · " + new Uri(url).Host });
                }
                if (name == "gis_library_query") foreach (var source in (result["sources"] as JArray ?? new JArray()).OfType<JObject>()) { var excerpt = source["excerpt"] as JObject; if (string.IsNullOrWhiteSpace(StringValue(excerpt?["text"]))) continue; var path = absolute(StringValue(source["source"])); if (path == null) continue; var position = excerpt?["startLine"]?.Type == JTokenType.Integer ? " · 第" + excerpt["startLine"] + "行起" : ""; add(new Item { Key = "reference:" + path.ToUpperInvariant(), Kind = "reference", Path = path, Title = StringValue(source["title"]) ?? System.IO.Path.GetFileName(path), Detail = "已读取资料" + position }); }
            }
            return found.Values.ToList();
        }
        private static bool Mappable(string path) => new[] { ".tif", ".tiff", ".img", ".shp", ".lyr" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());
        private static bool TabularFile(string path) => new[] { ".csv", ".tsv", ".txt", ".xlsx", ".xls" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());
        private static string FindOidColumn(JObject row)
        {
            foreach (var p in row.Properties())
            {
                if (string.Equals(p.Name, "FID", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, "OBJECTID", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, "OID", StringComparison.OrdinalIgnoreCase))
                    return p.Name;
            }
            return null;
        }
        private static string WebUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http") ? uri.AbsoluteUri : null;
        internal void Reflow()
        {
            int headerHeight; using (var bold = new Font(Font, FontStyle.Bold)) headerHeight = TextRenderer.MeasureText(HeaderCaption, bold, new Size(Math.Max(1, Width - 20), 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            var preview = Width < 280 || Font.Height > 21 ? 2 : 4;
            var y = headerHeight + 20; var count = expanded ? rows.Count : Math.Min(preview, rows.Count);
            for (var index = 0; index < rows.Count; index++) { var row = rows[index]; row.Visible = index < count; if (!row.Visible) continue; row.SetBounds(10, y, Math.Max(20, Width - 20), 30); row.Reflow(); y += row.Height + 9; }
            more.Visible = rows.Count > preview; if (more.Visible) { more.Text = expanded ? "收起" : "再显示 " + (rows.Count - preview) + " 项"; more.SetBounds(6, y, Math.Max(30, Width - 12), Font.Height + 17); y = more.Bottom + 4; }
            Height = y + 5; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath()) using (var pen = new Pen(SystemColors.ControlLight)) { var r = new Rectangle(0, 0, Math.Max(12, Width - 1), Math.Max(12, Height - 1)); path.AddArc(r.X, r.Y, 14, 14, 180, 90); path.AddArc(r.Right - 14, r.Y, 14, 14, 270, 90); path.AddArc(r.Right - 14, r.Bottom - 14, 14, 14, 0, 90); path.AddArc(r.X, r.Bottom - 14, 14, 14, 90, 90); path.CloseFigure(); e.Graphics.DrawPath(pen, path); }
            using (var bold = new Font(Font, FontStyle.Bold)) TextRenderer.DrawText(e.Graphics, HeaderCaption, bold, new Rectangle(10, 8, Math.Max(1, Width - 20), Font.Height * 4), ForeColor, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
        private sealed class ResultRow : UserControl
        {
            internal Item Item { get; }
            private readonly LinkLabel title = new LinkLabel { AutoEllipsis = true, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline };
            private readonly Label detail = new Label { AutoSize = false, ForeColor = SystemColors.GrayText, UseMnemonic = false };
            private readonly PictureBox previewBox = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand, Visible = false, BorderStyle = BorderStyle.FixedSingle };
            private Image previewImage;
            private readonly FlowLayoutPanel actions = new FlowLayoutPanel { WrapContents = true, Margin = Padding.Empty, Padding = Padding.Empty };
            private readonly ToolTip hint = new ToolTip();
            private bool colorful = true;
            private readonly List<(Button Btn, string Tone)> styledButtons = new List<(Button, string)>();
            internal ResultRow(Item item, Action<string> addMap, Action<string> openAnalytics, Action<string> rollbackBackup, Action<JObject> locateFeature, bool colorful = true, Action<string> repairGeometry = null, Action<string> unifyCrs = null)
            {
                this.colorful = colorful;
                Item = item; BackColor = SystemColors.Window; title.Text = item.Title; detail.Text = item.Detail; hint.SetToolTip(title, item.Path); Controls.Add(title); Controls.Add(detail); Controls.Add(previewBox); Controls.Add(actions);
                if (!string.IsNullOrEmpty(item.PreviewImagePath) && File.Exists(item.PreviewImagePath))
                {
                    try
                    {
                        using (var fs = new FileStream(item.PreviewImagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var src = Image.FromStream(fs))
                        {
                            var maxW = 240;
                            var scale = src.Width > maxW ? (double)maxW / src.Width : 1.0;
                            var w = Math.Max(1, (int)Math.Round(src.Width * scale));
                            var h = Math.Max(1, (int)Math.Round(src.Height * scale));
                            previewImage = new Bitmap(src, w, h);
                            previewBox.Image = previewImage;
                            previewBox.Visible = true;
                            hint.SetToolTip(previewBox, "点击查看大图");
                            previewBox.Click += (_, __) => { try { Process.Start(new ProcessStartInfo(item.PreviewImagePath) { UseShellExecute = true }); } catch { } };
                        }
                    }
                    catch { }
                }
                SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
                Action<string, string, Action> button = (caption, tone, action) => {
                    var control = new Button { Text = caption, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 6, 4), Padding = new Padding(6, 2, 6, 2) };
                    control.Click += (_, e) => { try { action(); } catch (Exception failure) { MessageBox.Show(this, failure.Message, "结果操作", MessageBoxButtons.OK, MessageBoxIcon.Information); } };
                    styledButtons.Add((control, tone));
                    StyleButton(control, tone, colorful);
                    actions.Controls.Add(control);
                };
                if (item.Kind == "search" || item.Kind == "source") { title.LinkColor = SystemColors.HotTrack; title.LinkClicked += (_, e) => { try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true }); } catch (Exception failure) { MessageBox.Show(this, failure.Message, "打开来源"); } }; }
                else if (item.Kind == "analytics")
                {
                    title.LinkArea = new LinkArea(0, 0);
                    button("打开交互图表", "violet", () => { if (openAnalytics != null) openAnalytics(item.Path); else throw new InvalidOperationException("当前视图不支持统计图表窗口。"); });
                    button("定位文件", "slate", () => { if (File.Exists(item.Path)) Process.Start(new ProcessStartInfo("explorer.exe", "/select," + TerminalDialog.Quote(item.Path)) { UseShellExecute = true }); });
                }
                else if (item.Kind == "locate")
                {
                    title.LinkArea = new LinkArea(0, 0);
                    if (item.LocatePayload != null && locateFeature != null) button(item.LocateButtonText ?? "再次闪烁定位", "blue", () => locateFeature(item.LocatePayload));
                }
                else
                {
                    title.LinkArea = new LinkArea(0, 0);
                    if (!string.IsNullOrEmpty(item.Path))
                        button(item.Kind == "directory" ? "打开文件夹" : "定位文件", "slate", () => { if (Directory.Exists(item.Path)) Process.Start(new ProcessStartInfo("explorer.exe", TerminalDialog.Quote(item.Path)) { UseShellExecute = true }); else if (File.Exists(item.Path)) Process.Start(new ProcessStartInfo("explorer.exe", "/select," + TerminalDialog.Quote(item.Path)) { UseShellExecute = true }); else throw new FileNotFoundException("该结果当前已不存在。", item.Path); });
                    if (item.LocatePayload != null && locateFeature != null) button(item.LocateButtonText ?? "定位闪烁", "blue", () => locateFeature(item.LocatePayload));
                    if (locateFeature != null) foreach (var extra in item.ExtraLocates) button(extra.Label, "blue", () => locateFeature(extra.Payload));
                    if (!string.IsNullOrEmpty(item.RepairLayer) && repairGeometry != null) button("修复几何", "amber", () => repairGeometry(item.RepairLayer));
                    if (item.NeedsReproject && unifyCrs != null) button("统一投影", "blue", () => unifyCrs(item.Path ?? ""));
                    if (!string.IsNullOrEmpty(item.Diff)) button("查看变更", "teal", () => ShowDiff(this, item));
                    if (item.CanMap) button("加到地图", "green", () => addMap(item.Path));
                    if (!string.IsNullOrEmpty(item.BackupId) && rollbackBackup != null) button("撤销还原", "amber", () => rollbackBackup(item.BackupId));
                }
            }
            internal void ApplyColorful(bool enable)
            {
                colorful = enable;
                foreach (var entry in styledButtons) StyleButton(entry.Btn, entry.Tone, enable);
                Invalidate();
            }
            private static void StyleButton(Button control, string tone, bool enable)
            {
                if (!enable || SystemInformation.HighContrast) {
                    control.BackColor = SystemColors.Window; control.ForeColor = SystemColors.WindowText; control.FlatAppearance.BorderColor = SystemColors.ControlLight; return;
                }
                switch (tone) {
                    case "violet": control.BackColor = Color.FromArgb(245, 243, 255); control.ForeColor = Color.FromArgb(91, 33, 182); control.FlatAppearance.BorderColor = Color.FromArgb(196, 181, 253); break;
                    case "green": control.BackColor = Color.FromArgb(236, 253, 245); control.ForeColor = Color.FromArgb(4, 120, 87); control.FlatAppearance.BorderColor = Color.FromArgb(110, 231, 183); break;
                    case "blue": control.BackColor = Color.FromArgb(239, 246, 255); control.ForeColor = Color.FromArgb(29, 78, 216); control.FlatAppearance.BorderColor = Color.FromArgb(147, 197, 253); break;
                    case "amber": control.BackColor = Color.FromArgb(255, 251, 235); control.ForeColor = Color.FromArgb(180, 83, 9); control.FlatAppearance.BorderColor = Color.FromArgb(252, 211, 77); break;
                    case "teal": control.BackColor = Color.FromArgb(240, 253, 250); control.ForeColor = Color.FromArgb(15, 118, 110); control.FlatAppearance.BorderColor = Color.FromArgb(94, 234, 212); break;
                    default: control.BackColor = Color.FromArgb(248, 250, 252); control.ForeColor = Color.FromArgb(51, 65, 85); control.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225); break;
                }
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!colorful || SystemInformation.HighContrast) return;
                Color stripe;
                switch (Item.Kind) {
                    case "analytics": stripe = Color.FromArgb(139, 92, 246); break;
                    case "locate": stripe = Color.FromArgb(59, 130, 246); break;
                    case "gis": stripe = Item.Title.Contains("异常") ? Color.FromArgb(245, 158, 11) : Color.FromArgb(16, 185, 129); break;
                    case "edit": case "file": stripe = Color.FromArgb(20, 184, 166); break;
                    default: stripe = Color.FromArgb(148, 163, 184); break;
                }
                using (var brush = new SolidBrush(stripe)) e.Graphics.FillRectangle(brush, 0, 2, 3, Math.Max(4, Height - 4));
            }
            internal void Reflow()
            {
                var left = colorful && !SystemInformation.HighContrast ? 8 : 0;
                var w = Math.Max(10, Width - left);
                title.SetBounds(left, 0, w, Font.Height + 7);
                var lines = string.IsNullOrEmpty(Item.Detail) ? 0 : TextRenderer.MeasureText(Item.Detail, Font, new Size(Math.Max(1, w), 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                detail.SetBounds(left, title.Bottom + 1, w, lines); detail.Visible = lines > 0;
                var nextTop = detail.Bottom + 7;
                if (previewBox.Visible && previewImage != null)
                {
                    var boxW = Math.Min(w, 220);
                    var boxH = Math.Max(48, Math.Min(160, (int)Math.Round(boxW * (double)previewImage.Height / Math.Max(1, previewImage.Width))));
                    previewBox.SetBounds(left, detail.Bottom + 5, boxW, boxH);
                    nextTop = previewBox.Bottom + 7;
                }
                foreach (Control button in actions.Controls) button.MaximumSize = new Size(Math.Max(25, w - 2), Font.Height * 3 + 12);
                actions.SetBounds(left, nextTop, w, 100); actions.PerformLayout(); actions.Height = actions.Controls.Count == 0 ? 0 : actions.Controls.Cast<Control>().Max(button => button.Bottom + button.Margin.Bottom);
                Height = actions.Bottom;
            }
            protected override void Dispose(bool disposing) { if (disposing) { hint.Dispose(); previewBox.Image = null; previewImage?.Dispose(); previewImage = null; } base.Dispose(disposing); }
        }
        private static void ShowDiff(IWin32Window owner, Item item)
        {
            using (var dialog = new Form { Text = "变更记录 · " + item.Title, StartPosition = FormStartPosition.CenterParent, Size = new Size(700, 500), MinimizeBox = false, MaximizeBox = true })
            using (var text = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, DetectUrls = false, BorderStyle = BorderStyle.None, Font = new Font(FontFamily.GenericMonospace, 10), BackColor = SystemColors.Window, Text = item.Diff })
            { dialog.Controls.Add(text); dialog.ShowDialog(owner); }
        }
    }
}
