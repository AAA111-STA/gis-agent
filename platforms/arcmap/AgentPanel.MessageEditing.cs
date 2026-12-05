using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private JObject messageEdit;
        private string draftBeforeEdit;
        private void BeginSentMessageEdit(int ordinal, string text)
        {
            if (busy) { status.Text = "请先停止当前任务，再编辑消息。"; return; }
            var messages = (conversation?["messages"] as JArray ?? new JArray()).OfType<JObject>().Where(item => (string)item["role"] == "你" || (string)item["role"] == "user").ToArray();
            if (ordinal < 0 || ordinal >= messages.Length) return;
            var original = messages[ordinal]; var role = (string)original["role"];
            if (role != "你" && role != "user") return;
            if (messageEdit == null) draftBeforeEdit = input.Text;
            if (original["messageId"] == null) original["messageId"] = Guid.NewGuid().ToString("N");
            messageEdit = new JObject { ["conversationId"] = conversation["id"]?.DeepClone(), ["originalMessageId"] = original["messageId"]?.DeepClone(),
                ["previousText"] = text.Length <= 2000 ? text : text.Substring(0, 2000), ["previousTextTruncated"] = text.Length > 2000,
                ["policy"] = "The corrected request supersedes the earlier request. Preserve real previous effects and tool records; inspect existing files/layers before continuing. Editing is not rollback or permission to repeat completed operations." };
            input.Text = text; input.SelectionStart = input.TextLength; input.Focus();
            status.Text = "修改后按 Enter 重新发送"; UpdateButtons(); SaveConversation();
        }
        private void CancelSentMessageEdit(bool restoreDraft = true)
        {
            if (messageEdit == null) return;
            messageEdit = null;
            if (restoreDraft) { input.Text = draftBeforeEdit ?? ""; input.SelectionStart = input.TextLength; input.Focus(); }
            draftBeforeEdit = null; status.Text = ""; UpdateFollowUpControls();
        }
        private void PasteConversationText()
        {
            if (input.ReadOnly) { status.Text = "连接准备好后可粘贴文字。"; return; }
            // Use the native editor clipboard path, including its text/length handling,
            // instead of re-reading the clipboard via an OLE DataObject during focus changes.
            var start = input.SelectionStart; var length = input.SelectionLength;
            input.Focus(); input.Select(start, length); input.Paste();
        }
    }
}
