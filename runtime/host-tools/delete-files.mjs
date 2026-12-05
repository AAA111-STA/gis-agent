// Reversible filesystem deletion with an observed, revalidated plan and no shell commands.
import { mkdir, lstat, realpath, readdir, readFile, writeFile, rename } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { resolve, dirname, basename, extname, join, parse, relative, isAbsolute, sep } from 'node:path';

export function requestsFileDeletion(text) {
  return typeof text === 'string' && /删除|清空|删掉|清理|\bdelete\b|\bclear\b|\bremove\b/iu.test(text)
    && /文件|目录|文件夹|磁盘|数据|项目|folder|directory|files?|datasets?|project|\.(?:tiff?|shp|gdb|csv|txt)\b/iu.test(text)
    && !/删除.{0,8}字段|delete\s+field|从地图|从图层列表|仅.{0,4}图层|remove.*from.*map/iu.test(text);
}

const idPattern = /^[a-f0-9-]{36}$/;
const trashName = '.monster-hero-trash';
const hash = value => createHash('sha256').update(JSON.stringify(value)).digest('hex');
const exists = async path => lstat(path).then(() => true, error => { if (error.code === 'ENOENT') return false; throw error; });

async function checkedPath(path) {
  const absolute = resolve(path);
  if (absolute === parse(absolute).root) throw new Error('不能将磁盘根目录作为删除目标。');
  for (let cursor = absolute;; cursor = dirname(cursor)) {
    const info = await lstat(cursor);
    if (info.isSymbolicLink()) throw new Error('删除目标包含链接或目录联接，请先核对真实目录：' + cursor);
    if (dirname(cursor) === cursor) break;
  }
  const actual = await realpath(absolute);
  const parts = actual.split(/[\\/]/u);
  if (parts.some(part => part === trashName)) throw new Error('请通过 restore 恢复回收区，不直接删除回收区内容。');
  if (parts.some(part => /\.(?:gdb|mdb|sde)$/iu.test(part))) throw new Error('这是数据库或数据库内的数据对象，请使用原生 Delete_management；不能删除数据库内部物理文件。');
  return actual;
}

async function snapshot(paths, signal) {
  const entries = [], deadline = Date.now() + 15000;
  async function visit(path) {
    signal?.throwIfAborted();
    if (entries.length >= 20000 || Date.now() > deadline) throw new Error('删除预览超过20000项或15秒，请缩小范围。');
    const info = await lstat(path);
    if (info.isSymbolicLink()) throw new Error('目标中存在链接或目录联接，未删除：' + path);
    if (/\.(?:gdb|mdb|sde)$/iu.test(path)) throw new Error('目标包含数据库，请先使用原生 Delete_management 处理，不能拆分删除数据库内部物理文件：' + path);
    entries.push({ path, directory: info.isDirectory(), size: info.size, modified: info.mtimeMs, inode: info.ino, device: info.dev });
    if (info.isDirectory()) for (const name of (await readdir(path)).sort()) await visit(join(path, name));
  }
  for (const path of [...paths].sort()) await visit(path);
  return entries.sort((a, b) => a.path < b.path ? -1 : a.path > b.path ? 1 : 0);
}

async function companions(path) {
  const extension = extname(path).toLowerCase(), stem = path.slice(0, -extension.length);
  const candidates = extension === '.shp'
    ? ['.shp', '.shx', '.dbf', '.prj', '.cpg', '.sbn', '.sbx', '.qix', '.fbn', '.fbx', '.ain', '.aih', '.ixs', '.mxs', '.shp.xml'].map(suffix => stem + suffix)
    : /\.tiff?$/u.test(extension)
      ? [path, ...['.aux.xml', '.ovr', '.vat.dbf', '.vat.cpg', '.xml'].map(suffix => path + suffix), stem + '.tfw', stem + '.wld'] : [path];
  const paths = [];
  for (const candidate of candidates) if (await exists(candidate)) paths.push(candidate);
  return paths;
}

