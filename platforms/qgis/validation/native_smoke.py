"""Run with QGIS Desktop --code in a disposable profile."""

import json
import os
import sys
import time
import traceback
from pathlib import Path

import qgis.utils
from osgeo import gdal, ogr, osr
from qgis.PyQt.QtCore import QPoint, QRect, QT_VERSION_STR, Qt, QTimer
from qgis.PyQt.QtGui import QFontInfo
from qgis.PyQt.QtTest import QTest
from qgis.PyQt.QtWidgets import QApplication, QToolButton
from qgis.core import Qgis, QgsApplication, QgsProject, QgsRasterLayer, QgsVectorLayer


ROOT = Path(os.environ["GIS_QGIS_SMOKE_ROOT"])
REPORT = ROOT / "report.json"
PLUGIN = "gis_agent_qgis"
notes = {}


def wait_until(condition, seconds=45):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        QApplication.processEvents()
        if condition():
            return
        QTest.qWait(30)
    raise AssertionError("Timed out while waiting for QGIS or Pi Agent")


def fixtures():
    dataset = gdal.GetDriverByName("GTiff").Create(str(ROOT / "source.tif"), 12, 12, 1, gdal.GDT_Byte)
    dataset.SetGeoTransform((104.9, 0.01, 0, 30.1, 0, -0.01))
    crs = osr.SpatialReference()
    crs.ImportFromEPSG(4326)
    dataset.SetProjection(crs.ExportToWkt())
    dataset.GetRasterBand(1).Fill(19)
    dataset = None
    for format_name, filename in (("GPKG", "sample.gpkg"), ("OpenFileGDB", "sample.gdb")):
        dataset = ogr.GetDriverByName(format_name).CreateDataSource(str(ROOT / filename))
        layer = dataset.CreateLayer("points", srs=crs, geom_type=ogr.wkbPoint)
        layer.CreateField(ogr.FieldDefn("station", ogr.OFTString))
        feature = ogr.Feature(layer.GetLayerDefn())
        feature.SetField("station", "A")
        geometry = ogr.Geometry(ogr.wkbPoint)
        geometry.AddPoint_2D(105.0, 30.0)
        feature.SetGeometry(geometry)
        assert layer.CreateFeature(feature) == 0
        feature = geometry = layer = dataset = None
    raster = QgsRasterLayer(str(ROOT / "source.tif"), "样例栅格", "gdal")
    vector = QgsVectorLayer(str(ROOT / "sample.gpkg") + "|layername=points", "样例点", "ogr")
    assert raster.isValid() and vector.isValid()
    return raster, vector


