using System;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class SettingsDialog
    {
        private readonly ComboBox networkMode = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox networkProxy = new TextBox { Dock = DockStyle.Top, AccessibleName = "HTTP代理地址" };
        private JObject NetworkValue => NetworkSettings.Validate(new JObject { ["mode"] = new[] { "system", "direct", "proxy" }[Math.Max(0, networkMode.SelectedIndex)], ["proxy"] = networkProxy.Text });
        private void InitializeNetwork(TableLayoutPanel page, JObject preferences)
        {
            Section(page, "智能体联网"); networkMode.Items.AddRange(new object[] { "跟随系统与环境设置", "直接连接", "自定义HTTP代理" });
            var settings = preferences["network"] as JObject;
            networkMode.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "system", "direct", "proxy" }, (string)settings?["mode"] ?? "system"));
            networkProxy.Text = (string)settings?["proxy"] ?? ""; networkProxy.Enabled = networkMode.SelectedIndex == 2;
            networkMode.SelectedIndexChanged += (_, e) => networkProxy.Enabled = networkMode.SelectedIndex == 2;
            Add(page, networkMode); Add(page, networkProxy); Add(page, Note("影响模型和智能体的联网工具。本机模型地址绕过代理。修改后在下一次连接生效；代理需由本机已有的软件提供。"));
        }
    }
}
