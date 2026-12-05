import json
import os
from pathlib import Path
from urllib.parse import urlsplit

from qgis.PyQt.QtCore import QIODevice, QSaveFile, QSettings
from qgis.core import QgsApplication, QgsAuthMethodConfig


PREFIX = "gis-agent-qgis"
DEFAULT_API = "openai-completions"
MODEL_APIS = (DEFAULT_API, "openai-responses", "anthropic-messages", "google-generative-ai")


class ModelSettings:
    def __init__(self):
        settings_file = Path(QgsApplication.qgisSettingsDirPath()) / PREFIX / "settings.ini"
        self.settings = QSettings(str(settings_file), QSettings.IniFormat)
        self.session_key = None

    def read(self):
        defaults = {
            "provider": "", "modelId": "", "baseUrl": "", "api": DEFAULT_API,
            "keyEnvironment": "", "authId": "", "node": "", "entry": "",
        }
        return {name: self.settings.value(f"{PREFIX}/{name}", value, type=str)
                for name, value in defaults.items()}

    def save(self, values, key, remember, forget):
        previous = self.read()
        old_auth_id = previous["authId"]
        endpoint_changed = any(values[name] != previous[name] for name in ("provider", "baseUrl"))
        forget = forget or endpoint_changed
        manager = QgsApplication.authManager()
        if forget and old_auth_id:
            if not manager.removeAuthenticationConfig(old_auth_id):
                raise ValueError("无法从 QGIS 身份验证存储移除密钥。")
            old_auth_id = ""
        if key and remember:
            config = QgsAuthMethodConfig()
            config.setName("GIS Agent API key")
            config.setMethod("Basic")
            config.setConfig("username", "GIS Agent")
            config.setConfig("password", key)
            if old_auth_id:
                config.setId(old_auth_id)
            ok, stored = manager.storeAuthenticationConfig(config, bool(old_auth_id))
            if not ok:
                raise ValueError("无法保存密钥。请解锁 QGIS 身份验证存储，或仅在本次会话使用。")
            old_auth_id = stored.id()
        if key or forget:
            self.session_key = key or None
        for name, value in {**values, "authId": old_auth_id}.items():
            self.settings.setValue(f"{PREFIX}/{name}", value)
        self.settings.sync()
        if self.settings.status() != QSettings.NoError:
            raise ValueError("无法写入当前 QGIS 用户配置中的模型设置。")

    def model(self):
        settings = self.read()
        model = {name: settings[name] for name in ("provider", "modelId", "baseUrl", "api")}
        if any(not value for value in model.values()):
            raise ValueError("请填写模型提供商、模型 ID、服务地址和 API 类型。")
        url = urlsplit(model["baseUrl"])
        if (url.scheme not in ("http", "https") or not url.hostname or url.username
                or url.password or url.query or url.fragment):
            raise ValueError("请输入有效的 HTTP 或 HTTPS 服务地址。")
        env_name = settings["keyEnvironment"]
        key = os.environ.get(env_name) if env_name else None
        if key is None:
            key = self.session_key
        if key is None and settings["authId"]:
            ok, credentials = QgsApplication.authManager().loadAuthenticationConfig(
                settings["authId"], QgsAuthMethodConfig(), True
            )
            if not ok:
                raise ValueError("无法读取已保存的 API 密钥。请解锁 QGIS 身份验证存储。")
            key = credentials.config("password")
        return {**model, "apiKey": key or ""}


class History:
    def __init__(self):
        self.directory = Path(QgsApplication.qgisSettingsDirPath()) / PREFIX / "history"

    def save(self, task):
        self.directory.mkdir(parents=True, exist_ok=True)
        target = QSaveFile(str(self.directory / f"{task['id']}.json"))
        data = json.dumps(task, ensure_ascii=False, indent=2).encode("utf-8")
        if not target.open(QIODevice.WriteOnly) or target.write(data) != len(data) or not target.commit():
            raise OSError(target.errorString())

    def read_all(self):
        tasks = []
        for path in self.directory.glob("*.json"):
            try:
                task = json.loads(path.read_text(encoding="utf-8"))
                if isinstance(task, dict) and task.get("id") == path.stem and isinstance(task.get("messages"), list):
                    tasks.append(task)
            except (OSError, ValueError):
                continue
        return sorted(tasks, reverse=True, key=lambda task: task.get("updated", ""))
