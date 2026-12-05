using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ESRI.ArcGIS.Framework;
using ESRI.ArcGIS.esriSystem;
using Newtonsoft.Json.Linq;
using Path = System.IO.Path;

namespace GisAgent.ArcMap
{
    // Included only when built with NativeSmoke=true, never in the release add-in.
    internal static class NativeSmoke
    {
        internal static AgentPanel Panel { get; set; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PrintRect { internal int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct PrintRange
        {
            internal IntPtr device, target;
            internal PrintRect region, page;
            internal int first, last;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr option, ref PrintRange range);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr option, IntPtr range);

        internal static void RenderTranscript(Control control, Bitmap surface, Control panel)
        {
            if (control is RichTextBox text) { RenderRichText(text, surface, panel); return; }
            foreach (Control child in control.Controls) RenderTranscript(child, surface, panel);
        }

        private static void RenderRichText(RichTextBox text, Bitmap surface, Control panel)
        {
            if (!text.Visible || text.TextLength == 0) return;
            var position = panel.PointToClient(text.PointToScreen(Point.Empty));
            using (var rendered = new Bitmap(text.Width, text.Height))
            using (var graphics = Graphics.FromImage(rendered))
            {
                graphics.Clear(text.BackColor);
                var factor = 1440.0 / graphics.DpiX;
                var device = graphics.GetHdc();
                var range = new PrintRange
                {
                    device = device, target = device,
                    region = new PrintRect
                    {
                        left = 0, top = 0,
                        right = (int)(Math.Max(1, text.Width - 4) * factor),
                        bottom = (int)(text.Height * factor),
                    },
                    page = new PrintRect { right = (int)(text.Width * factor), bottom = (int)(text.Height * factor) },
                    first = 0, last = text.TextLength,
                };
                try { SendMessage(text.Handle, 0x439, new IntPtr(1), ref range); }
                finally
                {
                    SendMessage(text.Handle, 0x439, IntPtr.Zero, IntPtr.Zero);
                    graphics.ReleaseHdc(device);
                }
                var clip = new Rectangle(position, text.Size);
                for (var parent = text.Parent; parent != null && parent != panel.Parent; parent = parent.Parent)
                {
                    var origin = panel.PointToClient(parent.PointToScreen(Point.Empty));
                    clip.Intersect(new Rectangle(origin, parent.ClientSize));
                }
                using (var destination = Graphics.FromImage(surface))
                {
                    destination.SetClip(clip);
                    destination.DrawImageUnscaled(rendered, position);
                }
            }
        }

        internal static async void Start(IApplication application)
        {
            var fixture = Environment.GetCommandLineArgs().FirstOrDefault(arg => arg.EndsWith("ArcMap_Agent_Smoke.mxd", StringComparison.OrdinalIgnoreCase));
            if (fixture == null) return;
            var root = Path.GetDirectoryName(fixture);
            var evidencePath = Path.Combine(root, "native-evidence.json");
            var trace = new JObject();
            try
            {
                var options = JObject.Parse(File.ReadAllText(Path.Combine(root, "native-options.json")));
                Environment.SetEnvironmentVariable("GIS_AGENT_RUNTIME", (string)options["runtime"]);
                Environment.SetEnvironmentVariable("GIS_AGENT_GDAL_PYTHON", (string)options["gdalPython"]);
                trace["startedUtc"] = DateTime.UtcNow.ToString("O");
                trace["options"] = options.DeepClone();
                trace["binary"] = typeof(AgentPanel).Assembly.Location;
                using (var binaryStream = File.OpenRead(typeof(AgentPanel).Assembly.Location))
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    trace["binarySha256"] = BitConverter.ToString(sha.ComputeHash(binaryStream)).Replace("-", "");
                var mainMenu = application.Document.CommandBars.Find(
                    new UIDClass { Value = "{1E739F59-E45F-11D1-9496-080009EEBECB}" }, false, false) as ICommandBar;
                trace["nativeTopMenu"] = mainMenu?.Find(new UIDClass { Value = "GisAgent_ArcMap_Menu" }, false) != null;
                var dock = ((IDockableWindowManager)application).GetDockableWindow(
                    new UIDClass { Value = "GisAgent_ArcMap_Chat" });
                dock.Show(true);
                await Task.Delay(250);
                if ((bool?)options["layoutOnly"] == true)
                {
                    trace["layout"] = await Panel.VerifyConversation((string)options["modelUrl"], root);
                    return;
                }
                var tools = new ArcMapTools(application);
                var database = Path.Combine(root, "Fixture.gdb");
                var source = Path.Combine(root, "source_4326.tif");
                var output = Path.Combine(root, "projected_32648.tif");
                var copy = Path.Combine(root, "verified_copy.tif");
                var association = new JObject { ["researchRoot"] = root, ["geodatabases"] = new JArray(database) };
                var attachments = new[] { source };
                async Task Check(string key, string method, JObject args)
                {
                    trace["currentStep"] = key;
                    File.WriteAllText(evidencePath, trace.ToString());
                    try { trace[key] = await tools.Execute(method, args, association, attachments); }
                    catch (Exception error) { trace[key] = new JObject { ["error"] = error.ToString() }; }
                    trace.Remove("currentStep");
                    File.WriteAllText(evidencePath, trace.ToString());
                }
                await Check("project", "gis_project_context", new JObject());
                await Check("research", "gis_find_data", new JObject { ["query"] = "source" });
                await Check("database", "gis_list_geodatabase", new JObject { ["path"] = database });
                var url = (string)options["modelUrl"];
                if (!string.IsNullOrEmpty(url) && (bool?)options["naturalOnly"] != true)
                {
                    trace["live"] = await Panel.VerifyLiveModel(url,
                        "请调用工程读取工具，然后简短告诉我当前 ArcMap 工程的文件名及活动地图名。/no_think", root);
                    File.WriteAllText(evidencePath, trace.ToString());
                }
                await Check("parameters", "gis_describe_tool", new JObject { ["tool"] = "ProjectRaster_management" });
                await Check("source", "gis_inspect_dataset", new JObject { ["path"] = source });
                await Check("discovery", "gis_find_tools", new JObject { ["query"] = "ProjectRaster" });
                if (GeoprocessWorker.GdalConfigured)
                {
                    await Check("reproject", "gis_project_raster", new JObject
                    {
                        ["source"] = source, ["output"] = output, ["targetWkid"] = 32648, ["overwrite"] = true,
                    });
                    await Check("copy", "gis_copy_raster", new JObject
                    {
                        ["source"] = output, ["output"] = copy, ["overwrite"] = true,
                    });
                    await Check("output", "gis_inspect_dataset", new JObject { ["path"] = copy });
                    await Check("mapAfter", "gis_project_context", new JObject());
                }
                if (!string.IsNullOrEmpty(url) && (bool?)options["natural"] == true)
                {
                    await Check("addSource", "gis_add_to_map", new JObject { ["path"] = source });
                    tools.Document.CurrentContentsView.SelectedItem = tools.Document.FocusMap.get_Layer(0);
                    await Check("selectedProject", "gis_project_context", new JObject());
                    trace["natural"] = await Panel.VerifyLiveModel(url,
                        "把选中的栅格重投影到 WGS 84 / UTM 48N，结果保存到本任务测试目录 " + root +
                        "，文件名为 qwen_32648.tif，并加到地图。", root, association);
                    File.WriteAllText(evidencePath, trace.ToString());
                    if ((bool?)trace["natural"]["finished"] != true) return;
                }
                if (!string.IsNullOrEmpty(url) && (bool?)options["conversation"] == true)
                    trace["layout"] = await Panel.VerifyConversation(url, root);
            }
            catch (Exception error) { trace["failure"] = error.ToString(); }
            finally
            {
                trace["finishedUtc"] = DateTime.UtcNow.ToString("O");
                File.WriteAllText(evidencePath, trace.ToString());
            }
        }
    }
}
