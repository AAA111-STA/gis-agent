"""Run the native smoke workflow with PyQGIS if QGIS Desktop cannot reach --code."""

import os
import sys
from pathlib import Path
from zipfile import ZipFile

import qgis.utils
from qgis.PyQt.QtCore import QObject, QSettings, pyqtSignal
from qgis.PyQt.QtGui import QFont, QFontDatabase
from qgis.PyQt.QtWidgets import QMainWindow, QToolBar, QWidget
from qgis.core import QgsApplication, QgsMapLayer

root = Path(os.environ["GIS_QGIS_SMOKE_ROOT"])
root.mkdir(parents=True)
os.environ["QGIS_CUSTOM_CONFIG_PATH"] = str(root)
os.environ["QGIS_AUTH_DB_DIR_PATH"] = str(root)
app = QgsApplication([], True)
QSettings.setDefaultFormat(QSettings.IniFormat)
QSettings.setPath(QSettings.IniFormat, QSettings.UserScope, str(root))
app.initQgis()
profile = Path(QgsApplication.qgisSettingsDirPath()).resolve()
assert profile.is_relative_to(root.resolve()), profile
font_path = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts" / "msyh.ttc"
if app.platformName() == "offscreen" and font_path.is_file():
    family = QFontDatabase.applicationFontFamilies(QFontDatabase.addApplicationFont(str(font_path)))
    if family:
        app.setFont(QFont(family[0], 9))
sys.path.append(str(Path(QgsApplication.prefixPath()) / "python" / "plugins"))
from processing.core.Processing import Processing

Processing.initialize()
plugins = profile / "python" / "plugins"
with ZipFile(os.environ["GIS_QGIS_SMOKE_ZIP"]) as archive:
    archive.extractall(plugins)
sys.path.insert(0, str(plugins))


class NativeTestInterface(QObject):
    currentLayerChanged = pyqtSignal(QgsMapLayer)

    def __init__(self):
        super().__init__()
        self.window = QMainWindow()
        self.window.setWindowTitle("GIS Agent PyQGIS validation")
        self.window.resize(1120, 820)
        self.window.setCentralWidget(QWidget())
        self.toolbar = QToolBar(self.window)
        self.window.addToolBar(self.toolbar)
        self.menu = self.window.menuBar().addMenu("插件")
        self.layer = None

    def mainWindow(self):
        return self.window

    def activeLayer(self):
        return self.layer

    def setActiveLayer(self, layer):
        self.layer = layer
        self.currentLayerChanged.emit(layer)

    def addToolBarIcon(self, action):
        self.toolbar.addAction(action)

    def removeToolBarIcon(self, action):
        self.toolbar.removeAction(action)

    def addPluginToMenu(self, title, action):
        self.menu.addAction(action)

    def removePluginMenu(self, title, action):
        self.menu.removeAction(action)

    def addDockWidget(self, area, dock):
        self.window.addDockWidget(area, dock)

    def removeDockWidget(self, dock):
        self.window.removeDockWidget(dock)


qgis.utils.iface = NativeTestInterface()
qgis.utils.iface.mainWindow().show()
os.environ["GIS_QGIS_SMOKE_STANDALONE"] = "1"
from native_smoke import PLUGIN

qgis.utils.plugin_paths = [str(plugins)]
qgis.utils.updateAvailablePlugins()
assert qgis.utils.loadPlugin(PLUGIN)
assert qgis.utils.startPlugin(PLUGIN)
sys.exit(app.exec_())
