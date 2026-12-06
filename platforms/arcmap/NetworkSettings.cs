using System;
using System.Diagnostics;
using System.Net;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class NetworkSettings
    {
        /// <summary>当前进程实际生效的网络方式，用于错误提示与诊断，避免“填了代理却没启用”无从判断。</summary>
        internal static string CurrentDescription { get; private set; } = "";

        internal static JObject Validate(JObject value)
        {
            var mode = (string)value?["mode"] ?? "system";
            if (mode != "system" && mode != "direct" && mode != "proxy") throw new InvalidOperationException("请选择有效的网络连接方式。");
            var result = new JObject { ["mode"] = mode };
            if (mode == "proxy") {
                var address = ((string)value["proxy"] ?? "").Trim();
                if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
                    throw new InvalidOperationException("请填写HTTP(S)代理地址与端口，例如http://127.0.0.1:7890；不要在地址中包含用户名、密码或路径。");
                result["proxy"] = uri.GetLeftPart(UriPartial.Authority);
            }
            return result;
        }
        internal static void Configure(ProcessStartInfo start)
        {
            var settings = Validate(AgentSettings.ReadPreferences()["network"] as JObject); var mode = (string)settings["mode"];
            if (mode == "direct") {
                foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy", "NODE_USE_ENV_PROXY" }) start.EnvironmentVariables.Remove(key);
                // 填了代理地址却停在直连，是最容易被误判成“服务商挂了”的情形，必须显式说明。
                CurrentDescription = string.IsNullOrEmpty((string)settings["proxy"])
                    ? "当前为直连模式。"
                    : "当前为直连模式，已填写的代理 " + (string)settings["proxy"] + " 并未启用；若该地址是访问模型服务所必需的，请把网络方式改为“代理”。";
                return;
            }
            var address = mode == "proxy" ? (string)settings["proxy"] : null;
            if (mode == "system" && string.IsNullOrEmpty(start.EnvironmentVariables["HTTPS_PROXY"]) && string.IsNullOrEmpty(start.EnvironmentVariables["HTTP_PROXY"]) && string.IsNullOrEmpty(start.EnvironmentVariables["https_proxy"]) && string.IsNullOrEmpty(start.EnvironmentVariables["http_proxy"])) {
                var target = new Uri("https://www.bing.com"); var proxy = WebRequest.GetSystemWebProxy()?.GetProxy(target);
                if (proxy != null && proxy != target) address = proxy.GetLeftPart(UriPartial.Authority);
            }
            if (address != null) { foreach (var key in new[] { "HTTPS_PROXY", "HTTP_PROXY", "https_proxy", "http_proxy" }) start.EnvironmentVariables[key] = address; }
            if (!string.IsNullOrEmpty(start.EnvironmentVariables["HTTPS_PROXY"]) || !string.IsNullOrEmpty(start.EnvironmentVariables["HTTP_PROXY"]) || !string.IsNullOrEmpty(start.EnvironmentVariables["https_proxy"]) || !string.IsNullOrEmpty(start.EnvironmentVariables["http_proxy"])) {
                using (var check = new Process { StartInfo = new ProcessStartInfo(start.FileName, "--help") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } }) {
                    check.Start(); var readHelp = check.StandardOutput.ReadToEndAsync();
                    if (!check.WaitForExit(5000)) { check.Kill(); throw new InvalidOperationException("Node代理能力检测超时，请检查运行组件。"); }
                    if (!readHelp.GetAwaiter().GetResult().Contains("--use-env-proxy")) throw new InvalidOperationException("当前Node不支持代理连接，请选择插件安装包附带的Node运行组件。");
                }
                start.Arguments = "--use-env-proxy " + start.Arguments;
                var exclusions = start.EnvironmentVariables["NO_PROXY"] ?? start.EnvironmentVariables["no_proxy"] ?? "";
                var bypass = exclusions + (exclusions.Length == 0 ? "" : ",") + "localhost,127.0.0.1,::1";
                start.EnvironmentVariables["NO_PROXY"] = start.EnvironmentVariables["no_proxy"] = bypass;
            }
            CurrentDescription = mode == "proxy"
                ? "当前经代理 " + address + " 连接模型服务。"
                : (address != null ? "当前跟随系统代理 " + address + "。" : "当前跟随系统代理，但未检测到可用的系统代理设置。");
        }
    }
}
