import json
import re
from html import escape

from qgis.PyQt.QtCore import QEvent, Qt, QTimer, pyqtSignal
from qgis.PyQt.QtGui import QColor, QFont, QFontDatabase, QPalette, QTextCursor, QTextOption
from qgis.PyQt.QtWidgets import (
    QApplication, QCheckBox, QComboBox, QDialog, QDialogButtonBox, QDockWidget, QFileDialog,
    QFormLayout, QFrame, QHBoxLayout, QLabel, QLineEdit, QListWidget, QListWidgetItem,
    QPlainTextEdit, QPushButton, QSizePolicy, QStackedWidget, QTextBrowser, QToolButton,
    QVBoxLayout, QWidget,
)

from .settings import MODEL_APIS


PANEL_STYLE = """
QWidget#gisAgentPanel {
    background: palette(base);
}
QWidget#gisAgentPanel QLabel {
    color: palette(text);
}
QWidget#gisAgentPanel QLabel#gisAgentContext,
QWidget#gisAgentPanel QLabel#gisAgentStatus {
    color: palette(muted);
}
QFrame#gisAgentComposer {
    background: palette(base);
    border: 1px solid palette(midlight);
    border-radius: 9px;
}
QFrame#gisAgentComposer[editing=true] {
    border-color: palette(mid);
}
QPlainTextEdit#gisAgentInput {
    background: transparent;
    color: palette(text);
    border: none;
}
QTextBrowser#gisAgentTranscript {
    background: palette(base);
    color: palette(text);
    border: none;
}
QWidget#gisAgentPanel QToolButton {
    background: transparent;
    color: palette(text);
    border: 1px solid transparent;
    border-radius: 5px;
    padding: 3px 5px;
}
QWidget#gisAgentPanel QToolButton:hover {
    background: palette(alternate-base);
}
QWidget#gisAgentPanel QToolButton:focus {
    border-color: palette(highlight);
}
QWidget#gisAgentPanel QToolButton:disabled {
    color: palette(mid);
}
QWidget#gisAgentPanel QToolButton#gisAgentPreset,
QWidget#gisAgentPanel QToolButton#gisAgentStop {
    border-color: palette(midlight);
}
QWidget#gisAgentPanel QPushButton#gisAgentSend {
    background: palette(text);
    color: palette(base);
    border: 1px solid palette(text);
    border-radius: 6px;
    min-width: 38px;
    padding: 4px 7px;
}
QWidget#gisAgentPanel QPushButton#gisAgentSend:hover {
    background: palette(window-text);
}
QWidget#gisAgentPanel QPushButton#gisAgentSend:focus {
    border-color: palette(highlight);
}
"""


def blend_color(text, surface, weight):
    return QColor.fromRgbF(
        *(weight * ink + (1 - weight) * background
          for ink, background in zip(text.getRgbF()[:3], surface.getRgbF()[:3]))
    )


def interface_font(inherited):
    font = QFont(inherited)
    installed = set(QFontDatabase().families())
    preferred = [family for family in (
        "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans CJK SC", "PingFang SC", "Segoe UI",
    ) if family in installed]
    font.setFamilies(list(dict.fromkeys([*preferred, font.family()])))
    font.setStyleHint(QFont.SansSerif)
    font.setFixedPitch(False)
    return font


class ElidedLabel(QLabel):
    def __init__(self):
        super().__init__()
        self.summary = ""
        self.setTextFormat(Qt.PlainText)
        self.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Fixed)

    def set_summary(self, text):
        self.summary = text
        self.setAccessibleName(text)
        self.update_text()

    def resizeEvent(self, event):
        super().resizeEvent(event)
        self.update_text()

    def update_text(self):
        self.setText(self.fontMetrics().elidedText(
            self.summary, Qt.ElideRight, self.contentsRect().width()
        ))


