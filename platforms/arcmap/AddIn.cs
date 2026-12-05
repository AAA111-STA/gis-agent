using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ESRI.ArcGIS.ArcMapUI;
using ESRI.ArcGIS.Framework;
using ESRI.ArcGIS.esriSystem;

namespace GisAgent.ArcMap
{
    public sealed class AgentMenuExtension : ESRI.ArcGIS.Desktop.AddIns.Extension
    {
        private const string MenuId = "GisAgent_ArcMap_Menu";
        private const string SendLayerCommandId = "GisAgent_ArcMap_SendLayer";
        private static readonly string[] LayerContextMenuGuids =
        {
            "{BF643199-9062-11D2-AE71-080009EC732A}", // esriArcMapUI.FeatureLayerContextMenu
            "{A34B58B0-7E60-11D2-AACE-00C04FA375FB}", // esriArcMapUI.RasterLayerContextMenu
            "{3ED585D1-0F8A-11D2-94B1-080009EEBECB}", // esriArcMapUI.LayerContextMenu
            "{863A0D98-73DC-4331-8658-ED0E22247E36}", // esriArcMapUI.GroupLayerContextMenu
        };
        private IApplication application;
        private IDocumentEvents_Event documentEvents;
        private ICommandItem insertedMenu;
        private readonly System.Collections.Generic.List<ICommandItem> contextMenuItems = new System.Collections.Generic.List<ICommandItem>();
        private Timer initialization;
        private ConversationLinkRouter links;

        protected override void OnStartup()
        {
            initialization = new Timer { Interval = 350 };
            initialization.Tick += InitializeMenu;
            initialization.Start();
        }

        private void InitializeMenu(object sender, EventArgs args)
        {
            try
            {
                application = application ?? ArcMapApplication.Resolve(null);
                if (application is IApplicationStatus appStatus && !appStatus.Initialized) return;
                if (!InstallMenu()) return;
                initialization.Stop();
                try
                {
                    var dock = (application as IDockableWindowManager)?.GetDockableWindow(new UIDClass { Value = "GisAgent_ArcMap_Chat" });
                    dock?.Show(true);
                }
                catch (COMException error) { Debug.WriteLine(error); }
                links = new ConversationLinkRouter(application);
                documentEvents = application.Document as IDocumentEvents_Event;
                if (documentEvents != null)
                {
                    documentEvents.NewDocument += OnDocumentChanged;
                    documentEvents.OpenDocument += OnDocumentChanged;
                }
#if GIS_AGENT_NATIVE_SMOKE
                NativeSmoke.Start(application);
#endif
            }
            catch (COMException error) { Debug.WriteLine(error); }
        }

        private void OnDocumentChanged()
        {
            try { InstallMenu(); }
            catch (COMException error) { Debug.WriteLine(error); }
        }

        private bool InstallMenu()
        {
            var id = new UIDClass { Value = MenuId };
            var mainId = new UIDClass { Value = "{1E739F59-E45F-11D1-9496-080009EEBECB}" };
            var bar = application.Document?.CommandBars?.Find(mainId, false, false) as ICommandBar;
            if (bar == null) return false;
            if (bar.Find(id, false) == null)
            {
                object slot = Type.Missing;
                insertedMenu = bar.Add(id, ref slot);
                ((ICommandItem)bar).Refresh();
                if (insertedMenu == null) return false;
            }
            AttachLayerContextMenus();
            return true;
        }

        private void AttachLayerContextMenus()
        {
            var bars = application?.Document?.CommandBars;
            if (bars == null) return;
            var cmdUid = new UIDClass { Value = SendLayerCommandId };
            foreach (var guid in LayerContextMenuGuids)
            {
                try
                {
                    var menu = bars.Find(new UIDClass { Value = guid }, false, false) as ICommandBar;
                    if (menu == null || menu.Find(cmdUid, false) != null) continue;
                    object slot = Type.Missing;
                    var item = menu.Add(cmdUid, ref slot);
                    if (item != null)
                    {
                        item.Group = true;
                        contextMenuItems.Add(item);
                        ((ICommandItem)menu).Refresh();
                    }
                }
                catch (COMException error) { Debug.WriteLine(error); }
            }
        }

        protected override void OnShutdown()
        {
            initialization?.Dispose();
            links?.Dispose();
            try
            {
                if (documentEvents != null)
                {
                    documentEvents.NewDocument -= OnDocumentChanged;
                    documentEvents.OpenDocument -= OnDocumentChanged;
                }
                foreach (var item in contextMenuItems)
                {
                    try
                    {
                        var bar = item.Parent as ICommandItem;
                        item.Delete();
                        bar?.Refresh();
                    }
                    catch (COMException) { }
                }
                contextMenuItems.Clear();
                if (insertedMenu != null)
                {
                    var bar = insertedMenu.Parent as ICommandItem;
                    insertedMenu.Delete();
                    bar?.Refresh();
                }
            }
            catch (COMException error) { Debug.WriteLine(error); }
        }
    }

    public sealed class OpenAgentButton : ESRI.ArcGIS.Desktop.AddIns.Button
    {
        protected override void OnClick()
        {
            try
            {
                var app = ArcMapApplication.Resolve(Hook);
                var dock = ((IDockableWindowManager)app).GetDockableWindow(
                    new UIDClass { Value = "GisAgent_ArcMap_Chat" });
                dock.Show(true);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, ProductBrand.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    public sealed class SendLayerToAgentButton : ESRI.ArcGIS.Desktop.AddIns.Button
    {
        protected override void OnClick()
        {
            try
            {
                var app = ArcMapApplication.Resolve(Hook);
                var dock = ((IDockableWindowManager)app).GetDockableWindow(
                    new UIDClass { Value = "GisAgent_ArcMap_Chat" });
                dock.Show(true);
                AgentDock.Current?.ImportCurrentMapLayerOrSelection(true);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, ProductBrand.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    public sealed class AgentDock : ESRI.ArcGIS.Desktop.AddIns.DockableWindow
    {
        private AgentPanel panel;
        internal static AgentPanel Current { get; private set; }

        protected override IntPtr OnCreateChild()
        {
            panel = new AgentPanel(ArcMapApplication.Resolve(Hook));
            Current = panel;
#if GIS_AGENT_NATIVE_SMOKE
            NativeSmoke.Panel = panel;
#endif
            return panel.Handle;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (Current == panel) Current = null; panel?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal static class ArcMapApplication
    {
        internal static IApplication Resolve(object hook)
        {
            return hook as IApplication ??
                (IApplication)Activator.CreateInstance(Type.GetTypeFromProgID("esriFramework.AppRef", true));
        }
    }
}
