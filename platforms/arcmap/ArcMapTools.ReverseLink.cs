using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ESRI.ArcGIS.ArcMapUI;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Geodatabase;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        private Timer mapMonitorTimer;
        private IDocumentEvents_Event monitorDocEvents;
        private IActiveViewEvents_Event monitorViewEvents;
        private string lastMapSignature;
        private bool selectionEventDirty;

        internal event Action<JObject> MapSelectionChanged;

        internal void StartMapMonitor()
        {
            if (application == null || mapMonitorTimer != null) return;
            AttachMonitorEvents();
            mapMonitorTimer = new Timer { Interval = 650 };
            mapMonitorTimer.Tick += (_, __) => PollMapSelection();
            mapMonitorTimer.Start();
            PollMapSelection();
        }

        internal void StopMapMonitor()
        {
            if (mapMonitorTimer != null)
            {
                try { mapMonitorTimer.Stop(); mapMonitorTimer.Dispose(); } catch { }
                mapMonitorTimer = null;
            }
            DetachMonitorEvents();
        }

        private void AttachMonitorEvents()
        {
            DetachMonitorEvents();
            try
            {
                monitorDocEvents = application?.Document as IDocumentEvents_Event;
                if (monitorDocEvents != null)
                {
                    monitorDocEvents.ActiveViewChanged += OnMonitorActiveViewChanged;
                    monitorDocEvents.NewDocument += OnMonitorActiveViewChanged;
                    monitorDocEvents.OpenDocument += OnMonitorActiveViewChanged;
                    monitorDocEvents.MapsChanged += OnMonitorActiveViewChanged;
                }
            }
            catch { }
            AttachViewEvents();
        }

        private void AttachViewEvents()
        {
            try
            {
                if (monitorViewEvents != null)
                {
                    monitorViewEvents.SelectionChanged -= OnMonitorSelectionDirty;
                    monitorViewEvents.ContentsChanged -= OnMonitorSelectionDirty;
                    monitorViewEvents.ItemAdded -= OnMonitorItemChanged;
                    monitorViewEvents.ItemDeleted -= OnMonitorItemChanged;
                    monitorViewEvents = null;
                }
                monitorViewEvents = Document?.FocusMap as IActiveViewEvents_Event;
                if (monitorViewEvents != null)
                {
                    monitorViewEvents.SelectionChanged += OnMonitorSelectionDirty;
                    monitorViewEvents.ContentsChanged += OnMonitorSelectionDirty;
                    monitorViewEvents.ItemAdded += OnMonitorItemChanged;
                    monitorViewEvents.ItemDeleted += OnMonitorItemChanged;
                }
            }
            catch { }
        }

        private void DetachMonitorEvents()
        {
            try
            {
                if (monitorViewEvents != null)
                {
                    monitorViewEvents.SelectionChanged -= OnMonitorSelectionDirty;
                    monitorViewEvents.ContentsChanged -= OnMonitorSelectionDirty;
                    monitorViewEvents.ItemAdded -= OnMonitorItemChanged;
                    monitorViewEvents.ItemDeleted -= OnMonitorItemChanged;
                    monitorViewEvents = null;
                }
            }
            catch { }
            try
            {
                if (monitorDocEvents != null)
                {
                    monitorDocEvents.ActiveViewChanged -= OnMonitorActiveViewChanged;
                    monitorDocEvents.NewDocument -= OnMonitorActiveViewChanged;
                    monitorDocEvents.OpenDocument -= OnMonitorActiveViewChanged;
                    monitorDocEvents.MapsChanged -= OnMonitorActiveViewChanged;
                    monitorDocEvents = null;
                }
            }
            catch { }
        }

        private void OnMonitorActiveViewChanged()
        {
            selectionEventDirty = true;
            AttachViewEvents();
            PollMapSelection();
        }

        private void OnMonitorItemChanged(object item)
        {
            selectionEventDirty = true;
            PollMapSelection();
        }

        private void OnMonitorSelectionDirty()
        {
            selectionEventDirty = true;
            PollMapSelection();
        }

        private void PollMapSelection()
        {
            try
            {
                var doc = application?.Document as IMxDocument;
                if (doc == null) return;
                var snap = LiveMapContextSnapshot();
                var sig = (string)snap?["signature"] ?? "";
                if (!selectionEventDirty && string.Equals(sig, lastMapSignature, StringComparison.Ordinal)) return;
                selectionEventDirty = false;
                if (string.Equals(sig, lastMapSignature, StringComparison.Ordinal)) return;
                lastMapSignature = sig;
                MapSelectionChanged?.Invoke(snap);
            }
            catch { }
        }

        internal JObject LiveMapContextSnapshot()
        {
            var doc = application?.Document as IMxDocument;
            var map = doc?.FocusMap;
            if (doc == null || map == null) return new JObject { ["hasLayer"] = false, ["signature"] = "empty" };

            var selected = doc.SelectedLayer;
            var mapSelCount = map.SelectionCount;

            // If user selected features on canvas without selecting a TOC layer, resolve the selected layer automatically.
            if (selected == null && mapSelCount > 0)
            {
                foreach (var flCandidate in EnumerateLayers().OfType<IFeatureLayer>())
                {
                    var cnt = (flCandidate as IFeatureSelection)?.SelectionSet?.Count ?? 0;
                    if (cnt > 0) { selected = flCandidate; break; }
                }
            }
            else if (selected != null && ((selected as IFeatureSelection)?.SelectionSet?.Count ?? 0) == 0 && mapSelCount > 0)
            {
                foreach (var flCandidate in EnumerateLayers().OfType<IFeatureLayer>())
                {
                    var cnt = (flCandidate as IFeatureSelection)?.SelectionSet?.Count ?? 0;
                    if (cnt > 0) { selected = flCandidate; break; }
                }
            }

            if (selected == null)
            {
                return new JObject
                {
                    ["hasLayer"] = false,
                    ["mapSelectionCount"] = mapSelCount,
                    ["layerCount"] = map.LayerCount,
                    ["signature"] = "nolayer:" + map.LayerCount + ":" + mapSelCount,
                };
            }

            var fl = selected as IFeatureLayer;
            var rl = selected as IRasterLayer;
            string source = null;
            try
            {
                if (rl != null) source = rl.FilePath;
                else if (fl?.FeatureClass is IDataset ds) source = (string)DatasetInfo(ds)["source"];
            }
            catch { }

            var selSet = (selected as IFeatureSelection)?.SelectionSet;
            var selCount = selSet?.Count ?? 0;
            var oids = selSet != null && selCount > 0 ? SelectionIds(selSet, 50).Values<int>().ToList() : new List<int>();
            var geomType = "";
            string oidField = "FID";
            try
            {
                if (fl?.FeatureClass != null)
                {
                    geomType = fl.FeatureClass.ShapeType.ToString().Replace("esriGeometry", "");
                    oidField = fl.FeatureClass.OIDFieldName;
                }
            }
            catch { }

            var sig = (selected.Name ?? "") + "|" + (source ?? "") + "|" + selCount + "|" + string.Join(",", oids.Take(12));
            return new JObject
            {
                ["hasLayer"] = true,
                ["layerName"] = selected.Name ?? "",
                ["layerType"] = rl != null ? "raster" : fl != null ? "vector" : "other",
                ["geometryType"] = geomType,
                ["source"] = source,
                ["oidField"] = oidField,
                ["selectionCount"] = selCount,
                ["selectionOids"] = new JArray(oids),
                ["mapSelectionCount"] = mapSelCount,
                ["signature"] = sig,
            };
        }
    }
}
