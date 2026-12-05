using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using ESRI.ArcGIS.Framework;
using ESRI.ArcGIS.esriSystem;

namespace GisAgent.ArcMap
{
    internal static class ConversationLinks
    {
        internal const string Scheme = "gis-agent-arcmap";
        internal static string Folder => Path.Combine(AgentSettings.Root, "ArcMap", "link-requests");
        internal static bool Available {
            get { using (var key = Registry.CurrentUser.OpenSubKey("Software\\Classes\\" + Scheme)) { var owner = (string)key?.GetValue("GISAgentOwner");
                    return !string.IsNullOrEmpty(owner) && File.Exists(Path.Combine(owner, "Open-GISAgentLink.ps1")) && SameDirectory(Path.Combine(owner, "settings"), AgentSettings.Root); } }
        }
        internal static bool SameDirectory(string first, string second)
        {
            var left = FinalDirectory(first); var right = FinalDirectory(second); return left != null && right != null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
        private static string FinalDirectory(string path)
        {
            using (var handle = CreateFile(Path.GetFullPath(path), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {
                if (handle.IsInvalid) return null; var buffer = new StringBuilder(4096); var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                return length > 0 && length < buffer.Capacity ? buffer.ToString().TrimEnd('\\') : null;
            }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);
        internal static string Create(string id)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("聊天标识无效。");
            return Scheme + "://chat/" + id;
        }
        internal static string Parse(string value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Scheme || uri.Host != "chat" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !Guid.TryParseExact(uri.AbsolutePath.Trim('/'), "N", out var id)) throw new ArgumentException("聊天链接无效。");
            return id.ToString("N");
        }
    }

    internal sealed class ConversationLinkRouter : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 800 };
        private readonly IApplication application;
        private bool processing, closed;
        internal ConversationLinkRouter(IApplication application) { this.application = application; timer.Tick += async (_, e) => await ReadPending(); timer.Start(); }
        private async Task ReadPending()
        {
            if (processing || closed || !Directory.Exists(ConversationLinks.Folder) || AgentDock.Current?.CanNavigate == false) return;
            processing = true; string claimed = null, pending = null;
            try {
                foreach (var file in Directory.EnumerateFiles(ConversationLinks.Folder, "*.json").OrderBy(File.GetCreationTimeUtc)) {
                    pending = file;
                    var request = JObject.Parse(File.ReadAllText(file)); var target = (int?)request["targetPid"];
                    if (target.HasValue && target.Value != Process.GetCurrentProcess().Id) continue;
                    var id = ConversationLinks.Parse((string)request["uri"]);
                    claimed = file + ".processing"; try { File.Move(file, claimed); } catch (IOException) { claimed = null; continue; }
                    var dock = ((IDockableWindowManager)application).GetDockableWindow(new UIDClass { Value = "GisAgent_ArcMap_Chat" }); dock.Show(true);
                    if (AgentDock.Current == null) throw new InvalidOperationException("聊天面板未能打开。");
                    await AgentDock.Current.OpenSavedConversation(id); File.Delete(claimed); claimed = null; break;
                }
            } catch (Exception failure) {
                var failed = claimed ?? pending; if (failed != null && File.Exists(failed)) try { File.Move(failed, failed + ".failed"); } catch (Exception cleanup) { Debug.WriteLine(cleanup); timer.Stop(); }
                if (!closed) MessageBox.Show(failure.Message, "Monster Hero GIS Agent 聊天链接", MessageBoxButtons.OK, MessageBoxIcon.Information);
            } finally { processing = false; }
        }
        public void Dispose() { closed = true; timer.Dispose(); }
    }
}