class ChatTranscript(QTextBrowser):
    def __init__(self, font):
        super().__init__()
        self.messages = ()
        self.delta = ""
        self.setObjectName("gisAgentTranscript")
        self.setFont(font)
        self.setReadOnly(True)
        self.setOpenLinks(False)
        self.setOpenExternalLinks(False)
        self.setAccessibleName("对话、工具步骤与结果")
        self.setWordWrapMode(QTextOption.WrapAtWordBoundaryOrAnywhere)
        self.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.restyle = QTimer(self)
        self.restyle.setSingleShot(True)
        self.restyle.timeout.connect(self.render)

    def changeEvent(self, event):
        super().changeEvent(event)
        if event.type() in (QEvent.PaletteChange, QEvent.StyleChange, QEvent.FontChange):
            if hasattr(self, "restyle"):
                self.restyle.start(0)

    def set_messages(self, messages, delta):
        self.messages = messages
        self.delta = delta
        self.render()

    def render(self):
        palette = QApplication.palette()
        text_color = palette.color(QPalette.Text)
        base_color = palette.color(QPalette.Base)
        muted = blend_color(text_color, base_color, 0.78)
        captions = {"user": "你", "assistant": "GIS Agent", "tool": "QGIS 工具", "error": "运行消息"}
        sections = []
        items = self.messages
        if self.delta:
            items = [*items, {"role": "assistant", "text": self.delta}]
        previous_role = None
        for item in items:
            role = item.get("role")
            caption = captions.get(role, "消息")
            detail = role in ("tool", "error")
            color = muted.name() if detail else text_color.name()
            title = ""
            if role != previous_role:
                title = f'<p style="margin:10px 0 4px; color:{color}"><b>{caption}</b></p>'
            previous_role = role
            paragraphs = []
            for part in re.split(r"\n[ \t]*\n", str(item.get("text", ""))):
                content = escape(part)
                if role == "assistant":
                    content = re.sub(r"\*\*([^*\n]+)\*\*", r"<b>\1</b>", content)
                content = content.replace("\n", "<br>")
                paragraphs.append(
                    f'<p style="margin:0 0 6px; line-height:145%; color:{color}">{content}</p>'
                )
            sections.append(title + "".join(paragraphs))

        scrollbar = self.verticalScrollBar()
        old_value = scrollbar.value()
        at_bottom = old_value >= scrollbar.maximum() - 3
        self.document().setDefaultFont(self.font())
        self.setHtml("".join(sections))
        if at_bottom:
            self.moveCursor(QTextCursor.End)
        else:
            scrollbar.setValue(old_value)


class ComposerEdit(QPlainTextEdit):
    submit = pyqtSignal()
    editing_changed = pyqtSignal(bool)

    def focusInEvent(self, event):
        super().focusInEvent(event)
        self.editing_changed.emit(True)

    def focusOutEvent(self, event):
        super().focusOutEvent(event)
        self.editing_changed.emit(False)

    def keyPressEvent(self, event):
        if event.key() in (Qt.Key_Return, Qt.Key_Enter) and event.modifiers() & Qt.ControlModifier:
            self.submit.emit()
            return
        super().keyPressEvent(event)


