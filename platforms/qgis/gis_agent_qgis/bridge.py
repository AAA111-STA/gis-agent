import json
import os
import shutil
from pathlib import Path
from uuid import uuid4

from qgis.PyQt.QtCore import QObject, QProcess, QTimer, pyqtSignal


def runtime_paths(config):
    local = os.environ.get("LOCALAPPDATA")
    installed = Path(local) / "GISAgent" if local else None
    bundled_node = installed / "node" / "node.exe" if installed else None
    node = config.get("node") or os.environ.get("GIS_AGENT_NODE")
    if not node:
        node = str(bundled_node) if bundled_node and bundled_node.is_file() else shutil.which("node")
    entry = config.get("entry") or os.environ.get("GIS_AGENT_RUNTIME_ENTRY")
    if not entry:
        candidates = (*([installed] if installed else []), *Path(__file__).parents)
        for directory in candidates:
            candidate = directory / "runtime" / "index.mjs"
            if candidate.is_file():
                entry = str(candidate)
                break
    if not node or not Path(node).is_file():
        raise ValueError("在设置中指定 Node.js 可执行文件。")
    if not entry or not Path(entry).is_file():
        raise ValueError("在设置中指定 GIS Agent 的 runtime/index.mjs。")
    return str(Path(node).resolve()), str(Path(entry).resolve())


class PiBridge(QObject):
    received = pyqtSignal(dict)
    failed = pyqtSignal(str)
    stopped = pyqtSignal()

    def __init__(self, parent=None):
        super().__init__(parent)
        self.process = QProcess(self)
        self.process.readyReadStandardOutput.connect(self.read_messages)
        self.process.readyReadStandardError.connect(self.process.readAllStandardError)
        self.process.errorOccurred.connect(self.process_error)
        self.process.finished.connect(self.finished)
        self.startup = QTimer(self)
        self.startup.setSingleShot(True)
        self.startup.timeout.connect(self.start_timeout)
        self.buffer = bytearray()
        self.closing = False

    @property
    def running(self):
        return self.process.state() == QProcess.Running

    def start(self, node, entry):
        if self.process.state() != QProcess.NotRunning:
            raise RuntimeError("Pi 运行组件正在启动或退出。")
        self.buffer.clear()
        self.closing = False
        self.process.setWorkingDirectory(str(Path(entry).parent))
        self.process.start(node, [entry])
        self.startup.start(15000)

    def send(self, kind, **payload):
        if not self.running:
            raise RuntimeError("Pi 运行组件尚未连接。")
        identifier = uuid4().hex
        message = {"type": kind, "id": identifier, **payload}
        data = (json.dumps(message, ensure_ascii=False, allow_nan=False) + "\n").encode("utf-8")
        if self.process.write(data) < 0:
            raise RuntimeError("无法向 Pi 运行组件发送消息。")
        return identifier

    def read_messages(self):
        self.buffer.extend(bytes(self.process.readAllStandardOutput()))
        while (newline := self.buffer.find(b"\n")) != -1:
            line = bytes(self.buffer[:newline])
            del self.buffer[:newline + 1]
            if not line.strip():
                continue
            try:
                message = json.loads(line)
                if not isinstance(message, dict):
                    raise ValueError("JSONL message must be an object")
            except (ValueError, UnicodeError):
                self.failed.emit("Pi 运行组件返回了无效的 JSONL 消息。")
                self.process.kill()
                return
            if message.get("event") == "ready":
                self.startup.stop()
            self.received.emit(message)
        if len(self.buffer) > 16 * 1024 * 1024:
            self.failed.emit("Pi 运行组件的消息超过大小限制。")
            self.process.kill()

    def start_timeout(self):
        self.failed.emit("Pi 运行组件启动超时。请检查 Node.js 和 runtime 依赖。")
        if self.process.state() != QProcess.NotRunning:
            self.process.kill()

    def process_error(self, error):
        if self.closing:
            return
        self.startup.stop()
        if error == QProcess.FailedToStart:
            self.failed.emit("无法启动 Node.js。请检查设置中的可执行文件路径。")
            self.stopped.emit()

    def finished(self, code, _status):
        self.startup.stop()
        self.read_messages()
        if not self.closing:
            self.failed.emit(f"Pi 运行组件已退出（{code}）。请检查 runtime 依赖与配置。")
        self.stopped.emit()

    def close(self):
        self.closing = True
        self.startup.stop()
        if self.running:
            try:
                self.send("shutdown")
                self.process.closeWriteChannel()
            except RuntimeError:
                pass
        if self.process.state() != QProcess.NotRunning and not self.process.waitForFinished(500):
            self.process.kill()
            self.process.waitForFinished(1000)
