import { isAbsolute, relative, resolve, sep } from 'node:path';
import { lstat, realpath } from 'node:fs/promises';

const readOnly = new Set(['todo_write','read_file','read_image','list_directory','search_files','glob','gis_project_context', 'gis_connection_check', 'gis_find_data', 'gis_list_geodatabase',
  'gis_inspect_dataset', 'gis_health_check', 'gis_analytics', 'gis_locate_feature',
  'gis_read_file', 'gis_library_search', 'gis_library_read', 'gis_preview_table', 'gis_raster_statistics',
  'gis_find_tools', 'gis_describe_tool', 'gis_validate_output', 'gis_analysis_records', 'gis_task', 'gis_clarify_task', 'gis_specialist_windows', 'agent_memory', 'read', 'ls', 'find', 'grep', 'read_tool_output', 'update_plan', 'system_time', 'calculate','text_statistics','tool_search','gis_library_query','project_files']);
const destructiveNativeTools = /^(?:DeleteFeatures|DeleteField|TruncateTable|DeleteRows|Delete|CalculateField)(?:_|$)/i;
export const isReadOnlyTool = name => readOnly.has(name);

// This is an execution approval gate, not an OS sandbox. Unknown native/MCP
// operations and arbitrary scripts are deliberately treated as opaque effects.
export class Permissions {
  constructor(publish) { this.publish = publish; this.pending = new Map(); this.configure(); }
  configure(value) {
    const mode = value?.mode ?? 'legacy';
    if (!['legacy', 'ask', 'assist', 'full'].includes(mode)) throw new Error('Invalid permission mode.');
    if (value?.root != null && typeof value.root !== 'string') throw new Error('Permission root must be a directory path.');
    if (value?.root && !isAbsolute(value.root)) throw new Error('Permission root must be absolute.');
    this.mode = mode; this.root = value?.root || null;
    this.revision = (this.revision ?? 0) + 1;
    if (mode === 'full') for (const finish of [...this.pending.values()]) finish(true, false, 'mode_changed');
  }
  state() { return { mode: this.mode, root: this.root, pendingApprovals: this.pending.size }; }
  async outsideReason(path) {
    if (!this.root) return '尚未确定工作目录，请确认写入位置。';
    try {
      const actualRoot = await realpath(this.root);
      let ancestor = resolve(path), suffix = [];
      for (;;) {
        try { ancestor = await realpath(ancestor); break; }
        catch (error) {
          if (error.code !== 'ENOENT') throw error;
          const parent = resolve(ancestor, '..');
          if (parent === ancestor) throw error;
          suffix.unshift(ancestor.slice(parent.endsWith(sep) ? parent.length : parent.length + 1)); ancestor = parent;
        }
      }
      const actual = resolve(ancestor, ...suffix), distance = relative(actualRoot, actual);
      if (distance === '..' || distance.startsWith('..' + sep) || isAbsolute(distance)) return '将向当前工作目录之外写入文件。';
      return null;
    } catch { return '无法确认写入位置是否位于当前工作目录中。'; }
  }
  async classify(name, args) {
    if (readOnly.has(name)) return null;
    if (name === 'delete_files') return args.action === 'preview' ? null : args.action === 'restore' ? '将把已删除的数据从可恢复回收区还原，已有目标不会被覆盖。' : '将删除已预览目标中的磁盘文件及GIS附属文件，并保留可恢复副本。请核对预览中的实际目录和文件；这不是仅移除地图图层。';
    if (name === 'gis_table_query_calc') return args?.action === 'select_stats' ? null : '将在图层属性表中新增或计算字段值（修改前已自动创建可还原备份快照）。';
    if (name === 'gis_repair_geometry') return '高危数据保护：将原地修复图层几何拓扑（修复前已自动创建可还原备份快照）。';
    if (name === 'gis_add_to_map' || name === 'gis_prepare_inputs') return this.mode === 'ask' ? '将改变当前地图中的图层。' : null;
    if (name === 'gis_manage_layers') return args?.action === 'hide' || args?.action === 'show' ? null : (this.mode === 'ask' ? '将移除当前地图中的图层（不影响磁盘数据）。' : null);
    if (name === 'gis_close_project') return '将关闭当前工程文档。' + (args?.save === true ? '（关闭前会先保存）' : '未保存的修改将丢失，如需保留请先保存。');
    if (['write', 'write_file', 'edit', 'edit_file', 'mkdir'].includes(name)) {
      const path=args.path??args.file_path;
      if (typeof path !== 'string' || !isAbsolute(path)) return '写入位置尚不能确定。';
      const existing = await lstat(path).catch(error => { if (error.code !== 'ENOENT') throw error; return null; });
      if (existing && name !== 'mkdir') return '将编辑或覆盖已有文件，请检查内容与路径。';
      return this.outsideReason(path);
    }
    if (name === 'gis_project_raster' || name === 'gis_copy_raster') {
      if (args.overwrite === true) return '高危数据保护：将覆盖现有栅格数据，可能无法撤销（除保留快照外）。';
      if (typeof args.output !== 'string' || !isAbsolute(args.output)) return '输出位置尚不能确定。';
      try { await lstat(args.output); return '高危数据保护：输出路径已存在，需要确认是否覆盖。'; }
      catch (error) { if (error.code !== 'ENOENT') return '无法验证输出路径。'; }
      return this.outsideReason(args.output);
    }
    if (name === 'gis_export_layout') {
      if (args.overwrite === true) return '将覆盖现有导出地图图片/PDF文件。';
      if (typeof args.output !== 'string' || !isAbsolute(args.output)) return '导出文件路径尚不能确定。';
      try { await lstat(args.output); return '导出路径已存在，需要确认是否覆盖。'; }
      catch (error) { if (error.code !== 'ENOENT') return '无法验证导出路径。'; }
      return this.outsideReason(args.output);
    }
    if (name === 'gis_style_layer') return this.mode === 'ask' ? '将调整当前地图图层的符号化配色与渲染样式。' : null;
    if (name === 'gis_rollback') return '高危恢复确认：将使用操作前快照覆盖或还原目标数据集，请确认还原目标。';
    if (name === 'bash' || name === 'pwsh' || name === 'powershell' || name === 'terminal') return '命令可能读写文件、联网或启动其他程序，请检查命令内容。';
    if (name === 'web_fetch') return '将访问网络地址；如提供output，还将创建下载文件。';
    if (name === 'web_search') return '将把搜索词发送到Bing检索公开网页，不发送本地文件或模型密钥。';
    if (name === 'run_skill_script') return '脚本可能访问文件、联网或调用其他程序。';
    if (name.startsWith('mcp__')) return '外部 MCP 工具可能修改文件、联网或改变服务状态。';
    if (name === 'gis_execute_tool' || name === 'gis_run_recipe') {
      if (args.overwrite === true) return '高危数据保护：此操作开启了 overwrite 覆盖模式，可能永久覆盖现有数据。请仔细确认输出路径后再批准。';
      if (typeof args.tool === 'string' && destructiveNativeTools.test(args.tool)) {
        return `高危数据保护：原生工具 ${args.tool} 会直接修改或永久删除原始数据/字段，请谨慎核对图层和参数后再确认。`;
      }
      return '原生地理处理工具可能写入或修改数据，请检查工具与参数。';
    }
    return '此工具的操作范围需要确认。';
  }
  async authorize(name, args, signal, callId) {
    signal?.throwIfAborted();
    let reason;
    for (;;) {
      if (this.mode === 'legacy' || this.mode === 'full') return;
      const revision = this.revision;
      reason = await this.classify(name, args);
      if (revision !== this.revision) continue;
      if (!reason) return;
      break;
    }
    await new Promise((accept, reject) => {
      const approvalId = crypto.randomUUID();
      const finish = (allowed, cancelled = false, reason = 'decision') => {
        if (!this.pending.has(approvalId)) return;
        this.pending.delete(approvalId); signal?.removeEventListener('abort', cancel);
        this.publish('approval_resolved', { approvalId, callId, allowed, cancelled, reason, mode: this.mode });
        if (allowed) accept(); else reject(new Error('用户拒绝或取消了此操作。请尊重该决定，未经新的用户请求不要重复尝试同一操作。'));
      };
      const cancel = () => finish(false, true);
      this.pending.set(approvalId, finish);
      signal?.addEventListener('abort', cancel, { once: true });
      if (signal?.aborted) return cancel();
      this.publish('approval_request', { approvalId, callId, name, arguments: args, reason, mode: this.mode });
    });
    signal?.throwIfAborted();
  }
  reply(id, allow) {
    const pending = this.pending.get(id);
    if (!pending) throw new Error('Approval is no longer pending.');
    pending(allow === true);
  }
  cancel() { for (const finish of [...this.pending.values()]) finish(false, true); }
}