def inspect_layout(dock, label):
    buttons = [button for button in dock.widget().findChildren(QToolButton) if button.isVisible()]
    buttons.append(dock.send)
    controls = [dock.input, *buttons]
    if dock.transcript.isVisible():
        controls.append(dock.transcript)
    else:
        controls.append(dock.title)
    if dock.context.isVisible():
        controls.append(dock.context)
    bounds = []
    for control in controls:
        rectangle = QRect(control.mapTo(dock, QPoint()), control.size())
        assert dock.rect().contains(rectangle), (label, control.objectName(), rectangle, dock.rect())
        for previous in bounds:
            assert not previous.intersects(rectangle), (label, previous, rectangle)
        bounds.append(rectangle)
    for button in buttons:
        if button.isVisible():
            assert button.width() >= button.fontMetrics().horizontalAdvance(button.text()) + 5, (label, button.text())
    assert Path(ROOT).name not in dock.context.summary
    if dock.context.isVisible():
        assert str(ROOT) in dock.context.toolTip(), dock.context.toolTip()
    if dock.transcript.isVisible():
        assert dock.transcript.geometry().bottom() < dock.composer.geometry().top()
    else:
        center = dock.composer.mapTo(dock, dock.composer.rect().center()).y()
        assert abs(center - dock.height() / 2) < dock.height() * 0.18
    input_font = QFontInfo(dock.input.font())
    chat_font = QFontInfo(dock.transcript.document().defaultFont())
    assert not input_font.fixedPitch() and not chat_font.fixedPitch()
    surface = dock.widget().grab().toImage()
    notes.setdefault("layout", {})[label] = {
        "size": [dock.width(), dock.height()],
        "devicePixelRatio": dock.devicePixelRatioF(),
        "inputFont": input_font.family(),
        "chatFont": chat_font.family(),
        "surface": surface.pixelColor(5, surface.height() // 2).name(),
    }


def run_native():
    from pyplugin_installer import instance

    iface = qgis.utils.iface
    if not os.environ.get("GIS_QGIS_SMOKE_STANDALONE"):
        from processing.core.Processing import Processing

        if not QgsApplication.processingRegistry().providerById("gdal"):
            Processing.initialize()
        plugin_installer = instance()
        plugin_installer.installFromZipFile(os.environ["GIS_QGIS_SMOKE_ZIP"])
    assert qgis.utils.isPluginLoaded(PLUGIN), qgis.utils.available_plugins
    plugin = qgis.utils.plugins[PLUGIN]
    assert "profiles" in str(Path(sys.modules[PLUGIN].__file__)), sys.modules[PLUGIN].__file__
    top_level = iface.mainWindow().menuBar().actions()
    assert plugin.menu.menuAction() in top_level
    assert plugin.action in plugin.menu.actions()
    notes["menu"] = [action.text() for action in top_level]
    raster, vector = fixtures()
    project = QgsProject.instance()
    project.setFileName(str(ROOT / "fixture.qgz"))
    project.setTitle("样例科研工程")
    project.addMapLayers([raster, vector])
    iface.setActiveLayer(raster)
    plugin.tools.set_research_root(str(ROOT))
    assert project.write()
    plugin.attach([str(ROOT / "sample.gdb")])
    context = plugin.context()["project"]
    assert context["activeLayerId"] == raster.id(), context
    assert context["researchRoot"] == str(ROOT)
    assert {record["format"] for record in context["geodatabases"]} == {"gpkg", "gdb"}
    listing = plugin.tools.list_data()
    assert {"gpkg", "gdb", "tif"} <= {item["format"] for item in listing["items"]}, listing
    for filename in ("sample.gpkg", "sample.gdb"):
        inspection = plugin.tools.inspect_database(str(ROOT / filename))
        assert any(item["name"] == "points" and item["crs"] == "EPSG:4326"
                   for item in inspection["items"]), inspection
    notes["context"] = {"activeRasterCrs": raster.crs().authid(), "databases": context["geodatabases"]}
    notes["native"] = {"qgis": Qgis.QGIS_VERSION, "qt": QT_VERSION_STR, "python": sys.version.split()[0]}
    notes["package"] = sys.modules[PLUGIN].__file__

    plugin.action.trigger()
    iface.mainWindow().resize(1120, 820)
    iface.mainWindow().resizeDocks([plugin.dock], [315], Qt.Horizontal)
    wait_until(lambda: plugin.dock.isVisible() and plugin.dock.input.isVisible(), 10)
    assert iface.mainWindow().dockWidgetArea(plugin.dock) == Qt.RightDockWidgetArea
    assert plugin.dock.height() > plugin.dock.width() * 1.5, plugin.dock.size()
    assert plugin.dock.stack.currentWidget() is plugin.dock.welcome
    notes["dockSize"] = [plugin.dock.width(), plugin.dock.height()]
    assert qgis.utils.pluginMetadata(PLUGIN, "version") == "0.1.1"
    notes["version"] = "0.1.1"
    QTest.qWait(100)
    inspect_layout(plugin.dock, "lightStart")
    assert plugin.dock.grab().save(str(ROOT / "qgis-light-start.png"))
    iface.mainWindow().resizeDocks([plugin.dock], [260], Qt.Horizontal)
    QTest.qWait(120)
    inspect_layout(plugin.dock, "lightStartNarrow")
    QTest.mouseClick(plugin.dock.presets[0], Qt.LeftButton)
    assert "UTM 48N" in plugin.dock.input.toPlainText()
    plugin.dock.input.clear()
    iface.mainWindow().resizeDocks([plugin.dock], [315], Qt.Horizontal)
    QTest.qWait(100)
    unsafe_markup = '<img src="https://invalid.example/sample.png"><b>literal</b>'
    plugin.dock.render_transcript([{"role": "assistant", "text": unsafe_markup + "\n\n**强调**"}])
    assert unsafe_markup in plugin.dock.transcript.toPlainText()
    assert "**强调**" not in plugin.dock.transcript.toPlainText()
    plugin.dock.render_transcript([])
    notes["rendering"] = "Escaped HTML, Markdown emphasis and working preset"
    assert plugin.dock.welcome_layout.indexOf(plugin.dock.composer) >= 0

    def execute(algorithm, parameters, error_expected=False):
        replies = []
        plugin.tools.dispatch(algorithm, "qgis_run_algorithm", {
            "algorithm": algorithm, "parameters": parameters,
        }, lambda result, is_error: replies.append((result, is_error)))
        wait_until(lambda: bool(replies))
        result, failed = replies[0]
        assert failed == error_expected, result
        return result

    assert plugin.tools.find_algorithms("warpreproject")["items"][0]["id"] == "gdal:warpreproject"
    description = plugin.tools.describe_algorithm("gdal:warpreproject")
    assert {"INPUT", "TARGET_CRS", "OUTPUT"} <= {item["name"] for item in description["parameters"]}
    output_path = ROOT / "utm48.tif"
    warped = execute("gdal:warpreproject", {
        "INPUT": raster.id(), "TARGET_CRS": "EPSG:32648", "OUTPUT": str(output_path),
    })["outputs"]["OUTPUT"]
    assert warped["crs"] == "EPSG:32648" and output_path.is_file(), warped
    reread = gdal.Open(str(output_path))
    assert reread.GetSpatialRef().GetAuthorityCode(None) == "32648"
    assert reread.RasterCount == 1 and reread.GetRasterBand(1).Checksum() > 0
    reread = None
    assert "已存在" in execute("gdal:warpreproject", {
        "INPUT": raster.id(), "TARGET_CRS": "EPSG:32648", "OUTPUT": str(output_path),
    }, error_expected=True)["error"]

    reprojected = execute("native:reprojectlayer", {
        "INPUT": vector.id(), "TARGET_CRS": "EPSG:32648", "OUTPUT": "TEMPORARY_OUTPUT",
    })["outputs"]["OUTPUT"]
    buffered = execute("native:buffer", {
        "INPUT": reprojected["id"], "DISTANCE": 100, "OUTPUT": "TEMPORARY_OUTPUT",
    })["outputs"]["OUTPUT"]
    result_layer = project.mapLayer(buffered["id"])
    assert result_layer.featureCount() == 1
    assert round(next(result_layer.getFeatures()).geometry().area()) >= 30000
    assert reprojected["crs"] == buffered["crs"] == "EPSG:32648"
    notes["nativeProcessing"] = {"raster": warped, "buffer": buffered, "featureCount": 1}

    settings = {name: value for name, value in plugin.settings.read().items() if name != "authId"}
    settings.update(
        provider="ollama", modelId="qwen3:4b", baseUrl=os.environ["GIS_QGIS_SMOKE_MODEL_URL"],
        entry=os.environ.get("GIS_AGENT_RUNTIME_ENTRY", ""),
    )
    plugin.settings.save(settings, "", False, False)
    plugin.dock.update_model(settings["modelId"])
    iface.setActiveLayer(raster)
    assert plugin.tools.snapshot(limit=1)["activeLayer"]["crs"] == "EPSG:4326"
    plugin.bridge.received.connect(
        lambda message: notes.update(runtime=message) if message.get("event") == "ready" else None
    )
    plugin.dock.input.setPlainText(
        "当前工程叫什么？活动图层采用哪个坐标系？\n\n"
        '请调用 qgis_get_project（{"limit":1}）后再用中文回答。 /no_think'
    )
    QTest.mouseClick(plugin.dock.send, Qt.LeftButton)
    assert plugin.busy, plugin.dock.status.text()
    assert plugin.dock.stack.currentWidget() is plugin.dock.chat
    assert plugin.dock.chat_layout.indexOf(plugin.dock.composer) > plugin.dock.chat_layout.indexOf(plugin.dock.transcript)
    wait_until(lambda: not plugin.busy, 160)
    model_messages = plugin.task["messages"]
    notes["modelMessages"] = model_messages
    assert plugin.dock.status.text() == "已完成", model_messages
    assert any(item["role"] == "assistant" and "EPSG:4326" in item["text"]
               and "样例科研工程" in item["text"] for item in model_messages), model_messages
    assert any(item["role"] == "tool" and "完成 · qgis_get_project" in item["text"] for item in model_messages), model_messages
    assert plugin.history.read_all()[0]["messages"] == model_messages
    assert plugin.dock.transcript.toPlainText().count("QGIS 工具") == 1
    inspect_layout(plugin.dock, "lightChat")
    assert plugin.dock.grab().save(str(ROOT / "qgis-light-chat.png"))
    iface.mainWindow().resizeDocks([plugin.dock], [260], Qt.Horizontal)
    QTest.qWait(120)
    inspect_layout(plugin.dock, "lightChatNarrow")
    iface.mainWindow().resizeDocks([plugin.dock], [315], Qt.Horizontal)
    QTest.qWait(100)

    QgsApplication.setUITheme("Night Mapping")
    QTest.qWait(300)
    inspect_layout(plugin.dock, "nightChat")
    assert plugin.dock.grab().save(str(ROOT / "qgis-night-chat.png"))
    iface.mainWindow().resizeDocks([plugin.dock], [260], Qt.Horizontal)
    QTest.qWait(120)
    inspect_layout(plugin.dock, "nightChatNarrow")
    iface.mainWindow().resizeDocks([plugin.dock], [315], Qt.Horizontal)
    QTest.qWait(100)
    plugin.new_task()
    assert plugin.dock.stack.currentWidget() is plugin.dock.welcome
    assert not plugin.task["messages"]
    QTest.qWait(150)
    inspect_layout(plugin.dock, "nightStart")
    assert notes["layout"]["lightStart"]["surface"] != notes["layout"]["nightStart"]["surface"]
    assert plugin.dock.grab().save(str(ROOT / "qgis-night-start.png"))
    iface.mainWindow().resizeDocks([plugin.dock], [260], Qt.Horizontal)
    QTest.qWait(120)
    inspect_layout(plugin.dock, "nightStartNarrow")
    notes["history"] = "Persisted, new task returns to welcome"
    assert qgis.utils.unloadPlugin(PLUGIN)
    assert not qgis.utils.isPluginLoaded(PLUGIN)
    assert not plugin.dock.isVisible()
    assert not any(action.text() == "GIS Agent" for action in iface.mainWindow().menuBar().actions())
    notes["unload"] = "OK"


def main():
    try:
        run_native()
        notes["success"] = True
    except BaseException:
        notes["success"] = False
        notes["error"] = traceback.format_exc()
    finally:
        REPORT.write_text(json.dumps(notes, ensure_ascii=False, indent=2), encoding="utf-8")
        QgsProject.instance().setDirty(False)
        QTimer.singleShot(10, QApplication.instance().quit)


QTimer.singleShot(1000, main)
