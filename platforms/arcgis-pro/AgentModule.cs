using System.Windows;
using System.Windows.Threading;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;

namespace GISAgent.Pro;

internal sealed class AgentModule : Module
{
    private const string TabId = "GISAgent_Pro_Tab";
    private const string PaneId = "GISAgent_Pro_Chat";
    private DispatcherTimer? tabObserver;
    private bool wasSelected;

    protected override bool Initialize()
    {
        // Pro exposes ActiveTab as a read-only property. Observe its transition after the window has loaded.
        tabObserver = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        tabObserver.Tick += SynchronizeTab;
        tabObserver.Start();
        return true;
    }

    private void SynchronizeTab(object? sender, EventArgs args)
    {
        if (FrameworkApplication.Current.MainWindow is not { IsLoaded: true, IsVisible: true }) return;
        var selected = FrameworkApplication.ActiveTab == TabId;
        if (selected == wasSelected) return;
        wasSelected = selected;
        if (selected) FrameworkApplication.DockPaneManager.Find(PaneId)?.Activate();
    }

    protected override void Uninitialize()
    {
        if (tabObserver != null)
        {
            tabObserver.Stop();
            tabObserver.Tick -= SynchronizeTab;
        }
        if (FrameworkApplication.DockPaneManager.IsDockPaneCreated(PaneId) &&
            FrameworkApplication.DockPaneManager.Find(PaneId) is ChatPane pane)
            pane.CloseRuntime();
    }
}
