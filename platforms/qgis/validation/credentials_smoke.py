"""Exercise synthetic credentials in a dedicated PyQGIS profile."""

import os
import sys
from pathlib import Path

from qgis.PyQt.QtCore import QSettings
from qgis.core import QgsApplication

profile = Path(os.environ["GIS_QGIS_SMOKE_ROOT"]).resolve()
profile.mkdir(parents=True)
os.environ["QGIS_AUTH_DB_DIR_PATH"] = str(profile)
os.environ["QGIS_CUSTOM_CONFIG_PATH"] = str(profile)
app = QgsApplication([], False)
QSettings.setDefaultFormat(QSettings.IniFormat)
QSettings.setPath(QSettings.IniFormat, QSettings.UserScope, str(profile))
app.initQgis()
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from gis_agent_qgis.settings import ModelSettings

manager = QgsApplication.authManager()
assert manager.setMasterPassword("isolated-test-only", True)
settings = ModelSettings()
assert Path(settings.settings.fileName()).resolve().is_relative_to(profile), settings.settings.fileName()
values = {"provider": "ollama", "modelId": "qwen3:4b", "baseUrl": "http://localhost:38146/v1",
          "api": "openai-completions", "keyEnvironment": "", "node": "", "entry": ""}
settings.save(values, "synthetic-test-key", True, False)
assert ModelSettings().model()["apiKey"] == "synthetic-test-key"
assert "synthetic-test-key" not in Path(settings.settings.fileName()).read_text(encoding="utf-8")
settings.save({**values, "baseUrl": "http://localhost:38147/v1"}, "", False, False)
assert ModelSettings().model()["apiKey"] == ""
print("PASS: isolated QGIS auth store, no plaintext Qt setting, key cleared on service change", flush=True)