class AgentDock(QDockWidget):
    send_requested = pyqtSignal()
    abort_requested = pyqtSignal()
    new_requested = pyqtSignal()
    history_requested = pyqtSignal()
    settings_requested = pyqtSignal()
    data_requested = pyqtSignal()
    project_requested = pyqtSignal()
    preset_requested = pyqtSignal(str)

    def __init__(self, parent):
        super().__init__("GIS Agent", parent)
        self.setObjectName("GisAgentQgisDock")
        self.setAllowedAreas(Qt.LeftDockWidgetArea | Qt.RightDockWidgetArea)
        font = interface_font(self.font())
        self.setFont(font)
        body = QWidget(self)
        body.setObjectName("gisAgentPanel")
        body.setMinimumWidth(258)
        body.setAttribute(Qt.WA_StyledBackground, True)
        layout = QVBoxLayout(body)
        layout.setContentsMargins(14, 10, 14, 10)
        layout.setSpacing(8)
        self.setWidget(body)

        toolbar = QHBoxLayout()
        toolbar.addWidget(self.button("新任务", self.new_requested.emit))
        toolbar.addStretch()
        toolbar.addWidget(self.button("历史", self.history_requested.emit))
        toolbar.addWidget(self.button("设置", self.settings_requested.emit))
        layout.addLayout(toolbar)

        self.stack = QStackedWidget()
        layout.addWidget(self.stack, 1)
        self.welcome = QWidget()
        self.welcome_layout = QVBoxLayout(self.welcome)
        self.welcome_layout.setContentsMargins(0, 0, 0, 0)
        self.welcome_layout.setSpacing(12)
        self.welcome_layout.addStretch(2)
        self.title = QLabel("今天，想分析什么？")
        self.title.setWordWrap(True)
        self.title.setAlignment(Qt.AlignCenter)
        self.title.setAccessibleName("新建分析任务")
        title_font = QFont(font)
        title_font.setBold(True)
        title_font.setPointSizeF(max(16, font.pointSizeF() * 1.55))
        self.title.setFont(title_font)
        self.welcome_layout.addWidget(self.title)

        presets = QHBoxLayout()
        presets.setSpacing(6)
        presets.addStretch()
        self.presets = []
        for label, prompt in (
            ("重投影", "将活动栅格重投影到 WGS 84 / UTM 48N，检查输出坐标系与栅格范围。"),
            ("批量处理", "列出当前工程的图层与数据源，帮我确定可以批量运行的 Processing 步骤。"),
            ("理解项目", "查看工程、活动图层和相关数据源，说明投影和数据类型。"),
        ):
            button = self.button(label, lambda text=prompt: self.preset_requested.emit(text))
            button.setObjectName("gisAgentPreset")
            self.presets.append(button)
            presets.addWidget(button)
        presets.addStretch()
        self.welcome_layout.addLayout(presets)
        self.welcome_layout.addStretch(2)

        self.chat = QWidget()
        self.chat_layout = QVBoxLayout(self.chat)
        self.chat_layout.setContentsMargins(0, 0, 0, 0)
        self.chat_layout.setSpacing(9)
        self.transcript = ChatTranscript(font)
        self.chat_layout.addWidget(self.transcript, 1)
        self.stack.addWidget(self.welcome)
        self.stack.addWidget(self.chat)

        self.composer = QWidget()
        self.composer.setSizePolicy(QSizePolicy.Preferred, QSizePolicy.Fixed)
        composer_layout = QVBoxLayout(self.composer)
        composer_layout.setContentsMargins(0, 0, 0, 0)
        composer_layout.setSpacing(4)
        self.input_frame = QFrame()
        self.input_frame.setObjectName("gisAgentComposer")
        input_layout = QVBoxLayout(self.input_frame)
        input_layout.setContentsMargins(7, 6, 7, 6)
        input_layout.setSpacing(3)
        composer_layout.addWidget(self.input_frame)

        self.input = ComposerEdit()
        self.input.setObjectName("gisAgentInput")
        self.input.setFont(font)
        self.input.setPlaceholderText("描述你想在 QGIS 中完成的分析…")
        self.input.setAccessibleName("任务输入")
        self.input.setToolTip("Ctrl+Enter 发送，Enter 换行")
        self.input.setWordWrapMode(QTextOption.WrapAtWordBoundaryOrAnywhere)
        self.input.editing_changed.connect(self.set_composer_focus)
        input_layout.addWidget(self.input)
        buttons = QHBoxLayout()
        buttons.setSpacing(4)
        self.add_data = self.button("添加数据", self.data_requested.emit)
        self.project = self.button("项目上下文", self.project_requested.emit)
        buttons.addWidget(self.add_data)
        buttons.addWidget(self.project)
        buttons.addStretch()
        self.abort = self.button("停止", self.abort_requested.emit)
        self.abort.setObjectName("gisAgentStop")
        self.abort.hide()
        buttons.addWidget(self.abort)
        self.send = QPushButton("发送")
        self.send.setObjectName("gisAgentSend")
        self.send.setAutoDefault(False)
        self.send.clicked.connect(lambda: self.send_requested.emit())
        self.input.submit.connect(self.send_requested.emit)
        buttons.addWidget(self.send)
        input_layout.addLayout(buttons)

        details = QHBoxLayout()
        details.setContentsMargins(2, 0, 2, 0)
        details.setSpacing(4)
        self.context = ElidedLabel()
        self.context.setObjectName("gisAgentContext")
        self.context.hide()
        details.addWidget(self.context, 1)
        self.model = self.button("配置模型", self.settings_requested.emit)
        details.addWidget(self.model)
        composer_layout.addLayout(details)

        self.status = QLabel()
        self.status.setObjectName("gisAgentStatus")
        self.status.setTextFormat(Qt.PlainText)
        self.status.setWordWrap(True)
        self.status.hide()
        layout.addWidget(self.status)
        self.set_chat(False)
        self.set_running(False)
        self.apply_palette(QApplication.palette())
        QApplication.instance().paletteChanged.connect(self.apply_palette)

    def apply_palette(self, palette):
        surface = palette.color(QPalette.Base)
        text = palette.color(QPalette.Text)
        colors = {
            "base": surface,
            "text": text,
            "muted": blend_color(text, surface, 0.78),
            "alternate-base": blend_color(text, surface, 0.07),
            "midlight": blend_color(text, surface, 0.25),
            "mid": blend_color(text, surface, 0.42),
            "highlight": palette.color(QPalette.Highlight),
            "window-text": blend_color(text, surface, 0.87),
        }
        style = PANEL_STYLE
        for role, color in colors.items():
            style = style.replace(f"palette({role})", color.name())
        self.widget().setStyleSheet(style)
        self.transcript.restyle.start(0)

    @staticmethod
    def button(text, slot):
        button = QToolButton()
        button.setText(text)
        button.setAutoRaise(True)
        button.clicked.connect(lambda: slot())
        return button

    def set_composer_focus(self, editing):
        self.input_frame.setProperty("editing", editing)
        style = self.input_frame.style()
        style.unpolish(self.input_frame)
        style.polish(self.input_frame)
        self.input_frame.update()

    def set_chat(self, has_messages):
        if has_messages:
            self.chat_layout.addWidget(self.composer)
            self.stack.setCurrentWidget(self.chat)
        else:
            self.welcome_layout.insertWidget(2, self.composer)
            self.stack.setCurrentWidget(self.welcome)
        self.input.setFixedHeight(self.input.fontMetrics().lineSpacing() * (3 if has_messages else 5) + 12)

    def set_running(self, running):
        self.send.setVisible(not running)
        self.abort.setVisible(running)
        self.abort.setEnabled(running)
        self.add_data.setEnabled(not running)
        self.project.setEnabled(not running)
        if running:
            self.input.setFocus(Qt.OtherFocusReason)

    def set_status(self, value):
        self.status.setText(value)
        self.status.setVisible(bool(value))

    def render_transcript(self, messages, delta=""):
        self.transcript.set_messages(messages, delta)

    def update_model(self, model_id):
        caption = self.model.fontMetrics().elidedText(model_id, Qt.ElideMiddle, 96)
        self.model.setText(caption or "配置模型")
        self.model.setAccessibleName(f"模型，{model_id}" if model_id else "配置模型")
        self.model.setToolTip(f"<span>模型 · {escape(model_id)}</span>" if model_id else "配置自定义模型")

    def update_context(self, project_name, project_file, root, databases, attachments):
        summary = [project_name] if project_name else []
        if root and not project_name:
            summary.append("科研目录")
        if databases:
            summary.append(f"{len(databases)} 库")
        if attachments:
            summary.append(f"{len(attachments)} 引用")
        self.context.set_summary(" · ".join(summary))
        paths = []
        if project_file:
            paths.append(f"工程 · {project_file}")
        if root:
            paths.append(f"科研目录 · {root}")
        paths.extend(f"数据库 · {path}" for path in databases)
        paths.extend(f"数据引用 · {path}" for path in attachments)
        self.context.setToolTip("<br>".join(escape(path) for path in paths))
        self.context.setVisible(bool(summary))


