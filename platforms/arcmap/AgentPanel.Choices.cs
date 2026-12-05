using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private void ToggleSpeech()
        {
            try {
                if (speech?.Listening == true) { speech.Stop(); microphone.Recording = false; microphone.Invalidate(); status.Text = ""; return; }
                if ((bool?)preferences["microphoneAllowed"] != true)
                {
                    var confirm = MessageBox.Show(this,
                        "是否允许 Monster Hero GIS Agent 访问您的麦克风权限以进行语音输入？\n\n仅在您点击麦克风按钮时调用本机默认音频输入设备，不会在后台录音。",
                        "麦克风权限请求", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (confirm != DialogResult.Yes)
                    {
                        status.Text = "已拒绝访问麦克风权限";
                        return;
                    }
                    preferences["microphoneAllowed"] = true;
                    AgentSettings.SavePreferences(preferences);
                }
                speech?.Dispose(); speech = new SpeechInput();
                var owner = speech;
                speech.TextRecognized += text => Post(() => { if (ReferenceEquals(speech, owner)) input.SelectedText = text; });
                speech.Finished += error => Post(() => { if (!ReferenceEquals(speech, owner)) return; owner.Dispose(); microphone.Recording = false; microphone.Invalidate(); status.Text = string.IsNullOrEmpty(error) ? "语音已结束，文字可编辑后发送" : "语音输入未完成：" + error; });
                input.Focus(); speech.Start((string)preferences["speechLanguage"]); microphone.Recording = true; microphone.Invalidate(); status.Text = "正在聆听…再次点击麦克风结束";
            } catch (Exception error) { microphone.Recording = false; microphone.Invalidate(); DisplayError(new InvalidOperationException("语音输入无法启动：" + error.Message)); }
        }
        private void ShowPopup(ToolStripDropDown menu, Control anchor)
        {
            var screen = Screen.FromControl(anchor).WorkingArea;
            var anchorScreen = anchor.RectangleToScreen(anchor.ClientRectangle);
            var preferred = menu.GetPreferredSize(new Size(screen.Width, screen.Height));
            var above = state.Started;
            var openLeft = anchorScreen.Left + preferred.Width > screen.Right - 4;
            var direction = above
                ? (openLeft ? ToolStripDropDownDirection.AboveLeft : ToolStripDropDownDirection.AboveRight)
                : (openLeft ? ToolStripDropDownDirection.BelowLeft : ToolStripDropDownDirection.BelowRight);
            var pt = openLeft ? new Point(anchor.Width, above ? 0 : anchor.Height) : new Point(0, above ? 0 : anchor.Height);
            foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
            {
                item.DropDownDirection = openLeft ? ToolStripDropDownDirection.Left : ToolStripDropDownDirection.Right;
            }
            menu.Show(anchor, pt, direction);
        }
        private async Task SwitchWorkProject(JObject value)
        {
            if (busy) return;
            if (value != null && !Directory.Exists((string)value["researchRoot"])) { DisplayError(new DirectoryNotFoundException("项目目录不存在，请在项目设置中重新选择。")); return; }
            if (value != null && !ConfirmProjectTrust((string)value["researchRoot"])) return;
            SetBusy(true, "正在切换项目…");
            try { if (value != null) WorkProjects.Save(value); else WorkProjects.Select(null); association = value == null ? new JObject() : (JObject)value.DeepClone();
                ResetConversation(); if (runtime?.Running == true) await InitializeRuntime(); status.Text = ""; }
            catch (Exception error) { DisplayError(error); } finally { SetBusy(false); }
        }
        private List<string> AllReferences() => attachments.Concat((association["files"] as JArray ?? new JArray()).Values<string>())
            .Where(path => !string.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        private JObject PermissionSettings() => new JObject { ["mode"] = permissionMode, ["root"] = association["researchRoot"]?.DeepClone() };
        private async Task ShowPermissionMenu()
        {
            if (permissionPopup.CloseIfOpen()) return;
            if (permissionChanging) return;
            permissionChanging = true;
            permissionButton.Enabled = false;
            try {
                if (runtime?.Running == true) {
                    var state = await runtime.Request("get_permissions");
                    var mode = (string)state["result"]?["mode"];
                    if (mode == "legacy") await runtime.Request("set_permissions", new JObject { ["permissions"] = PermissionSettings() });
                    else if (mode == "ask" || mode == "assist" || mode == "full") permissionMode = mode;
                    UpdateButtons();
                }
                foreach (var item in permissionMenu.Items.Cast<ToolStripItem>().ToArray()) { item.Image?.Dispose(); item.Dispose(); } permissionMenu.Items.Clear();
                permissionMenu.ShowCheckMargin = true; permissionMenu.ShowImageMargin = true;
                var modes = new[] { "ask", "assist", "full" };
                var labels = new[] { "请求批准\n项目内读取和新结果自动，其余操作询问", "帮我批准\n常规读取、项目内新结果和上图自动", "完全访问\n免逐次询问，直接执行可用工具" };
                for (var i = 0; i < modes.Length; i++) {
                    var mode = modes[i]; var item = new ToolStripMenuItem(labels[i]) { Checked = mode == permissionMode, Image = PermissionIcons.Create(mode), ImageScaling = ToolStripItemImageScaling.None,
                        ForeColor = mode == "full" ? PermissionIcons.FullColor : SystemColors.WindowText };
                    item.Click += async (_, e) => await ApplyPermissionMode(mode); permissionMenu.Items.Add(item);
                }
                ShowPopup(permissionMenu, permissionButton);
            } catch (Exception error) { DisplayError(error); }
            finally { permissionChanging = false; permissionButton.Enabled = true; }
        }
        private async Task ApplyPermissionMode(string mode)
        {
            if (permissionChanging) return;
            if (mode == "full" && permissionMode != "full") using (var dialog = new TrustDialog(true))
                if (dialog.ShowDialog(this) != DialogResult.OK) { status.Text = "未开启完全访问，保留原权限。"; return; }
            permissionChanging = true;
            var previous = permissionMode; var applied = false;
            try {
                if (runtime?.Running == true) {
                    var state = await runtime.Request("set_permissions", new JObject { ["permissions"] = new JObject { ["mode"] = mode, ["root"] = association["researchRoot"]?.DeepClone() } });
                    if ((string)state["result"]?["mode"] != mode) throw new InvalidOperationException("运行组件没有确认此权限模式。");
                    applied = true;
                }
                WorkProjects.PermissionMode = mode; permissionMode = mode; UpdateButtons();
                status.Text = "权限已切换为" + permissionButton.AccessibleName;
            } catch (Exception error) {
                if (applied && runtime?.Running == true) {
                    try { await runtime.Request("set_permissions", new JObject { ["permissions"] = new JObject { ["mode"] = previous, ["root"] = association["researchRoot"]?.DeepClone() } }); }
                    catch (Exception rollback) { DisplayError(new InvalidOperationException("权限切换未完成，请重连运行组件：" + rollback.Message)); return; }
                }
                DisplayError(error);
            }
            finally { permissionChanging = false; UpdateButtons(); }
        }
        private bool ConfirmProjectTrust(string root)
        {
            if (ProjectTrust.IsTrusted(root)) return true;
            using (var dialog = new TrustDialog(false, root)) {
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            }
            ProjectTrust.Trust(root); return true;
        }
        private void ShowModelMenu()
        {
            if (modelPopup.CloseIfOpen()) return;
            foreach (var item in modelMenu.Items.Cast<ToolStripItem>().ToArray()) item.Dispose(); modelMenu.Items.Clear();
            var profiles = AgentSettings.ReadProfiles().OfType<JObject>().ToList();
            var activeProfileId = (string)model?["profileId"];
            var activeModelId = (string)model?["modelId"];
            var activeThinking = ((string)model?["thinking"] ?? "auto").ToLowerInvariant();
            string ThinkingLabel(string v) => v == "none" ? "Off" : v == "low" ? "Low" : v == "medium" ? "Medium" : v == "high" ? "High" : "Auto";
            bool IsLocal(JObject p) => (string)p["serviceType"] == "local" || (string)p["provider"] == "ollama";

            Action<ToolStripMenuItem, List<JObject>> populateCategory = (parentItem, group) =>
            {
                if (group.Count == 0)
                {
                    parentItem.DropDownItems.Add(new ToolStripMenuItem("（暂未配置，点击“添加模型…”）") { Enabled = false });
                    return;
                }
                foreach (var profile in group)
                {
                    var pId = (string)profile["profileId"];
                    var name = (string)profile["profileName"] ?? (string)profile["provider"] ?? (string)profile["modelId"] ?? "未命名服务";
                    var available = (profile["availableModels"] as JArray)?.Values<string>().Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();
                    var currentId = (string)profile["modelId"];
                    if (!string.IsNullOrWhiteSpace(currentId) && !available.Any(m => string.Equals(m, currentId, StringComparison.OrdinalIgnoreCase)))
                        available.Insert(0, currentId);

                    parentItem.DropDownItems.Add(new ToolStripMenuItem(name + " · 已配置") { Enabled = false });
                    if (available.Count == 0)
                    {
                        var value = (JObject)profile.DeepClone();
                        if (value["thinking"] == null && model?["thinking"] != null) value["thinking"] = model["thinking"].DeepClone();
                        var item = new ToolStripMenuItem("  " + name) { Checked = pId == activeProfileId };
                        item.Click += async (_, e) => { modelMenu.Close(ToolStripDropDownCloseReason.ItemClicked); await ApplyModel(value); };
                        parentItem.DropDownItems.Add(item);
                    }
                    else
                    {
                        foreach (var mId in available)
                        {
                            var chosen = mId;
                            var value = (JObject)profile.DeepClone();
                            value["modelId"] = chosen;
                            if (value["thinking"] == null && model?["thinking"] != null) value["thinking"] = model["thinking"].DeepClone();
                            var item = new ToolStripMenuItem("  " + chosen)
                            {
                                Checked = pId == activeProfileId && string.Equals(chosen, activeModelId, StringComparison.OrdinalIgnoreCase),
                                ToolTipText = name + " · " + chosen + "\n" + (string)value["baseUrl"]
                            };
                            item.Click += async (_, e) => { modelMenu.Close(ToolStripDropDownCloseReason.ItemClicked); await ApplyModel(value); };
                            parentItem.DropDownItems.Add(item);
                        }
                    }
                    if ((profile["availableModels"] as JArray)?.Count == null && runtime?.Running == true && !busy)
                    {
                        var profileCopy = (JObject)profile.DeepClone();
                        _ = RefreshProfileModelsQuietly(profileCopy);
                    }
                }
            };

            var localGroup = profiles.Where(IsLocal).ToList();
            var relayGroup = profiles.Where(p => !IsLocal(p)).ToList();
            var activeIsLocal = model != null && IsLocal(model);

            var localRow = new ToolStripMenuItem("本机模型" + (activeIsLocal && !string.IsNullOrWhiteSpace(activeModelId) ? " · " + activeModelId : "")) { Checked = activeIsLocal };
            populateCategory(localRow, localGroup);
            modelMenu.Items.Add(localRow);

            var relayRow = new ToolStripMenuItem("第三方中转站" + (!activeIsLocal && !string.IsNullOrWhiteSpace(activeModelId) ? " · " + activeModelId : "")) { Checked = !activeIsLocal && !string.IsNullOrWhiteSpace(activeModelId) };
            populateCategory(relayRow, relayGroup);
            modelMenu.Items.Add(relayRow);

            var thinkingRow = new ToolStripMenuItem("推理等级 · " + ThinkingLabel(activeThinking)) { Enabled = model != null && !string.IsNullOrWhiteSpace(activeModelId) };
            foreach (var option in new[] { ("auto", "Auto（默认）"), ("none", "Off（关闭）"), ("low", "Low（低）"), ("medium", "Medium（中）"), ("high", "High（高）") })
            {
                var level = option.Item1;
                var sub = new ToolStripMenuItem(option.Item2) { Checked = activeThinking == level };
                sub.Click += async (_, e) => {
                    modelMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
                    if (model == null) return;
                    var next = (JObject)model.DeepClone();
                    next["thinking"] = level;
                    await ApplyModel(next, "已切换推理等级为 " + option.Item2);
                };
                thinkingRow.DropDownItems.Add(sub);
            }
            modelMenu.Items.Add(thinkingRow);

            modelMenu.Items.Add(new ToolStripSeparator());
            if (!string.IsNullOrWhiteSpace(activeModelId))
            {
                modelMenu.Items.Add("↻ 刷新模型列表…", null, async (_, e) => await ChooseServiceModel());
            }
            modelMenu.Items.Add("＋ 添加模型…", null, async (_, e) => await EditModel(new JObject()));
            modelMenu.Items.Add("管理已配置服务…", null, async (_, e) => await ManageModels());
            ShowPopup(modelMenu, modelButton);
        }
        private async Task ManageModels(IWin32Window owner = null)
        {
            using (var dialog = new ModelProfilesDialog()) if (dialog.ShowDialog(owner ?? this) == DialogResult.OK) await EditModel(dialog.Selected, owner);
        }
        private async Task ChooseServiceModel()
        {
            if (busy) return; JObject selected = null;
            SetBusy(true, "正在读取可用模型…");
            try {
                await EnsureRuntime(); await SwitchToUi(); var current = (JObject)model.DeepClone();
                JArray discovered = null;
                using (var dialog = new AvailableModelsDialog(current, async () => {
                    var reply = await runtime.Request("discover_models", new JObject { ["model"] = current });
                    if ((bool?)reply["success"] != true) throw new InvalidOperationException((string)reply["error"] ?? "读取模型列表失败。");
                    discovered = reply["result"]?["models"] as JArray ?? new JArray();
                    SaveDiscoveredModelsToProfile(current, discovered);
                    return discovered;
                })) if (dialog.ShowDialog(this) == DialogResult.OK) selected = dialog.Value;
                if (selected != null && discovered != null)
                {
                    var ids = new JArray(discovered.OfType<JObject>().Select(m => (string)m["id"]).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase));
                    if (ids.Count > 0) selected["availableModels"] = ids;
                }
                status.Text = "";
            } catch (Exception error) { DisplayError(error); }
            finally { SetBusy(false); }
            if (selected != null) await ApplyModel(selected);
        }
        private static void SaveDiscoveredModelsToProfile(JObject target, JArray discovered)
        {
            if (target == null || discovered == null) return;
            var ids = new JArray(discovered.OfType<JObject>().Select(m => (string)m["id"]).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase));
            if (ids.Count == 0) return;
            var profiles = AgentSettings.ReadProfiles();
            var pId = (string)target["profileId"];
            var match = profiles.OfType<JObject>().FirstOrDefault(p => !string.IsNullOrEmpty(pId) && (string)p["profileId"] == pId);
            if (match != null)
            {
                match["availableModels"] = ids;
                AgentSettings.SaveProfiles(profiles);
            }
            target["availableModels"] = ids;
        }
        private async Task RefreshProfileModelsQuietly(JObject target)
        {
            if (target == null || runtime?.Running != true) return;
            try
            {
                var reply = await runtime.Request("discover_models", new JObject { ["model"] = target });
                if ((bool?)reply["success"] == true && reply["result"]?["models"] is JArray discovered && discovered.Count > 0)
                    SaveDiscoveredModelsToProfile(target, discovered);
            }
            catch { }
        }
        private async Task ApplyModel(JObject next, string customStatus = null)
        {
            var wasBusy = busy;
            var previousModel = model;
            try {
                var existing = AgentSettings.ReadProfiles().OfType<JObject>().FirstOrDefault(p => (string)p["profileId"] == (string)next["profileId"]);
                if (next["availableModels"] == null && existing?["availableModels"] is JArray cached)
                    next["availableModels"] = cached.DeepClone();
                AgentSettings.SaveModel(next); model = next; UpdateButtons();
                if (wasBusy)
                {
                    status.Text = (customStatus ?? ("已选择 " + (string)next["modelId"])) + "，将在下一轮生效";
                    return;
                }
                if (runtime?.Running == true)
                {
                    status.Text = "正在切换…";
                    await ConfigureModel(next);
                }
                status.Text = customStatus ?? ("模型已切换为 " + (string)next["modelId"]);
                if ((next["availableModels"] as JArray)?.Count == null) _ = RefreshProfileModelsQuietly((JObject)next.DeepClone());
            }
            catch (Exception error)
            {
                if (previousModel != null) { model = previousModel; AgentSettings.SaveModel(previousModel); UpdateButtons(); }
                DisplayError(error);
            }
        }
    }

    internal sealed class ModelProfilesDialog : Form
    {
        private readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed };
        private readonly JArray profiles = AgentSettings.ReadProfiles();
        internal JObject Selected => list.SelectedIndex < 0 ? new JObject() : (JObject)profiles[list.SelectedIndex];
        internal ModelProfilesDialog()
        {
            Text = "管理已配置服务"; Font = SystemFonts.MessageBoxFont; ClientSize = new Size(460, 340); AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = MinimizeBox = false; Padding = new Padding(12);
            list.ItemHeight = Font.Height + 18;
            list.DrawItem += DrawProfileItem;
            var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
            var edit = new Button { Text = "编辑…", AutoSize = true }; var add = new Button { Text = "＋ 添加模型…", AutoSize = true }; var remove = new Button { Text = "移除配置", AutoSize = true }; var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
            edit.Click += (_, e) => { if (list.SelectedIndex >= 0) DialogResult = DialogResult.OK; };
            list.DoubleClick += (_, e) => { if (list.SelectedIndex >= 0) DialogResult = DialogResult.OK; };
            add.Click += (_, e) => { list.SelectedIndex = -1; DialogResult = DialogResult.OK; };
            remove.Click += (_, e) => { if (list.SelectedIndex < 0) return; profiles.RemoveAt(list.SelectedIndex); AgentSettings.SaveProfiles(profiles); Populate(); };
            commands.Controls.AddRange(new Control[] { edit, add, remove, close }); Controls.Add(list); Controls.Add(commands); Populate(); CancelButton = close;
        }
        private void DrawProfileItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= profiles.Count) return;
            var item = profiles[e.Index] as JObject;
            var selected = (e.State & DrawItemState.Selected) != 0;
            e.Graphics.FillRectangle(selected ? SystemBrushes.Highlight : SystemBrushes.Window, e.Bounds);
            var textColor = selected ? SystemColors.HighlightText : SystemColors.WindowText;
            var subColor = selected ? SystemColors.HighlightText : Color.FromArgb(16, 185, 129);
            var name = (string)item?["profileName"] ?? (string)item?["provider"] ?? (string)item?["modelId"] ?? "未命名";
            var modelId = (string)item?["modelId"] ?? "";
            var count = (item?["availableModels"] as JArray)?.Count ?? 0;
            var leftText = name + (string.IsNullOrEmpty(modelId) ? "" : " · " + modelId) + (count > 1 ? $" ({count}个模型)" : "");
            var editW = 54;
            var statusText = "● 已配置";
            var statusW = TextRenderer.MeasureText(statusText, Font).Width + 8;
            var leftRect = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top, Math.Max(40, e.Bounds.Width - editW - statusW - 18), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, leftText, Font, leftRect, textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, statusText, Font, new Rectangle(leftRect.Right + 4, e.Bounds.Top, statusW, e.Bounds.Height), subColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            var btnRect = new Rectangle(e.Bounds.Right - editW - 6, e.Bounds.Top + 4, editW, e.Bounds.Height - 8);
            using (var pen = new Pen(selected ? SystemColors.HighlightText : SystemColors.ControlDark)) e.Graphics.DrawRectangle(pen, btnRect);
            TextRenderer.DrawText(e.Graphics, "编辑", Font, btnRect, textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }
        private void Populate() { list.Items.Clear(); foreach (var item in profiles) list.Items.Add(((string)item["profileName"] ?? (string)item["modelId"]) + " · " + (string)item["modelId"]); }
    }
}
