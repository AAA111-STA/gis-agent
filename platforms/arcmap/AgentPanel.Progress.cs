using System;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private JObject inferenceProgress;
        private string lastMilestone;
        private static bool InternalProgress(string message) => message == "尚未取得有效答复或执行记录，正在尝试恢复…";
        private void ShowInferenceProgress(JObject value)
        {
            inferenceProgress = (JObject)value.DeepClone();
            if (receivingText || activeTools.Count > 0 || gisExecuting) return;
            var stage = (string)value["stage"] ?? "waiting"; var afterTool = (bool?)value["afterTool"] == true;
            var caption = stage == "reasoning" ? (afterTool ? "模型正在根据工具结果分析下一步…" : "模型正在分析请求…")
                : stage == "selecting_tool" ? "模型正在准备调用工具…"
                : stage == "responding" ? "正在生成答复…" : afterTool ? "正在等待模型处理工具结果…" : "正在等待模型响应…";
            var elapsed = Math.Max(0, (long?)value["elapsedMs"] ?? 0) / 1000;
            var seconds = elapsed < 60 ? elapsed + "秒" : elapsed / 60 + "分" + elapsed % 60 + "秒";
            var tokens = (long?)currentMetrics?["outputTokens"] ?? 0;
            var hitPct = (double?)currentMetrics?["loopStats"]?["cacheHitRatePct"];
            var cache = hitPct.HasValue ? " · 缓存命中 " + hitPct.Value.ToString("0.#") + "%"
                : ((bool?)currentMetrics?["local"] == true ? " · 缓存命中未上报" : "");
            var counts = tokens > 0 ? " · 本轮" + ((string)currentMetrics?["precision"] == "reported" ? "" : "约") + tokens.ToString("N0") + " tokens" : "";
            transcript.SetTurnStatus(caption + " · " + seconds + counts + cache);
        }
        private void RecordProgress(string message)
        {
            if (string.IsNullOrWhiteSpace(message) || InternalProgress(message) || !busy && runId == null) return;
            transcript.SetTurnStatus(message);
            if (message == lastMilestone) return; lastMilestone = message;
            transcript.AppendProgress(message);
            ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "progress", ["text"] = message, ["observedUtc"] = DateTime.UtcNow.ToString("O") });
        }
    }
}
