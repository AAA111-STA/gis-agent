using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AnalyticsDashboardForm
    {
        private static string FigurePreferencesPath => Path.Combine(AgentSettings.Root, "ArcMap", "chart-styles.json");
        internal event Func<JObject,Task> AnalysisRequested;
        private bool exporting;
        private bool analyzing;

        private void SendFigurePreferences()
        {
            var settings = File.Exists(FigurePreferencesPath) ? JObject.Parse(File.ReadAllText(FigurePreferencesPath, Encoding.UTF8)) : new JObject { ["charts"] = new JObject(), ["templates"] = new JObject() };
            Send(new JObject { ["type"] = "chart_preferences", ["settings"] = settings,
                ["fonts"] = new JArray(FontFamily.Families.Select(font => font.Name).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)) });
        }

        private async Task<bool> ReceiveFigureMessage(JObject msg)
        {
            switch ((string)msg["type"])
            {
                case "save_chart_preferences":
                    var settings = msg["settings"] as JObject;
                    if (settings == null || !(settings["charts"] is JObject) || settings.ToJson().Length > 2 * 1024 * 1024)
                        throw new InvalidDataException("图表样式数据无效或过大。");
                    AgentSettings.Save(FigurePreferencesPath, settings);
                    return true;
                case "import_chart_style":
                    using (var dialog = new OpenFileDialog { Filter = "图表样式|*.json", Title = "导入图表样式" })
                        if (dialog.ShowDialog(this) == DialogResult.OK)
                        {
                            if (new FileInfo(dialog.FileName).Length > 128 * 1024) throw new InvalidDataException("样式文件超过128 KB。");
                            var styleFile = JObject.Parse(File.ReadAllText(dialog.FileName, Encoding.UTF8));
                            var style = styleFile["style"] as JObject;
                            if ((int?)styleFile["version"] != 1 || style == null) throw new InvalidDataException("无法识别该样式文件。");
                            Send(new JObject { ["type"] = "chart_style_imported", ["style"] = style });
                        }
                    return true;
                case "reanalyze":
                    if(analyzing)return true;
                    analyzing=true;
                    try { status.Text="正在根据所选变量与筛选范围重新计算…";if(AnalysisRequested!=null)await AnalysisRequested(msg); }
                    finally { analyzing=false; }
                    return true;
                case "export_figure":
                    if (exporting) throw new InvalidOperationException("正在导出上一张图，请稍候。");
                    var format = ((string)msg["format"] ?? "pdf").ToLowerInvariant();
                    if (!new[] { "pdf", "png", "tiff" }.Contains(format)) throw new InvalidDataException("请选择 PDF、PNG 或 TIFF。");
                    using (var dialog = new SaveFileDialog { FileName = SanitizeFileName((string)msg["defaultName"]), Filter = format.ToUpperInvariant() + " 图形|*." + format, OverwritePrompt = true })
                        if (dialog.ShowDialog(this) == DialogResult.OK)
                        {
                            exporting = true; status.Text = "正在生成论文图形…";
                            try
                            {
                                await ExportFigureToPath(msg, dialog.FileName);
                                status.Text = "已导出：" + Path.GetFileName(dialog.FileName);
                                Send(new JObject { ["type"] = "export_done", ["success"] = true, ["path"] = dialog.FileName });
                            }
                            catch (Exception error)
                            {
                                status.Text = "导出未完成：" + error.Message;
                                Send(new JObject { ["type"] = "export_done", ["success"] = false, ["error"] = error.Message });
                            }
                            finally { exporting = false; }
                        }
                    return true;
            }
            return false;
        }

        internal static async Task<JObject> ExportFigureToPath(JObject message, string path)
        {
            var svg = (string)message["svg"];
            if (string.IsNullOrEmpty(svg) || Encoding.UTF8.GetByteCount(svg) > 16 * 1024 * 1024 || svg.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new InvalidDataException("图形为空、包含外部声明或超过16 MB。");
            return await GeoprocessWorker.Execute(new JObject {
                ["action"] = "export_figure", ["engine"] = "gdal", ["svg"] = svg, ["output"] = Path.GetFullPath(path),
                ["format"] = message["format"]?.DeepClone(), ["widthMm"] = message["widthMm"]?.DeepClone(),
                ["heightMm"] = message["heightMm"]?.DeepClone(), ["dpi"] = message["dpi"]?.DeepClone(),
                ["plotCache"] = Path.Combine(AgentSettings.Root, "ArcMap", "plot-cache"), ["timeoutSeconds"] = 180,
            }, CancellationToken.None);
        }
    }
}
