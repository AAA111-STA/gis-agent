using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using IApplication = ESRI.ArcGIS.Framework.IApplication;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private IApplication hostApplication;
        private readonly List<Form> sideChats = new List<Form>();
        private void AddQuotedText(string text)
        {
            if (input.ReadOnly) { status.Text = "正在准备连接，稍后可添加引用。"; return; }
            var quote = string.Join(Environment.NewLine, text.Replace("\r\n", "\n").Split('\n').Select(line => "> " + line));
            if (quote.Length + input.TextLength + 4 > input.MaxLength) { status.Text = "选中文字过长，请缩小引用范围；原草稿已保留。"; return; }
            if (input.TextLength > 0) input.AppendText(Environment.NewLine + Environment.NewLine);
            input.AppendText(quote + Environment.NewLine + Environment.NewLine); input.SelectionStart = input.TextLength; input.Focus();
        }
        private void OpenSideChat(string text)
        {
            if (hostApplication == null) return;
            var area = Screen.FromControl(this).WorkingArea; var origin = PointToScreen(Point.Empty);
            var form = new Form { Text = "围绕选中文字提问", StartPosition = FormStartPosition.Manual, FormBorderStyle = FormBorderStyle.SizableToolWindow,
                ClientSize = new Size(355, Math.Min(720, area.Height - 80)), MinimumSize = new Size(280, 480), ShowInTaskbar = false };
            form.Location = new Point(Math.Max(area.Left, origin.X - form.Width - 10), Math.Max(area.Top, Math.Min(origin.Y, area.Bottom - form.Height)));
            var chat = new AgentPanel(hostApplication) { Dock = DockStyle.Fill }; form.Controls.Add(chat);
            sideChats.Add(form); form.FormClosed += (_, e) => sideChats.Remove(form);
            form.Show(this); chat.AddQuotedText(text);
        }
    }
}
