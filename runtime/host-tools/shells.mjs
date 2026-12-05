// Discover installed shells and validate the user's native terminal preference.
import { accessSync, constants } from 'node:fs';
import { join, dirname, delimiter, isAbsolute } from 'node:path';
import { spawnSync } from 'node:child_process';

const names = { powershell: 'PowerShell', cmd: 'Command Prompt', 'git-bash': 'Git Bash', wsl: 'WSL' };
let shellCache;
function exists(path) { try { accessSync(path, constants.F_OK); return true; } catch { return false; } }
function onPath(name) { return (process.env.PATH ?? process.env.Path ?? '').split(delimiter).map(path => join(path.replace(/^"|"$/g, ''), name)).find(exists); }
function first(paths) { return paths.filter(Boolean).find(exists); }
export function discoverShells(refresh = false) {
  if (!refresh && shellCache && Date.now() - shellCache.time < 60000) return shellCache.value;
  if (process.platform !== 'win32') return [{ id: 'git-bash', name: 'Bash', path: first(['/bin/bash', '/bin/sh']), available: true, distributions: [] }];
  const system = process.env.SystemRoot ?? process.env.WINDIR;
  const git = onPath('git.exe');
  const paths = {
    powershell: first([onPath('pwsh.exe'), process.env.ProgramFiles && join(process.env.ProgramFiles, 'PowerShell', '7', 'pwsh.exe'), onPath('powershell.exe'), system && join(system, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe')]),
    cmd: first([process.env.ComSpec, system && join(system, 'System32', 'cmd.exe'), onPath('cmd.exe')]),
    'git-bash': first([git && join(dirname(git), '..', 'bin', 'bash.exe'), git && join(dirname(git), '..', '..', 'bin', 'bash.exe'), process.env.ProgramFiles && join(process.env.ProgramFiles, 'Git', 'bin', 'bash.exe'), process.env.LOCALAPPDATA && join(process.env.LOCALAPPDATA, 'Programs', 'Git', 'bin', 'bash.exe')]),
    wsl: first([system && join(system, 'System32', 'wsl.exe'), onPath('wsl.exe')]),
  };
  let distributions = [], wslIssue;
  if (paths.wsl) {
    const listing = spawnSync(paths.wsl, ['--list', '--quiet'], { windowsHide: true, timeout: 5000, maxBuffer: 65536 });
    if (listing.status === 0) {
      const bytes = listing.stdout ?? Buffer.alloc(0);
      distributions = (bytes.includes(0) ? bytes.toString('utf16le') : bytes.toString('utf8')).replace(/^\uFEFF/, '').split(/\r?\n/).map(value => value.trim()).filter(Boolean);
    }
    if (!distributions.length) wslIssue = '未检测到可用的WSL发行版';
  }
  const value = Object.entries(names).map(([id, name]) => ({ id, name, path: paths[id] ?? null,
    available: Boolean(paths[id]) && (id !== 'wsl' || distributions.length > 0), distributions: id === 'wsl' ? distributions : [],
    reason: id === 'wsl' && wslIssue ? wslIssue : paths[id] ? null : '未检测到，请安装或指定实际可执行文件' }));
  shellCache = { time: Date.now(), value }; return value;
}

export function validateTerminal(value = {}) {
  value??={};if(typeof value!=='object'||Array.isArray(value))throw new Error('终端设置须为对象。');
  const shell = value.shell ?? (process.platform === 'win32' ? 'cmd' : 'git-bash');
  if (!Object.hasOwn(names, shell)) throw new Error('Unknown terminal shell.');
  if (value.path && (typeof value.path !== 'string' || !isAbsolute(value.path) || !exists(value.path))) throw new Error('终端路径必须是实际存在的绝对路径。');
  if (value.distribution && (typeof value.distribution !== 'string' || /[\r\n\0]/.test(value.distribution))) throw new Error('WSL发行版名称无效。');
  return { shell, ...(value.path && { path: value.path }), ...(value.distribution && { distribution: value.distribution }) };
}

