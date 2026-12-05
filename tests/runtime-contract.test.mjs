import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { EventEmitter, once } from "node:events";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { setTimeout as delay } from "node:timers/promises";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { test } from "node:test";

const entry = process.env.GIS_AGENT_TEST_ENTRY;
assert.ok(entry, "Set GIS_AGENT_TEST_ENTRY to the GIS Agent JSONL runtime entry file.");
const runtimeEntry = resolve(entry);
const modelId = "gis-release-test";
const apiKey = "gis-release-fixture-key";
const toolName = "test_project_raster";
const toolArguments = { crs: "EPSG:32648" };
const alternateTool = "test_check_raster";
const textWithSeparators = "第一段\u2028第二段\u2029第三段";

async function startRuntime(t, waitMs = 18_000) {
  const scratch = await mkdtemp(join(tmpdir(), "gis-agent-contract-"));
  const child = spawn(process.execPath, [runtimeEntry], {
    cwd: dirname(runtimeEntry),
    env: { ...process.env, MONSTER_HERO_HOME: scratch },
    stdio: ["pipe", "pipe", "pipe"],
    windowsHide: true,
  });
  let stderr = "";
  let failure;
  let nextId = 0;
  const messages = [];
  const updates = new EventEmitter();
  const closed = new Promise((resolveClose) => {
    child.on("close", (code, signal) => resolveClose({ code, signal }));
  });
  child.on("error", (error) => {
    failure = error;
    updates.emit("message");
  });
  child.stderr.setEncoding("utf8");
  child.stderr.on("data", (data) => {
    stderr = (stderr + data).slice(-2000);
  });
  function readRecord(line) {
    try {
      const value = JSON.parse(line);
      assert.ok(value && (value.type === "response" || value.type === "event"));
      if (value.type === "response") {
        assert.equal(typeof value.id, "string");
        assert.equal(typeof value.success, "boolean");
      } else {
        assert.equal(typeof value.event, "string");
      }
      messages.push(value);
    } catch (error) {
      failure = new Error("stdout contains a record outside the JSONL contract", { cause: error });
    }
    updates.emit("message");
  }
  let buffer = "";
  child.stdout.setEncoding("utf8");
  child.stdout.on("data", (chunk) => {
    const records = (buffer + chunk).split("\n");
    buffer = records.pop();
    for (const line of records) readRecord(line);
  });
  closed.then(() => updates.emit("message"));
  t.after(async () => {
    child.stdin.destroy();
    if (child.exitCode === null && child.signalCode === null) child.kill();
    await closed;
    await rm(scratch, { recursive: true, force: true });
  });

  async function waitFor(predicate, start, label) {
    const deadline = AbortSignal.timeout(waitMs);
    try {
      while (true) {
        if (failure) throw failure;
        const match = messages.slice(start).find(predicate);
        if (match) return match;
        if (child.exitCode !== null || child.signalCode !== null) {
          throw new Error(`Runtime exited waiting for ${label}`);
        }
        await once(updates, "message", { signal: deadline });
      }
    } catch (error) {
      const traffic = messages.slice(start).map((message) => message.event ?? message.id);
      throw new Error(`${label}: ${error.message}; messages=${traffic.join(", ")}; stderr=${stderr}`, {
        cause: error,
      });
    }
  }

  return {
    mark: () => messages.length,
    since: (start) => messages.slice(start),
    event: (event, start = 0, matches = () => true) =>
      waitFor((message) => message.event === event && matches(message), start, event),
    async command(type, fields = {}, expectedSuccess = true) {
      const start = messages.length;
      const id = `release-${++nextId}`;
      child.stdin.write(JSON.stringify({ type, id, ...fields }) + "\n");
      const reply = await waitFor((message) => message.type === "response" && message.id === id, start, type);
      assert.equal(reply.success, expectedSuccess, JSON.stringify(reply.error));
      return reply;
    },
    async shutdown() {
      await this.command("shutdown");
      child.stdin.end();
      const result = await Promise.race([closed, delay(4_000, null, { ref: false })]);
      assert.deepEqual(result, { code: 0, signal: null });
      assert.equal(buffer, "", "stdout must end with a newline");
      if (failure) throw failure;
    },
    scratch,
  };
}