class SettingsDialog(QDialog):
    def __init__(self, values, model_available, parent):
        super().__init__(parent)
        self.setWindowTitle("GIS Agent 设置")
        form = QFormLayout(self)
        form.setRowWrapPolicy(QFormLayout.WrapLongRows)
        form.setFieldGrowthPolicy(QFormLayout.AllNonFixedFieldsGrow)
        self.edits = {}
        for name, label, placeholder in (
            ("provider", "模型提供商", "例如 openai 或 ollama"),
            ("modelId", "模型 ID", "该服务提供的模型名称"),
            ("baseUrl", "服务地址", "https://api.example.com/v1"),
            ("keyEnvironment", "密钥环境变量", "可选"),
            ("node", "Node.js 可执行文件", "留空时从 PATH 查找"),
            ("entry", "Pi 运行组件", "runtime/index.mjs"),
        ):
            edit = QLineEdit(values.get(name, ""))
            edit.setPlaceholderText(placeholder)
            self.edits[name] = edit
            if name in ("node", "entry"):
                row = QHBoxLayout()
                row.addWidget(edit)
                browse = QPushButton("浏览")
                browse.clicked.connect(lambda _=False, field=name: self.choose_file(field))
                row.addWidget(browse)
                form.addRow(label, row)
            else:
                form.addRow(label, edit)
        self.api = QComboBox()
        self.api.addItems(MODEL_APIS)
        self.api.setCurrentText(values["api"])
        form.insertRow(3, "API 类型", self.api)
        self.key = QLineEdit()
        self.key.setEchoMode(QLineEdit.Password)
        self.key.setPlaceholderText("已保存，留空保留" if model_available else "可选")
        form.insertRow(4, "API 密钥", self.key)
        self.remember = QCheckBox("将新密钥保存到 QGIS 身份验证存储")
        form.insertRow(6, self.remember)
        self.forget = QCheckBox("移除已保存和本次会话密钥")
        self.forget.setVisible(model_available)
        form.insertRow(7, self.forget)
        self.error = QLabel()
        self.error.setWordWrap(True)
        self.error.setTextFormat(Qt.PlainText)
        form.addRow(self.error)
        controls = QDialogButtonBox(QDialogButtonBox.Save | QDialogButtonBox.Cancel)
        controls.accepted.connect(self.accept)
        controls.rejected.connect(self.reject)
        form.addRow(controls)
        self.resize(465, self.sizeHint().height())

    def choose_file(self, field):
        file_type = "Node.js (node.exe node);;全部文件 (*)" if field == "node" else "Pi runtime (*.mjs)"
        path, _ = QFileDialog.getOpenFileName(self, "选择文件", self.edits[field].text(), file_type)
        if path:
            self.edits[field].setText(path)

    def values(self):
        return {**{name: edit.text().strip() for name, edit in self.edits.items()},
                "api": self.api.currentText()}


class ListDialog(QDialog):
    def __init__(self, title, entries, parent):
        super().__init__(parent)
        self.setWindowTitle(title)
        layout = QVBoxLayout(self)
        self.list = QListWidget()
        self.list.setWordWrap(True)
        for label, value in entries:
            item = QListWidgetItem(label)
            item.setData(Qt.UserRole, value)
            self.list.addItem(item)
        layout.addWidget(self.list)
        controls = QDialogButtonBox(QDialogButtonBox.Open | QDialogButtonBox.Cancel)
        controls.accepted.connect(self.accept)
        controls.rejected.connect(self.reject)
        layout.addWidget(controls)
        self.list.itemDoubleClicked.connect(self.accept)
        self.resize(430, 340)

    def selection(self):
        item = self.list.currentItem()
        return item.data(Qt.UserRole) if item else None


def tool_message(name, arguments):
    if name == "qgis_run_algorithm":
        return f"{arguments.get('algorithm', name)}\n" + json.dumps(
            arguments.get("parameters", {}), ensure_ascii=False, indent=2
        )
    return name
