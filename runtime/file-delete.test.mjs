import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, readFile, readdir, lstat, rm, symlink } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { createServer } from 'node:http';
import { once } from 'node:events';
import { fileDeleteTool } from './host-tools/delete-files.mjs';
import { Permissions } from './host-tools/permissions.mjs';

async function fixture(t) {
  const root = await mkdtemp(join(tmpdir(), 'monster-delete-'));
  t.after(() => rm(root, { recursive: true, force: true }));
  const cwd = join(root, 'project'), storage = join(root, 'state'); await mkdir(cwd);
  return { root, cwd, storage, run: (args, signal) => fileDeleteTool(cwd, storage, value => value).execute('fixture', args, signal) };
}

test('preview does not delete; clear is verified and recoverable without changing neighboring data', async t => {
  const { cwd, run } = await fixture(t), path = join(cwd, '重分类结果'); await mkdir(path);
  await writeFile(join(path, 'one.tif'), 'original bytes'); await mkdir(join(path, 'nested')); await writeFile(join(path, 'nested', 'two.txt'), 'nested bytes');
  await writeFile(join(cwd, 'keep.txt'), 'keep');
  const plan = await run({ action: 'preview', path, contentsOnly: true });
  assert.equal(plan.fileCount, 2); assert.equal((await readdir(path)).length, 2);
  const deleted = await run({ action: 'delete', path, planId: plan.planId });
  assert.equal(deleted.verifiedAbsent, true); assert.deepEqual(await readdir(path), []); assert.equal(await readFile(join(cwd, 'keep.txt'), 'utf8'), 'keep');
  const restored = await run({ action: 'restore', planId: plan.planId });
  assert.equal(restored.verifiedRestored, true); assert.equal(await readFile(join(path, 'one.tif'), 'utf8'), 'original bytes'); assert.equal(await readFile(join(path, 'nested', 'two.txt'), 'utf8'), 'nested bytes');
});

for (const extension of ['shp', 'tif']) test('dataset companions are grouped without deleting other formats: ' + extension, async t => {
  const { cwd, run } = await fixture(t), path = join(cwd, 'data.' + extension);
  const companions = extension === 'shp' ? ['data.shp', 'data.shx', 'data.dbf', 'data.prj', 'data.cpg'] : ['data.tif', 'data.tfw', 'data.tif.aux.xml', 'data.tif.vat.dbf'];
  for (const name of [...companions, 'data.txt']) await writeFile(join(cwd, name), name);
  const plan = await run({ action: 'preview', path }); assert.equal(plan.targets.length, companions.length);
  await run({ action: 'delete', path, planId: plan.planId }); assert.equal(await readFile(join(cwd, 'data.txt'), 'utf8'), 'data.txt');
  await run({ action: 'restore', planId: plan.planId }); for (const name of companions) assert.equal(await readFile(join(cwd, name), 'utf8'), name);
});

test('changed entries, changed contents and a changed target invalidate the observed plan', async t => {
  const { cwd, run } = await fixture(t), path = join(cwd, 'data'); await mkdir(path); await writeFile(join(path, 'a.txt'), 'a');
  let plan = await run({ action: 'preview', path, contentsOnly: true }); await writeFile(join(path, 'b.txt'), 'b');
  await assert.rejects(run({ action: 'delete', path, planId: plan.planId }), /变化/);
  plan = await run({ action: 'preview', path, contentsOnly: true }); await writeFile(join(path, 'a.txt'), 'changed contents');
  await assert.rejects(run({ action: 'delete', path, planId: plan.planId }), /变化/);
  await assert.rejects(run({ action: 'delete', path: cwd, planId: plan.planId }), /不一致/);
  assert.equal(await readFile(join(path, 'a.txt'), 'utf8'), 'changed contents');
});

test('restore never overwrites a newly created replacement and cancellation has no success claim', async t => {
  const { cwd, run } = await fixture(t), path = join(cwd, 'one.txt'); await writeFile(path, 'original');
  const plan = await run({ action: 'preview', path });
  const stop = new AbortController(); stop.abort(); await assert.rejects(run({ action: 'delete', path, planId: plan.planId }, stop.signal)); assert.equal(await readFile(path, 'utf8'), 'original');
  await run({ action: 'delete', path, planId: plan.planId }); await writeFile(path, 'replacement');
  await assert.rejects(run({ action: 'restore', planId: plan.planId }), /未覆盖/); assert.equal(await readFile(path, 'utf8'), 'replacement');
});

test('database internal files and linked directories are not treated as ordinary disposable files', async t => {
  const { cwd, run } = await fixture(t); const db = join(cwd, 'data.gdb'); await mkdir(db); await writeFile(join(db, 'a00001.gdbtable'), 'catalog');
  await assert.rejects(run({ action: 'preview', path: join(db, 'a00001.gdbtable') }), /数据库/);
  await assert.rejects(run({ action: 'preview', path: db, contentsOnly: true }), /数据库/);
  const linked = join(cwd, 'link'); await symlink(db, linked, process.platform === 'win32' ? 'junction' : 'dir');
  await assert.rejects(run({ action: 'preview', path: linked }), /链接|联接/); assert.equal((await lstat(db)).isDirectory(), true);
});

test('ask and assist modes require approval for deletion and restore, while preview remains read-only', async () => {
  const gate = new Permissions(() => {});
  for (const mode of ['ask', 'assist']) {
    gate.configure({ mode }); assert.equal(await gate.classify('delete_files', { action: 'preview' }), null);
    assert.ok(await gate.classify('delete_files', { action: 'delete' })); assert.ok(await gate.classify('delete_files', { action: 'restore' }));
  }
});