async function startModelFixture(t) {
  const requests = [];
  const server = createServer(async (request, response) => {
    try {
      const chunks = [];
      for await (const chunk of request) chunks.push(chunk);
      assert.equal(request.method, "POST");
      assert.equal(request.url, "/v1/chat/completions");
      assert.equal(request.headers.authorization, `Bearer ${apiKey}`);
      const body = JSON.parse(Buffer.concat(chunks).toString("utf8"));
      assert.equal(body.model, modelId);
      assert.equal(body.stream, true);
      requests.push(body);
      // Harness can append scoped context reminders after the submitted user message.
      const userText = JSON.stringify(body.messages.filter((item) => item.role === "user").map((item) => item.content));
      const wantsTool = /重投影/.test(userText);
      const toolsCompleted = body.messages.filter((item) => item.role === "tool").length;
      const stages = /两步/.test(userText) ? 2 : 1;
      response.writeHead(200, { "content-type": "text/event-stream" });
      const send = (delta, finishReason = null) => {
        const chunk = {
          id: "chatcmpl-gis-fixture",
          object: "chat.completion.chunk",
          created: 1,
          model: modelId,
          choices: [{ index: 0, delta, finish_reason: finishReason }],
        };
        response.write(`data: ${JSON.stringify(chunk)}\n\n`);
      };
      send({ role: "assistant" });
      if (wantsTool && toolsCompleted < stages) {
        const name = toolsCompleted === 0 ? toolName : alternateTool;
        send({
          tool_calls: [{
            index: 0,
            id: `call_gis_fixture_${toolsCompleted}`,
            type: "function",
            function: { name, arguments: JSON.stringify(toolArguments) },
          }],
        });
        send({}, "tool_calls");
      } else {
        send({ content: userText.includes(textWithSeparators) ? textWithSeparators : "分析完成" });
        send({}, "stop");
      }
      response.end("data: [DONE]\n\n");
    } catch (error) {
      if (!response.headersSent) response.writeHead(400, { "content-type": "application/json" });
      response.end(JSON.stringify({ error: { message: error.message } }));
    }
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  t.after(() => new Promise((resolveClose) => {
    server.close(resolveClose);
    server.closeAllConnections();
  }));
  return { requests, baseUrl: `http://127.0.0.1:${server.address().port}/v1` };
}

async function initialize(runtime, host = "qgis") {
  await runtime.command("initialize", {
    host: { application: host, version: "release-test" },
    permissions: { mode: "full", root: runtime.scratch },
    project: {
      projectFile: join(runtime.scratch, "测试工程.qgz"),
      researchRoot: runtime.scratch,
      geodatabases: [],
    },
    tools: [toolName, alternateTool].map((name) => ({
      name,
      description: name === toolName ? "Project the test raster." : "Check the projected raster.",
      parameters: {
        type: "object",
        properties: { crs: { type: "string" } },
        required: ["crs"],
        additionalProperties: false,
      },
    })),
  });
  const ready = await runtime.event("ready");
  if (process.env.GIS_AGENT_EXPECT_AGENT_SOURCE_COMMIT) {
    assert.equal(ready.revision, process.env.GIS_AGENT_EXPECT_AGENT_SOURCE_COMMIT);
  }
}

async function configure(runtime, fixture) {
  await runtime.command("configure_model", {
    model: {
      provider: "openai",
      modelId,
      baseUrl: fixture.baseUrl,
      apiKey,
      api: "openai-completions",
    },
  });
}

test("all three hosts can initialize and shut down with correlated responses", async (t) => {
  for (const host of ["arcmap", "arcgis_pro", "qgis"]) {
    await t.test(host, async (hostTest) => {
      const runtime = await startRuntime(hostTest);
      await initialize(runtime, host);
      await runtime.command("release_test_unknown", {}, false);
      await runtime.shutdown();
    });
  }
});

test("Harness streams via a configured endpoint, returns a host tool result and resets the conversation", async (t) => {
  const fixture = await startModelFixture(t);
  const runtime = await startRuntime(t);
  await initialize(runtime);
  await configure(runtime, fixture);

  const start = runtime.mark();
  await runtime.command("prompt", { text: "请重投影测试栅格" });
  await runtime.event("run_start", start);
  const call = await runtime.event("tool_call", start);
  assert.equal(typeof call.callId, "string");
  assert.equal(call.name, toolName);
  assert.deepEqual(call.arguments, toolArguments);
  await runtime.command("tool_result", {
    callId: call.callId,
    result: { path: "result_utm48n.tif", crs: toolArguments.crs },
  });
  await runtime.event("tool_start", start);
  await runtime.event("tool_end", start);
  assert.ok((await runtime.event("message_delta", start)).text.length > 0);
  assert.equal((await runtime.event("message_complete", start)).text, "分析完成");
  await runtime.event("run_end", start);
  assert.ok(fixture.requests[0].tools.some((tool) => tool.function.name === toolName));
  const result = fixture.requests[1].messages.find((message) => message.role === "tool");
  assert.match(JSON.stringify(result), /result_utm48n\.tif/);

  await runtime.command("new_session");
  const second = runtime.mark();
  await runtime.command("prompt", { text: "新任务，请回复状态。" });
  assert.equal((await runtime.event("message_complete", second)).text, "分析完成");
  await runtime.event("run_end", second);
  assert.ok(!fixture.requests.at(-1).messages.some((message) => message.role === "tool"));
  await runtime.shutdown();
});

test("a failed first GIS tool result reaches Harness, which runs a second host tool", async (t) => {
  const fixture = await startModelFixture(t);
  const runtime = await startRuntime(t);
  await initialize(runtime);
  await configure(runtime, fixture);
  const start = runtime.mark();
  await runtime.command("prompt", { text: "运行两步栅格重投影" });
  const firstCall = await runtime.event("tool_call", start);
  assert.equal(firstCall.name, toolName);
  const afterFirstCall = runtime.mark();
  await runtime.command("tool_result", {
    callId: firstCall.callId, result: { message: "测试：输出路径不存在" }, isError: true,
  });
  const failure = await runtime.event("tool_end", afterFirstCall);
  assert.equal(failure.callId, firstCall.callId);
  assert.equal(failure.isError, true);
  const nextCall = await runtime.event("tool_call", afterFirstCall);
  assert.equal(nextCall.name, alternateTool);
  assert.notEqual(nextCall.callId, firstCall.callId);
  const afterNextCall = runtime.mark();
  await runtime.command("tool_result", {
    callId: nextCall.callId, result: { verified: true, crs: toolArguments.crs },
  });
  const recovered = await runtime.event("tool_end", afterNextCall);
  assert.equal(recovered.callId, nextCall.callId);
  assert.equal(recovered.isError, false);
  assert.equal((await runtime.event("run_end", start)).success, true);
  assert.match(JSON.stringify(fixture.requests[1].messages), /输出路径不存在/);
  assert.match(JSON.stringify(fixture.requests[2].messages), /verified/);
  await runtime.shutdown();
});

test("abort interrupts a pending host tool and new_session accepts Chinese JSONL with U+2028/U+2029", async (t) => {
  const fixture = await startModelFixture(t);
  const runtime = await startRuntime(t);
  await initialize(runtime);
  await configure(runtime, fixture);
  const start = runtime.mark();
  await runtime.command("prompt", { text: "请重投影，待取消。" });
  const call = await runtime.event("tool_call", start);
  await runtime.command("new_session", {}, false);
  await runtime.command("abort");
  const ended = await runtime.event("run_end", start);
  assert.equal(ended.aborted, true);
  assert.equal(ended.success, false);
  const late = await runtime.command("tool_result", { callId: call.callId, result: { late: true } });
  assert.equal(late.result.ignored, true);
  await runtime.command("new_session");
  const second = runtime.mark();
  await runtime.command("prompt", { text: textWithSeparators, context: { note: textWithSeparators } });
  assert.equal((await runtime.event("message_complete", second)).text, textWithSeparators);
  assert.equal((await runtime.event("run_end", second)).success, true);
  const latestRequest = JSON.stringify(fixture.requests.at(-1).messages);
  assert.ok(latestRequest.includes(textWithSeparators));
  assert.ok(!latestRequest.includes("待取消"));
  await runtime.shutdown();
});

const realBaseUrl = process.env.GIS_AGENT_TEST_REAL_BASE_URL;
const realModelId = process.env.GIS_AGENT_TEST_REAL_MODEL;
if (realBaseUrl && realModelId) {
  test("real model distinguishes greetings, GIS questions and GIS work in one ArcMap session", async (t) => {
    const runtime = await startRuntime(t, 180_000);
    await initialize(runtime, "arcmap");
    const provider = process.env.GIS_AGENT_TEST_REAL_PROVIDER || "openai";
    await runtime.command("configure_model", {
      model: {
        provider,
        modelId: realModelId,
        baseUrl: realBaseUrl,
        apiKey: process.env.GIS_AGENT_TEST_REAL_API_KEY || "",
        api: "openai-completions",
      },
    });
    const evidence = [];
    const directReply = realModelId.startsWith("qwen3") ? "/no_think " : "";
    const toolEvents = (start) => runtime.since(start).filter((message) => /^tool_/.test(message.event));
    for (const [kind, prompt] of [
      ["greeting", "你好"],
      ["concept", "ArcMap 中 WGS 84 和 UTM 的主要区别是什么？只解释概念。"],
    ]) {
      const start = runtime.mark();
      await runtime.command("prompt", { text: prompt });
      assert.equal((await runtime.event("run_end", start)).success, true);
      const reply = await runtime.event("message_complete", start);
      assert.ok(reply.text.trim().length > 0);
      assert.deepEqual(toolEvents(start), [], `${kind} invoked GIS tools`);
      if (kind === "concept") {
        assert.match(reply.text, /WGS\s*84/i);
        assert.match(reply.text, /UTM/i);
      }
      evidence.push({ kind, prompt, reply: reply.text, toolEvents: toolEvents(start) });
    }

    const start = runtime.mark();
    const prompt = "Call test_project_raster exactly once with crs EPSG:32648. Read the token from its result and repeat the token verbatim in your final answer.";
    await runtime.command("prompt", {
      text: directReply + prompt,
    });
    const call = await runtime.event("tool_call", start);
    assert.equal(call.name, toolName);
    assert.deepEqual(call.arguments, toolArguments);
    await runtime.command("tool_result", {
      callId: call.callId, result: { token: "release-raster-check-ok" },
    });
    assert.equal((await runtime.event("run_end", start)).success, true);
    const reply = await runtime.event("message_complete", start, ({ text }) => text.includes("release-raster-check-ok"));
    assert.deepEqual(toolEvents(start).filter((message) => message.event === "tool_call"), [call]);
    evidence.push({ kind: "gis-task", prompt, reply: reply.text, toolEvents: toolEvents(start) });
    const evidencePath = process.env.GIS_AGENT_TEST_INTENT_EVIDENCE;
    if (evidencePath) {
      await writeFile(evidencePath, JSON.stringify({ provider, model: realModelId, evidence }, null, 2) + "\n", "utf8");
    }
    await runtime.shutdown();
  });
}