/** Construct a portable delete/restore tool; the caller's normal approval gate controls execution. */
export function fileDeleteTool(cwd, storage, format) {
  const directory = join(storage, 'file-deletions');
  const planPath = id => { if (!idPattern.test(id ?? '')) throw new Error('需要实际预览返回的 planId。'); return join(directory, id + '.json'); };
  const save = async plan => { await mkdir(directory, { recursive: true }); await writeFile(planPath(plan.id), JSON.stringify(plan), { mode: 0o600 }); };
  return {
    name: 'delete_files', label: '删除或恢复磁盘数据', executionMode: 'sequential',
    description: 'Delete actual project files/data or clear a folder, with reversible same-volume staging and verified absence. NOT map-layer removal. First preview the exact observed path (contentsOnly=true to empty but retain a folder); inspect returned files and disambiguate similarly named folders. Then delete with the same path and planId. Shapefile/raster companion files are grouped. restore reverses a completed deletion without overwriting. Does not open inputs or require new GIS outputs. Database catalog objects require native Delete_management, not filesystem deletion. Locked files are reported, not silently skipped.',
    parameters: { type: 'object', additionalProperties: false, required: ['action'], properties: {
      action: { type: 'string', enum: ['preview', 'delete', 'restore'] }, path: { type: 'string' },
      contentsOnly: { type: 'boolean' }, planId: { type: 'string' },
    } },
    async execute(_id, args, signal) {
      signal?.throwIfAborted();
      if (args.action === 'preview') {
        if (!args.path) throw new Error('先确定要删除的真实文件或文件夹路径；不要根据模糊名称猜测。');
        const target = await checkedPath(resolve(cwd, args.path));
        const info = await lstat(target);
        if (args.contentsOnly && !info.isDirectory()) throw new Error('contentsOnly 仅适用于文件夹。');
        const targets = args.contentsOnly
          ? (await readdir(target)).filter(name => name !== trashName).sort().map(name => join(target, name))
          : info.isDirectory() ? [target] : await companions(target);
        const inside = relative(target, resolve(storage));
        if (inside === '' || !inside.startsWith('..' + sep) && inside !== '..' && !isAbsolute(inside)) throw new Error('目标包含智能体运行记录目录，请缩小删除范围。');
        const entries = await snapshot(targets, signal);
        const plan = { id: randomUUID(), target, contentsOnly: args.contentsOnly === true, targets, fingerprint: hash(entries), entries, status: 'preview' };
        await save(plan);
        return format({ action: 'preview', path: target, planId: plan.id, contentsOnly: plan.contentsOnly, targets, fileCount: entries.filter(item => !item.directory).length, entries, note: '仅预览，尚未删除任何文件。相近目录名称必须先确认，删除操作由当前权限模式控制。' });
      }
      const plan = JSON.parse(await readFile(planPath(args.planId), 'utf8'));
      if (plan.id !== args.planId) throw new Error('删除记录标识不一致。');
      if (args.action === 'delete') {
        if (plan.status !== 'preview') throw new Error('该删除计划已经执行或失效，请读取已有结果，不重复删除。');
        if (!args.path || resolve(cwd, args.path) !== resolve(plan.target)) throw new Error('删除路径与预览目标不一致。');
        await checkedPath(plan.target);
        const info = await lstat(plan.target);
        const actual = plan.contentsOnly ? (await readdir(plan.target)).filter(name => name !== trashName).sort().map(name => join(plan.target, name))
          : info.isDirectory() ? [plan.target] : await companions(plan.target);
        if (JSON.stringify(actual) !== JSON.stringify(plan.targets)) throw new Error('目录或附属文件已变化，请重新预览。');
        if (hash(await snapshot(plan.targets, signal)) !== plan.fingerprint) throw new Error('文件在预览后发生变化，请重新预览。');
        const parent = join(dirname(plan.target), trashName);
        await mkdir(parent, { recursive: true });
        if ((await lstat(parent)).isSymbolicLink()) throw new Error('回收区是链接，未执行删除。');
        plan.backup = join(parent, plan.id); await mkdir(plan.backup, { recursive: true });
        if ((await lstat(plan.backup)).isSymbolicLink() || (await readdir(plan.backup)).length) throw new Error('回收区已存在内容，请先恢复或核对记录。');
        plan.moves = plan.targets.map((path, index) => ({ original: path, backup: join(plan.backup, String(index) + '-' + basename(path)) }));
      } else if (args.action !== 'restore' || !['deleted', 'deleting', 'partial'].includes(plan.status)) throw new Error('只能恢复实际已执行或中断的删除记录。');
      const restoring = args.action === 'restore';
      let moves = plan.moves;
      if (restoring) {
        moves = [];
        for (const [index, move] of plan.moves.entries()) {
          if (move.original !== plan.targets[index] || move.backup !== join(dirname(plan.target), trashName, plan.id, String(index) + '-' + basename(move.original))) throw new Error('恢复记录的路径不一致。');
          if (!await exists(move.backup)) { if (!await exists(move.original)) throw new Error('原位置和恢复副本均不存在：' + move.original); continue; }
          if (await exists(move.original)) throw new Error('恢复位置已存在，未覆盖：' + move.original);
          const parent = dirname(move.original);
          if (resolve(await realpath(parent)).toLowerCase() !== resolve(parent).toLowerCase()) throw new Error('恢复位置的真实目录已变化。');
          moves.push(move);
        }
      }
      const moved = [];
      try {
        plan.status = restoring ? 'restoring' : 'deleting'; await save(plan);
        for (const move of moves) {
          signal?.throwIfAborted();
          await rename(restoring ? move.backup : move.original, restoring ? move.original : move.backup); moved.push(move);
        }
        signal?.throwIfAborted();
        for (const move of moves) if (await exists(restoring ? move.backup : move.original) || !await exists(restoring ? move.original : move.backup)) throw new Error('执行后目标状态未通过核验。');
        if (!restoring) {
          if (plan.contentsOnly && (await readdir(plan.target)).some(name => name !== trashName)) throw new Error('执行期间目录出现新内容，请重新核对范围。');
          const staged = await snapshot(moves.map(move => move.backup), signal);
          for (const entry of staged) {
            const move = moves.find(item => entry.path === item.backup || entry.path.startsWith(item.backup + sep));
            entry.path = move.original + entry.path.slice(move.backup.length);
          }
          staged.sort((a, b) => a.path < b.path ? -1 : a.path > b.path ? 1 : 0);
          if (hash(staged) !== plan.fingerprint) throw new Error('执行期间文件发生变化，已停止删除提交。');
        }
        plan.status = restoring ? 'restored' : 'deleted'; await save(plan);
      } catch (error) {
        const failures = [];
        for (const move of moved.reverse()) try { await rename(restoring ? move.original : move.backup, restoring ? move.backup : move.original); } catch (rollback) { failures.push(String(rollback)); }
        plan.status = failures.length ? 'partial' : restoring ? 'deleted' : 'preview'; plan.error = String(error); await save(plan);
        throw new Error(String(error) + (failures.length ? '；部分回退失败：' + failures.join('; ') : '；已回退本次移动，未将其视为成功。') + ' 恢复记录ID：' + plan.id);
      }
      return format({ action: args.action, status: plan.status, planId: plan.id, path: plan.target,
        deletedPaths: restoring ? [] : plan.targets, restoredPaths: restoring ? plan.targets : [],
        verifiedAbsent: !restoring, verifiedRestored: restoring, reversible: !restoring,
        contentsOnly: plan.contentsOnly, fileCount: plan.entries.filter(item => !item.directory).length });
    },
  };
}
