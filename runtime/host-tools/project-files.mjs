// Bounded, read-only project observations. Filenames and metadata are data, never instructions.
import { readdir, stat } from 'node:fs/promises';
import { basename, extname, join, relative, resolve } from 'node:path';

const skippedNames = new Set(['.git','node_modules','.venv','venv','__pycache__']);
const documents = new Set(['.pdf','.docx','.doc','.odt','.rtf','.epub']);
function kind(name, directory) {
  const extension=extname(name).toLowerCase();
  if(directory)return extension==='.gdb'?'geodatabase':'directory';
  if(documents.has(extension))return 'document_candidate';
  if(['.txt','.md','.rst','.log'].includes(extension))return 'text';
  if(['.csv','.tsv','.xls','.xlsx','.parquet'].includes(extension))return 'table';
  if(['.shp','.tif','.tiff','.gpkg','.geojson','.mdb','.sde','.las','.laz','.lyr'].includes(extension))return 'gis_data';
  if(['.mxd','.aprx','.qgz','.qgs'].includes(extension))return 'gis_document';
  if(['.png','.jpg','.jpeg','.svg','.webp'].includes(extension))return 'image';
  if(['.js','.mjs','.ts','.py','.r','.cs','.json','.xml','.yaml','.yml','.toml'].includes(extension))return 'code_or_config';
  return 'other';
}
async function bounded(promise, deadline, signal) {
  signal?.throwIfAborted(); let timer,onAbort;
  try { return await Promise.race([promise,new Promise((_,reject)=>{
    timer=setTimeout(()=>reject(Object.assign(new Error('目录检查达到时间预算。'),{code:'SCAN_TIMEOUT'})),Math.max(0,deadline-Date.now()));
    onAbort=()=>reject(Object.assign(new Error('目录检查已取消。'),{code:'ABORT_ERR'}));signal?.addEventListener('abort',onAbort,{once:true});
  })]); } finally { clearTimeout(timer);signal?.removeEventListener('abort',onAbort); }
}
export async function inspectProjectFiles(path, options={}, signal) {
  const root=resolve(path),maxDepth=Math.min(6,Math.max(0,options.maxDepth??2)),maxEntries=Math.min(1000,Math.max(1,options.maxEntries??120));
  const deadline=Date.now()+Math.min(10000,Math.max(50,options.timeoutMs??2500));
  const info=await bounded(stat(root),deadline,signal).catch(error=>{throw new Error('无法访问项目目录 '+root+'：'+(error.code??error.message));});
  if(!info.isDirectory())throw new Error('项目文件浏览需要目录路径；GIS工程文件不是项目文件夹：'+root);
  const entries=[],directories=[],unexpanded=[],inaccessible=[],ignored=[];const queue=[{path:root,depth:0}];
  const counts={files:0,directories:0,byKind:{},byExtension:{}};let reason=null;
  while(queue.length&&!reason){
    signal?.throwIfAborted();const current=queue.shift();const local={path:relative(root,current.path).replaceAll('\\','/')||'.',files:0,folders:0,enumerated:false};
    directories.push(local);
    let children;
    try{children=await bounded(readdir(current.path,{withFileTypes:true}),deadline,signal);}
    catch(error){if(signal?.aborted||error.code==='ABORT_ERR')throw error;if(error.code==='SCAN_TIMEOUT'){reason='time_limit';unexpanded.push(local.path);break;}inaccessible.push({path:local.path,code:error.code??'IO_ERROR'});continue;}
    children.sort((a,b)=>Number(b.isDirectory())-Number(a.isDirectory())||a.name.localeCompare(b.name));
    for(const child of children){
      signal?.throwIfAborted();if(entries.length>=maxEntries){reason='entry_limit';break;}if(Date.now()>=deadline){reason='time_limit';break;}
      const absolute=join(current.path,child.name),path=relative(root,absolute).replaceAll('\\','/'),directory=child.isDirectory(),link=child.isSymbolicLink();
      const type=link?'link':directory?'directory':'file',category=link?'link':kind(child.name,directory);
      entries.push({path,type,kind:category});
      if(directory){local.folders++;counts.directories++;}else if(!link){local.files++;counts.files++;const extension=extname(child.name).toLowerCase()||'(none)';counts.byExtension[extension]=(counts.byExtension[extension]??0)+1;}
      counts.byKind[category]=(counts.byKind[category]??0)+1;
      if(link||directory&&(skippedNames.has(child.name)||category==='geodatabase')){ignored.push({path,reason:link?'link_not_followed':category==='geodatabase'?'use_gis_list_geodatabase':'generated_or_dependency_directory'});continue;}
      if(directory){if(current.depth<maxDepth)queue.push({path:absolute,depth:current.depth+1});else unexpanded.push(path);}
    }
    local.enumerated=!reason;local.empty=local.enumerated&&children.length===0;
    if(reason)unexpanded.push(local.path);
  }
  for(const item of queue)unexpanded.push(relative(root,item.path).replaceAll('\\','/')||'.');
  const complete=!reason&&inaccessible.length===0&&unexpanded.length===0&&ignored.length===0;
  return {root,entries,directories,counts,scan:{complete,maxDepth,maxEntries,limitReason:reason,unexpandedDirectories:[...new Set(unexpanded)],inaccessible,ignored},
    contentRead:false,note:'Observed directory entries only. document_candidate is a filename classification, not verified literature content. Empty means that exact enumerated directory has no entries. A partial scan cannot prove project-wide absence. Use read/gis_read_file for contents, native GIS tools for datasets or MXD state, and library tools for uploaded library items.'};
}
export function projectFilesTool(cwd, format, observe) {
  return {name:'project_files',label:'查看项目文件',description:'Read actual project files and subfolders with a bounded recursive inventory. Defaults to the current project directory, NOT the MXD document. Returns exact relative paths, empty-directory evidence, document candidates and explicit partial/inaccessible scope. Metadata is not document contents. Use this for project-folder visibility and file discovery; read actual files before describing contents.',
    parameters:{type:'object',properties:{path:{type:'string'},maxDepth:{type:'integer',minimum:0,maximum:6},maxEntries:{type:'integer',minimum:1,maximum:1000}},additionalProperties:false},executionMode:'parallel',
    async execute(_id,args,signal){const result=await inspectProjectFiles(args.path??cwd,args,signal);observe?.(result);return format(result);}};
}
