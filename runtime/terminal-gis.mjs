// Standard stdio MCP adapter for a user-started CLI. GIS Agent remains the product;
// MCP is the interoperable tool transport to its live, private ArcMap bridge.
import { connect } from 'node:net';
import { StringDecoder } from 'node:string_decoder';
import { randomUUID } from 'node:crypto';
import { Permissions } from './host-tools/permissions.mjs';

const pipe = process.env.GIS_AGENT_PIPE;
if (!/^gis-agent-[a-f0-9]{32}$/.test(pipe ?? '')) throw new Error('Start this connection from the GIS Agent workspace terminal.');
function exchange(message, signal) {
  return new Promise((resolve, reject) => {
    const socket = connect('\\\\.\\pipe\\' + pipe), decoder = new StringDecoder('utf8'); let text = '', finished = false;
    const finish = (error, value) => { if (finished) return; finished = true; clearTimeout(timer); signal?.removeEventListener('abort', abort); socket.destroy(); if (error) reject(error); else resolve(value); };
    const abort = () => finish(new Error('Terminal GIS request cancelled.'));
    const timer = setTimeout(() => finish(new Error('GIS connection timed out; check the ArcMap panel and pending approval.')), 900000);
    signal?.addEventListener('abort', abort, { once: true });
    socket.on('connect', () => socket.write(JSON.stringify(message) + '\n'));
    socket.on('error', error => finish(error)); socket.on('close', () => { if (!finished) finish(new Error('The ArcMap GIS connection closed.')); });
    socket.on('data', chunk => { text += decoder.write(chunk); if (text.length > 16777216) return finish(new Error('GIS response exceeds the connection limit.')); const boundary = text.indexOf('\n'); if (boundary < 0) return; try { const result = JSON.parse(text.slice(0, boundary)); if (result.error) finish(new Error(result.error)); else finish(null, result); } catch (error) { finish(error); } });
    if (signal?.aborted) abort();
  });
}
const running = new Map();
const clientId = randomUUID();
const reply = value => process.stdout.write(JSON.stringify({ jsonrpc: '2.0', ...value }) + '\n');
async function handle(message) {
  const id = message.id;
  if (message.method === 'notifications/cancelled') { running.get(message.params?.requestId)?.abort(); void exchange({ operation: 'cancel', callId: clientId + ':' + message.params?.requestId }).catch(() => {}); return; }
  if (id === undefined) return;
  const controller = new AbortController(); running.set(id, controller);
  try {
    let result;
    if (message.method === 'initialize') result = { protocolVersion: ['2024-11-05', '2025-03-26', '2025-06-18', '2025-11-25'].includes(message.params?.protocolVersion) ? message.params.protocolVersion : '2024-11-05', capabilities: { tools: {} }, serverInfo: { name: 'gis-agent-arcmap', version: '0.2.0' }, instructions: 'These tools operate the currently opened ArcMap project. Read gis_project_context when required; respect approvals and report actual execution results.' };
    else if (message.method === 'ping') result = {};
    else if (message.method === 'tools/list') { const state = await exchange({ operation: 'state' }, controller.signal); result = { tools: state.tools.map(tool => ({ name: tool.name, description: tool.description, inputSchema: tool.parameters })) }; }
    else if (message.method === 'tools/call') {
      try {
        const state = await exchange({ operation: 'state' }, controller.signal), name = message.params?.name, args = message.params?.arguments ?? {};
        if (!state.tools.some(tool => tool.name === name)) throw new Error('Unknown GIS tool.');
        const gate = new Permissions((event, value) => { if (event !== 'approval_request') return;
          void exchange({ operation: 'approve', name, arguments: args, reason: value.reason, revision: state.revision }, controller.signal).then(answer => gate.reply(value.approvalId, answer.allowed === true), () => gate.reply(value.approvalId, false)).catch(() => {});
        });
        gate.configure({ ...state.context.permissions, root: state.context.cwd });
        await gate.authorize(name, args, controller.signal, String(id));
        const actual = await exchange({ operation: 'execute', name, arguments: args, revision: state.revision, callId: clientId + ':' + id }, controller.signal);
        result = { content: [{ type: 'text', text: JSON.stringify(actual) }], isError: false };
      } catch (error) { result = { content: [{ type: 'text', text: error.message }], isError: true }; }
    } else { reply({ id, error: { code: -32601, message: 'Method not found.' } }); return; }
    reply({ id, result });
  } catch (error) { reply({ id, error: { code: -32603, message: error.message } }); }
  finally { running.delete(id); }
}
const decoder = new StringDecoder('utf8'); let buffer = '';
process.stdin.on('data', chunk => {
  buffer += decoder.write(chunk);
  if (buffer.length > 4194304) { process.stderr.write('MCP input exceeds limit.\n'); process.exitCode = 1; process.stdin.destroy(); return; }
  let boundary;
  while ((boundary = buffer.indexOf('\n')) >= 0) {
    const line = buffer.slice(0, boundary); buffer = buffer.slice(boundary + 1);
    if (!line.trim()) continue;
    try { void handle(JSON.parse(line)); }
    catch { reply({ id: null, error: { code: -32700, message: 'Invalid JSON.' } }); }
  }
});
process.stdin.on('end', () => { for (const [id, controller] of running) { controller.abort(); void exchange({ operation: 'cancel', callId: clientId + ':' + id }).catch(() => {}); } });
