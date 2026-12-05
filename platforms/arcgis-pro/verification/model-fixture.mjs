import { createServer } from "node:http";
import { appendFileSync } from "node:fs";
import { join } from "node:path";

const [root, port] = process.argv.slice(2);
const input = join(root, "source", "fixture_wgs84.tif");
const projected = join(root, "projected_utm48.tif");
const copy = join(root, "copied_utm48.tif");
const database = join(root, "agent_test.gdb");

const steps = [
  ["gis_project_context", {}],
  ["gis_list_research_files", { query: "research-result", limit: 5 }],
  ["gis_list_geodatabase", { path: database }],
  ["gis_find_tools", { query: "ProjectRaster" }],
  ["gis_describe_tool", { tool: "management.ProjectRaster" }],
  ["gis_run_tool", { tool: "management.ProjectRaster", values: [input, projected, { wkid: 32648 }, "NEAREST", "250"], addOutputsToMap: true }],
  ["gis_describe_dataset", { path: projected }],
  ["gis_describe_tool", { tool: "management.CopyRaster" }],
  ["gis_run_tool", { tool: "management.CopyRaster", values: [projected, copy], addOutputsToMap: true }],
  ["gis_describe_dataset", { path: copy }],
  ["gis_project_context", {}]
];

function completion(response, delta, finishReason) {
  response.writeHead(200, { "content-type": "text/event-stream" });
  const chunk = (delta, finish_reason) => ({
    id: "chatcmpl-native-fixture", object: "chat.completion.chunk", created: 1, model: "fixture-pro",
    choices: [{ index: 0, delta, finish_reason }]
  });
  response.write("data: " + JSON.stringify(chunk({ role: "assistant", ...delta }, null)) + "\n\n");
  response.write("data: " + JSON.stringify(chunk({}, finishReason)) + "\n\n");
  response.end("data: [DONE]\n\n");
}

createServer(async (request, response) => {
  if (request.url !== "/v1/chat/completions" || request.method !== "POST") {
    response.writeHead(404).end();
    return;
  }
  const chunks = [];
  for await (const chunk of request) chunks.push(chunk);
  const data = JSON.parse(Buffer.concat(chunks));
  const recentUser = data.messages.findLastIndex(message => message.role === "user");
  const replies = data.messages.slice(recentUser + 1).filter(message => message.role === "tool");
  const index = replies.length;
  if (data.messages[recentUser]?.content?.includes("停止测试")) return;
  const last = replies.at(-1);
  appendFileSync(join(root, "native-full-chain.jsonl"), JSON.stringify({
    index, path: request.url,
    authorizationHeaderPresent: Boolean(request.headers.authorization),
    model: data.model, tool: steps[index - 1]?.[0], result: last?.content
  }) + "\n");
  if (last && /"error"\s*:/.test(last.content)) {
    completion(response, { content: "测试流程在步骤 " + index + " 收到宿主错误，请展开参数与结果。" }, "stop");
  } else if (index < steps.length) {
    const [name, args] = steps[index];
    completion(response, {
      tool_calls: [{ index: 0, id: "fixture-" + index, type: "function", function: { name, arguments: JSON.stringify(args) } }]
    }, "tool_calls");
  } else {
    completion(response, { content: "ArcGIS Pro 原生测试流程已完成。已识别工程、研究结果文件和地理数据库，并完成栅格重投影、结果核验及复制。" }, "stop");
  }
}).listen(Number(port), "127.0.0.1", () => console.log("fixture listening on " + port));
