from datetime import datetime, timezone
from pathlib import Path
from uuid import uuid4

from qgis.PyQt.QtCore import Qt, QTimer
from qgis.PyQt.QtWidgets import QAction, QDialog, QFileDialog, QMenu
from qgis.core import Qgis

from .bridge import PiBridge, runtime_paths
from .gis import DB_SUFFIXES, TOOLS, QgisTools, json_value, redact
from .settings import History, ModelSettings
from .ui import AgentDock, ListDialog, SettingsDialog, tool_message


class GisAgentPlugin:
    def __init__(self, iface):
        self.iface = iface
        self.tools = QgisTools(iface)
        self.settings = ModelSettings()
        self.history = History()
        self.dock = None
        self.task = self.empty_task()
        self.attachments = []
        self.pending = {}
        self.request = None
        self.delta = ""
        self.ready = False
        self.busy = False
        self.cancelled = False
        self.run_id = None
        self.resume = False
        self.active = True

    def initGui(self):
        window = self.iface.mainWindow()
        self.menu = QMenu("GIS Agent", window.menuBar())
        self.menu.setObjectName("GisAgentQgisMenu")
        window.menuBar().addMenu(self.menu)
        self.action = QAction("打开聊天面板", self.menu)
        self.action.triggered.connect(self.show_dock)
        self.menu.addAction(self.action)

        self.dock = AgentDock(window)
        self.dock.send_requested.connect(self.submit)
        self.dock.abort_requested.connect(self.abort)
        self.dock.new_requested.connect(self.new_task)
        self.dock.history_requested.connect(self.show_history)
        self.dock.settings_requested.connect(self.show_settings)
        self.dock.project_requested.connect(self.show_project_menu)
        self.dock.data_requested.connect(self.show_data_menu)
        self.dock.preset_requested.connect(self.populate_input)
        self.iface.addDockWidget(Qt.RightDockWidgetArea, self.dock)
        self.dock.hide()
        self.bridge = PiBridge(self.dock)
        self.bridge.received.connect(self.on_message)
        self.bridge.failed.connect(self.transport_error)
        self.bridge.stopped.connect(self.connection_stopped)
        self.handshake = QTimer(self.dock)
        self.handshake.setSingleShot(True)
        self.handshake.timeout.connect(self.handshake_timeout)
        self.redraw = QTimer(self.dock)
        self.redraw.setSingleShot(True)
        self.redraw.timeout.connect(self.render)
        self.iface.currentLayerChanged.connect(self.refresh_context)
        self.tools.project.fileNameChanged.connect(self.refresh_context)
        self.tools.project.layersAdded.connect(self.refresh_context)
        self.tools.project.layersRemoved.connect(self.refresh_context)
        self.tools.project.cleared.connect(self.reset_project)
        self.refresh_context()
        self.dock.update_model(self.settings.read()["modelId"])

    def unload(self):
        self.active = False
        self.iface.currentLayerChanged.disconnect(self.refresh_context)
        self.tools.project.fileNameChanged.disconnect(self.refresh_context)
        self.tools.project.layersAdded.disconnect(self.refresh_context)
        self.tools.project.layersRemoved.disconnect(self.refresh_context)
        self.tools.project.cleared.disconnect(self.reset_project)
        self.tools.close()
        self.bridge.close()
        self.iface.mainWindow().menuBar().removeAction(self.menu.menuAction())
        self.menu.deleteLater()
        self.iface.removeDockWidget(self.dock)
        self.dock.deleteLater()

    def show_dock(self):
        self.dock.show()
        self.dock.raise_()
        window = self.iface.mainWindow()
        if not self.dock.isFloating() and self.dock.width() > 465:
            window.resizeDocks([self.dock], [360], Qt.Horizontal)
        self.dock.input.setFocus()
        self.refresh_context()

    def empty_task(self):
        return {"id": uuid4().hex, "messages": [], "project": self.tools.project.fileName(), "updated": ""}

    def reset_project(self, *_):
        self.reset_task()
        QTimer.singleShot(0, self.refresh_context)

    def reset_task(self, task=None):
        self.request = None
        self.run_id = None
        self.pending.clear()
        self.tools.cancel()
        self.handshake.stop()
        self.bridge.close()
        self.delta = ""
        self.cancelled = False
        self.task = task or self.empty_task()
        self.attachments = list(self.task.get("attachments", []))
        self.resume = bool(task)
        self.set_busy(False)
        self.dock.set_chat(bool(self.task["messages"]))
        self.dock.set_status("")
        self.dock.input.clear()
        self.render()
        self.refresh_context()

    def new_task(self):
        if self.busy or self.tools.jobs:
            self.dock.set_status("请先停止当前任务，等待 QGIS 工具退出。")
            return
        self.reset_task()
        self.dock.input.setFocus()

    def show_history(self):
        if self.busy or self.tools.jobs:
            self.dock.set_status("当前任务结束后可以切换历史任务。")
            return
        entries = []
        current = self.tools.project.fileName()
        for task in self.history.read_all():
            title = next((item["text"] for item in task["messages"] if item.get("role") == "user"), "分析任务")
            project = Path(task.get("project", "")).name or "未保存工程"
            if task.get("project", "") == current:
                entries.append((f"{title[:72]} · {project}\n{task.get('updated', '')[:16].replace('T', ' ')}", task))
        if not entries:
            self.dock.set_status("当前工程暂无任务历史。")
            return
        dialog = ListDialog("当前工程的任务历史", entries, self.dock)
        if dialog.exec_() == QDialog.Accepted and (task := dialog.selection()):
            if task["id"] != self.task["id"]:
                self.reset_task(task)

    def show_settings(self):
        if self.busy:
            self.dock.set_status("当前任务结束后可以更换模型。")
            return
        values = self.settings.read()
        dialog = SettingsDialog(values, bool(values["authId"] or self.settings.session_key), self.dock)
        while dialog.exec_() == QDialog.Accepted:
            try:
                self.settings.save(
                    dialog.values(), dialog.key.text(), dialog.remember.isChecked(), dialog.forget.isChecked()
                )
            except ValueError as error:
                dialog.error.setText(str(error))
                continue
            self.bridge.close()
            self.resume = bool(self.task["messages"])
            self.dock.update_model(self.settings.read()["modelId"])
            self.dock.set_status("")
            break

    def populate_input(self, text):
        self.dock.input.setPlainText(text)
        self.dock.input.setFocus()

    def show_project_menu(self):
        menu = QMenu(self.dock)
        menu.addAction("查看当前工程与图层", self.show_project)
        menu.addAction("关联科研目录…", lambda: self.select_research_root())
        if self.tools.research_root():
            menu.addAction("解除科研目录关联", lambda: self.select_research_root(clear=True))
        menu.exec_(self.dock.project.mapToGlobal(self.dock.project.rect().bottomLeft()))

    def select_research_root(self, clear=False):
        if clear:
            self.tools.set_research_root("")
        else:
            path = QFileDialog.getExistingDirectory(
                self.dock, "关联科研项目目录", self.tools.research_root() or self.tools.project.homePath()
            )
            if not path:
                return
            self.tools.set_research_root(path)
        self.refresh_context()

    def show_project(self):
        summary = self.tools.snapshot(limit=200)
        entries = [(f"活动 · {item['name']}\n{item['crs'] or '未定义坐标系'} · {item['source']}"
                    if item["id"] == summary["activeLayerId"] else
                    f"{item['name']}\n{item['crs'] or '未定义坐标系'} · {item['source']}",
                    item["id"]) for item in summary["layers"]["items"]]
        entries.extend((item["path"], item["path"]) for item in summary["geodatabases"])
        if not entries:
            self.dock.set_status("当前工程暂无可引用图层或项目数据库。")
            return
        dialog = ListDialog("选择图层或项目数据库", entries, self.dock)
        if dialog.exec_() == QDialog.Accepted and dialog.selection():
            self.attach([dialog.selection()])

    def show_data_menu(self):
        menu = QMenu(self.dock)
        menu.addAction("文件 / GeoPackage…", self.select_files)
        menu.addAction("File Geodatabase (.gdb)…", self.select_geodatabase)
        if self.attachments:
            menu.addAction("清除本任务的数据引用", self.clear_attachments)
        menu.exec_(self.dock.add_data.mapToGlobal(self.dock.add_data.rect().bottomLeft()))

    def select_files(self):
        paths, _ = QFileDialog.getOpenFileNames(
            self.dock, "添加数据文件", self.tools.research_root() or self.tools.project.homePath()
        )
        self.attach(paths)

    def select_geodatabase(self):
        path = QFileDialog.getExistingDirectory(
            self.dock, "选择 File Geodatabase", self.tools.research_root() or self.tools.project.homePath()
        )
        if path and Path(path).suffix.lower() != ".gdb":
            self.dock.set_status("请选择扩展名为 .gdb 的目录。")
        elif path:
            self.attach([path])

    def attach(self, references):
        self.attachments = list(dict.fromkeys([*self.attachments, *references]))
        self.refresh_context()

    def clear_attachments(self):
        self.attachments.clear()
        self.refresh_context()

    def refresh_context(self, *_):
        if not self.active or not self.dock:
            return
        project = self.tools.project
        file = project.fileName()
        project_name = project.title() or (Path(file).stem if file else "")
        databases = [item["path"] for item in self.tools.databases()]
        databases.extend(path for path in self.attachments if Path(path).suffix.lower() in DB_SUFFIXES)
        self.dock.update_context(project_name, redact(file) if file else "", self.tools.research_root(),
                                 tuple(dict.fromkeys(databases)), self.attachments)

    def context(self):
        snapshot = self.tools.snapshot(limit=10)
        for layer in [*snapshot["layers"]["items"], snapshot["activeLayer"]]:
            if layer and (fields := layer.get("fields")) and len(fields) > 20:
                layer["fieldCount"] = len(fields)
                layer["fields"] = fields[:20]
        by_path = {item["path"]: item for item in snapshot["geodatabases"]}
        attached = []
        for reference in self.attachments:
            layer = self.tools.project.mapLayer(reference)
            if layer:
                attached.append({"layerId": reference, "name": layer.name()})
            elif Path(reference).exists():
                path = str(Path(reference).resolve())
                attached.append({"path": path})
                suffix = Path(path).suffix.lower()
                if suffix in DB_SUFFIXES:
                    by_path.setdefault(path, {"path": path, "format": suffix.lstrip(".")})
        snapshot["geodatabases"] = list(by_path.values())
        return {"project": snapshot, "attachments": attached}

    def set_busy(self, busy):
        self.busy = busy
        self.dock.set_running(busy)

    def record(self, role, text):
        if not text:
            return
        self.task["messages"].append({"role": role, "text": str(text)})
        self.task["updated"] = datetime.now(timezone.utc).isoformat()
        self.task["attachments"] = self.attachments[:]
        try:
            self.history.save(self.task)
        except OSError:
            self.dock.set_status("无法写入任务历史，当前对话仍可继续。")
        self.render()

    def render(self):
        if self.active:
            self.dock.render_transcript(self.task["messages"], self.delta)

    def submit(self):
        text = self.dock.input.toPlainText().strip()
        if not text or self.busy:
            return
        if self.tools.jobs:
            self.dock.set_status("正在等待上一项 Processing 操作退出。")
            return
        try:
            model = None
            if not self.ready:
                node, entry = runtime_paths(self.settings.read())
                model = self.settings.model()
            context = self.context()
        except (ValueError, RuntimeError, OSError) as error:
            self.dock.set_status(str(error))
            return
        if self.resume:
            context["recentConversation"] = [
                {"role": item["role"], "text": item["text"][:2500]}
                for item in self.task["messages"] if item["role"] in ("user", "assistant")
            ][-12:]
        self.request = {"text": text, "context": context, "model": model}
        self.cancelled = False
        self.dock.set_chat(True)
        self.dock.input.clear()
        if not self.task["messages"]:
            self.task["project"] = self.tools.project.fileName()
        self.record("user", text)
        self.set_busy(True)
        self.dock.set_status("连接 Pi 运行组件…" if model is not None else "正在发送…")
        try:
            if model is not None:
                self.bridge.start(node, entry)
                self.handshake.start(23000)
            else:
                self.send_prompt()
        except (ValueError, RuntimeError, OSError) as error:
            self.transport_error(str(error))

    def send(self, kind, **payload):
        identifier = self.bridge.send(kind, **payload)
        self.pending[identifier] = kind
        return identifier

    def send_prompt(self):
        if not self.request:
            return
        self.dock.set_status("等待模型响应…")
        self.run_id = self.send("prompt", text=self.request["text"], context=self.request["context"])

    def abort(self):
        if not self.busy:
            return
        self.cancelled = True
        self.dock.abort.setEnabled(False)
        self.dock.set_status("正在停止…")
        if not self.run_id:
            self.request = None
            self.pending.clear()
            self.handshake.stop()
            self.bridge.close()
            self.finish_run("已停止")
            return
        try:
            self.send("abort")
        except RuntimeError as error:
            self.transport_error(str(error))
        finally:
            self.tools.cancel()

    def finish_run(self, status):
        if self.delta:
            self.record("assistant", self.delta)
        self.delta = ""
        self.request = None
        self.run_id = None
        self.set_busy(False)
        self.render()
        self.dock.set_status(status)

    def handshake_timeout(self):
        self.transport_error("与 Pi 运行组件握手超时。")
        self.bridge.close()

    def connection_stopped(self):
        self.ready = False
        self.pending.clear()
        self.handshake.stop()
        self.resume = bool(self.task["messages"])

    def transport_error(self, error):
        if not self.active:
            return
        if self.request and not self.run_id and not self.dock.input.toPlainText().strip():
            self.dock.input.setPlainText(self.request["text"])
        self.tools.cancel()
        self.handshake.stop()
        if self.busy:
            self.record("error", redact(error))
        self.finish_run(redact(error))

    def on_message(self, message):
        if not self.active or self.bridge.closing:
            return
        try:
            if message.get("type") == "response":
                self.on_response(message)
            elif message.get("type") == "event":
                self.on_event(message)
        except (ValueError, RuntimeError, OSError) as error:
            self.transport_error(str(error))
            self.bridge.close()

    def on_response(self, message):
        kind = self.pending.pop(message.get("id"), None)
        if not kind:
            return
        if not message.get("success"):
            if kind == "tool_result" and (self.cancelled or not self.busy):
                return
            self.transport_error(message.get("error") or "Pi 运行组件拒绝了命令。")
            self.bridge.close()
            return
        if kind == "initialize" and self.request:
            self.send("configure_model", model=self.request["model"])
            self.request["model"] = None
        elif kind == "configure_model":
            self.handshake.stop()
            self.ready = True
            self.send_prompt()
        elif kind == "prompt":
            self.resume = False
            self.request = None

    def on_event(self, message):
        event = message.get("event")
        if event == "ready" and self.request:
            project = self.request["context"]["project"]
            self.send(
                "initialize", host={"application": "QGIS", "version": Qgis.QGIS_VERSION},
                project={key: project[key] for key in ("projectFile", "researchRoot", "geodatabases")},
                tools=TOOLS,
            )
            return
        if not self.run_id or message.get("runId", self.run_id) != self.run_id:
            return
        if event == "message_delta":
            self.delta += message.get("text", "")
            if not self.redraw.isActive():
                self.redraw.start(40)
        elif event == "message_complete":
            self.delta = ""
            self.record("assistant", message.get("text", ""))
        elif event == "tool_call":
            self.handle_tool(message)
        elif event == "error":
            self.record("error", redact(message.get("message", message.get("error", ""))))
        elif event == "run_end":
            status = "已停止" if message.get("aborted") else "已完成" if message.get("success") else "运行失败"
            self.finish_run(status)

    def handle_tool(self, message):
        name, call_id = message["name"], message["callId"]
        arguments = message.get("arguments", {})
        run_id = self.run_id
        self.record("tool", f"开始 · {tool_message(name, json_value(arguments))}")
        self.dock.set_status("正在运行 QGIS 工具…")

        def reply(result, is_error):
            if not self.active or self.run_id != run_id or not self.busy or self.cancelled:
                return
            try:
                self.send("tool_result", callId=call_id, result=result, isError=is_error)
            except (ValueError, RuntimeError) as error:
                self.transport_error(str(error))
                return
            if is_error:
                self.record("tool", f"失败 · {result.get('error', name)}")
            elif name == "qgis_run_algorithm":
                outputs = []
                for key, value in result.get("outputs", {}).items():
                    source = value.get("source") if isinstance(value, dict) else value
                    outputs.append(f"{key}  {source}")
                self.record("tool", "完成 · " + result["algorithm"] + "\n" + "\n".join(outputs))
            else:
                self.record("tool", f"完成 · {name}")
            self.dock.set_status("等待模型继续…")

        if self.cancelled:
            return
        self.tools.dispatch(call_id, name, arguments, reply)
