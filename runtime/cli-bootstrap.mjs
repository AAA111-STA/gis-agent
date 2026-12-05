// Launch the user's installed CLI with an instance-local GIS tool connection.
// No model SDK or private subscription endpoint is used here.
import { readFileSync, existsSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve, extname } from 'node:path';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const packages = { codex: '@openai/codex', claude: '@anthropic-ai/claude-code', gemini: '@google/gemini-cli', dsh: '@deepseek-ai/dsh' };
export function launchPlan({ agent, entry, directory, node, bridge, pipe, useEnvProxy = false }) {
  if (!Object.hasOwn(packages, agent) || !existsSync(entry) || !existsSync(node) || !existsSync(bridge)) throw new Error('The selected CLI or GIS runtime entry is unavailable.');
  let command = resolve(entry), args = [];
  if (['.cmd', '.ps1', '.bat'].includes(extname(command).toLowerCase())) {
    const folder = join(dirname(command), 'node_modules', ...packages[agent].split('/'));
    if (!existsSync(join(folder, 'package.json'))) throw new Error('This custom script is not a standard npm CLI launcher. Choose its actual executable or JavaScript entry.');
    const metadata = JSON.parse(readFileSync(join(folder, 'package.json'), 'utf8'));
    const bin = typeof metadata.bin === 'string' ? metadata.bin : metadata.bin?.[agent];
    if (!bin) throw new Error('The installed package has no matching CLI entry.');
    command = resolve(folder, bin);
  }
  if (['.js', '.mjs', '.cjs'].includes(extname(command).toLowerCase())) { args.push(command); command = node; }
  if (!existsSync(command) || (args.length && !existsSync(args[0]))) throw new Error('The installed CLI binary is missing. Repair that CLI installation.');
  const server = { command: node, args: [bridge], env: { GIS_AGENT_PIPE: pipe } };
  if (agent === 'codex') args.push('-c', 'mcp_servers.gis_agent.command=' + JSON.stringify(node), '-c', 'mcp_servers.gis_agent.args=' + JSON.stringify([bridge]), '-c', 'mcp_servers.gis_agent.env.GIS_AGENT_PIPE=' + JSON.stringify(pipe), '-c', 'mcp_servers.gis_agent.tool_timeout_sec=900');
  if (agent === 'claude') { mkdirSync(directory, { recursive: true }); const config = join(directory, 'claude-mcp.json'); writeFileSync(config, JSON.stringify({ mcpServers: { gis_agent: { type: 'stdio', ...server } } }, null, 2)); args.push('--mcp-config', config); }
  if (agent === 'dsh') args.push('web', '--no-open');
  if (command === node && useEnvProxy) args.unshift('--use-env-proxy');
  return { command, args, server };
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const args = process.argv.slice(2), get = key => args[args.indexOf(key) + 1];
  try {
    const plan = launchPlan({ agent: get('--agent'), entry: get('--entry'), directory: get('--session'), node: process.execPath, bridge: process.env.GIS_AGENT_MCP_ENTRY, pipe: process.env.GIS_AGENT_PIPE, useEnvProxy: process.execArgv.includes('--use-env-proxy') });
    const child = spawn(plan.command, [...plan.args, ...args.slice(args.indexOf('--') >= 0 ? args.indexOf('--') + 1 : args.length)], { stdio: 'inherit', env: process.env });
    child.once('error', error => { process.stderr.write('智能体启动失败：' + error.message + '\n'); process.exitCode = 1; });
    child.once('exit', code => { process.exitCode = code ?? 1; });
    process.on('SIGINT', () => {}); // The ConPTY also delivers Ctrl+C to its CLI child.
  } catch (error) { process.stderr.write(error.message + '\n'); process.exitCode = 1; }
}
