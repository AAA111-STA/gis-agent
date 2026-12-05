/** Installed skills and MCP lifecycle, backed by the agent kernel's native registries. */
import {readFile,mkdir,lstat,readdir,cp,rm,realpath,rename} from 'node:fs/promises';
import {resolve,join,relative,isAbsolute,dirname,basename,sep} from 'node:path';
import {spawn} from 'node:child_process';
import {randomUUID} from 'node:crypto';
import {McpClientHost,parseYaml as parse} from './kernel.mjs';
import {writeState} from './storage.mjs';
import {stopTree} from './terminal.mjs';

const inside=(root,path)=>{const value=relative(resolve(root),resolve(path));return value===''||value!=='..'&&!value.startsWith('..'+sep)&&!isAbsolute(value);};
function validName(name){if(typeof name!=='string'||!/^[a-z0-9]+(?:-[a-z0-9]+)*$/u.test(name)||name.length>64)throw new Error('名称需要1–64个小写字母、数字或连字符。');return name;}

/** Run an installation process without shell interpolation, with bounded output and lifetime. */
export function runProcess(command,args,{cwd,signal,timeout=120000,env}={}) {
  return new Promise((accept,reject)=>{
    const child=spawn(command,args,{cwd,env:env?{...process.env,...env}:process.env,windowsHide:true,stdio:['ignore','pipe','pipe']});
    let stdout='',stderr='',failure;
    const stop=error=>{failure??=error;void stopTree(child);};const timer=setTimeout(()=>stop(new Error('安装命令超时。')),timeout);
    const cancel=()=>stop(signal.reason??new Error('安装已取消。'));signal?.addEventListener('abort',cancel,{once:true});if(signal?.aborted)cancel();
    child.stdout.on('data',part=>{if(stdout.length<1024*1024)stdout+=part;});child.stderr.on('data',part=>{if(stderr.length<16384)stderr+=part;});
    const cleanup=()=>{clearTimeout(timer);signal?.removeEventListener('abort',cancel);};
    child.on('error',error=>{cleanup();reject(error);});child.on('close',code=>{cleanup();if(failure)reject(failure);else if(code!==0)reject(new Error('安装进程退出码 '+code+'：'+stderr.slice(0,2000)));else accept({stdout,stderr});});
  });
}

export class MonsterExtensions {
  constructor(ctx){this.ctx=ctx;this.skills=[];this.skillDisposers=[];this.servers=new Map();this.host=new McpClientHost(ctx);}
  async initialize(directory,servers=[]) {
    await this.close();this.directory=resolve(directory);await mkdir(join(this.directory,'skills'),{recursive:true});
    try {this.skills=JSON.parse(await readFile(join(this.directory,'skills.json'),'utf8')).skills??[];}
    catch(error){if(error.code!=='ENOENT')throw error;this.skills=[];}
    for(const item of this.skills){validName(item.name);if(!inside(join(this.directory,'skills'),item.path))throw new Error('已安装技能路径越界。');}
    await this.registerSkills();
    for(const server of servers)try{await this.configureMcp(server);}catch(error){/* Retain failed server state for native UI repair. */}
  }
  async skillMetadata(path) {
    const file=join(path,'SKILL.md'),source=await readFile(file,'utf8'),match=/^---\r?\n([\s\S]*?)\r?\n---(?:\r?\n|$)([\s\S]*)$/u.exec(source);
    if(!match)throw new Error('SKILL.md 缺少 YAML 名称和描述。');const metadata=parse(match[1]);
    validName(metadata.name);if(typeof metadata.description!=='string'||!metadata.description.trim())throw new Error('技能描述不能为空。');
    return {name:metadata.name,description:metadata.description,path:file,source:'custom',resourceBase:{kind:'directory',path},content:match[2],metadata};
  }
  async registerSkills() {
    for(const dispose of this.skillDisposers)dispose();this.skillDisposers=[];
    for(const item of this.skills.filter(item=>item.enabled)) {
      const skill=await this.skillMetadata(item.path);this.skillDisposers.push(this.ctx.skills.register(skill));
    }
  }
  async saveSkills(){await writeState(join(this.directory,'skills.json'),{version:1,skills:this.skills});}
  listSkills(){return {skills:this.skills.map(item=>({...item})),diagnostics:[]};}
  async installSkill(input) {
    if(typeof input?.source!=='string')throw new Error('请选择技能目录或 HTTPS Git 仓库。');
    const stage=join(this.directory,'.install-'+randomUUID());await mkdir(stage);let source=input.source,revision;
    try {
      if(/^https:\/\//iu.test(source)) {
        const url=new URL(source);if(url.username||url.password)throw new Error('不要在 Git 地址中写入凭据。');
        const repo=join(stage,'repo');await runProcess('git',['clone','--depth','1',...(input.ref?['--branch',input.ref]:[]),'--',source,repo]);
        revision=(await runProcess('git',['-C',repo,'rev-parse','HEAD'])).stdout.trim();source=resolve(repo,input.subdirectory??'');
        if(!inside(repo,source))throw new Error('技能子目录超出仓库。');
      } else if(!isAbsolute(source))throw new Error('请选择绝对路径。');
      if(basename(source).toLowerCase()==='skill.md')source=dirname(source);source=await realpath(source);
      if(inside(source,this.directory))throw new Error('技能源目录不能包含运行组件目录。');
      let count=0,bytes=0;
      const inspect=async path=>{for(const entry of await readdir(path,{withFileTypes:true})){if(entry.name==='.git')continue;const item=join(path,entry.name),info=await lstat(item);if(info.isSymbolicLink()||!info.isFile()&&!info.isDirectory())throw new Error('技能不能包含链接或特殊文件。');if(++count>2000||(bytes+=info.isFile()?info.size:0)>32*1024*1024)throw new Error('技能超过2000项或32 MiB。');if(info.isDirectory())await inspect(item);}};
      await inspect(source);const metadata=await this.skillMetadata(source);
      if(this.skills.some(item=>item.name===metadata.name))throw new Error('同名技能已安装。');
      const path=join(this.directory,'skills',metadata.name);await cp(source,path,{recursive:true,errorOnExist:true,force:false,filter:path=>basename(path)!=='.git'});
      const item={name:metadata.name,description:metadata.description,path,enabled:input.enabled!==false,source:input.source,revision};this.skills.push(item);
      try{await this.registerSkills();await this.saveSkills();}catch(error){this.skills.pop();await rm(path,{recursive:true,force:true});await this.registerSkills();throw error;}
      return item;
    }finally{if(!inside(this.directory,stage))throw new Error('安装暂存路径不在组件目录。');await rm(stage,{recursive:true,force:true});}
  }
  async setSkill(name,enabled){const item=this.skills.find(item=>item.name===validName(name));if(!item)throw new Error('找不到技能。');item.enabled=enabled===true;await this.registerSkills();await this.saveSkills();return item;}
  async removeSkill(name){const index=this.skills.findIndex(item=>item.name===validName(name));if(index<0)throw new Error('找不到技能。');const item=this.skills[index],target=resolve(this.directory,'skills',name);if(resolve(item.path)!==target||!inside(this.directory,target))throw new Error('技能安装路径不一致。');this.skills.splice(index,1);await this.registerSkills();await this.saveSkills();await rm(target,{recursive:true,force:true});return {removed:name};}
  listMcp(){return {servers:[...this.servers.values()].map(item=>{const status=item.status?.current();return {name:item.config.name,enabled:item.config.enabled!==false,status:status?.state==='connected'?'connected':item.error?'error':item.config.enabled===false?'disabled':status?.state??'connecting',error:item.error??status?.lastError,tools:this.ctx.tools.getAll().filter(tool=>tool.name.startsWith('mcp__'+item.config.name+'__')).map(tool=>({name:tool.name}))};})};}
  async configureMcp(input) {
    validName(input.name);if(input.name.length>32)throw new Error('MCP名称不能超过32字符。');await this.disconnectMcp(input.name);
    const item={config:{...input}};this.servers.set(input.name,item);if(input.enabled===false)return this.listMcp();
    try {
      const transport=input.transport??input.type;
      const fields=['command','args','env','cwd','url','headers','oauth','toolCallTimeoutMs','closeTimeoutMs','maxInstructionBytes','reconnect','toolLoading'];
      const config=this.host.validate({...Object.fromEntries(fields.filter(key=>input[key]!==undefined).map(key=>[key,input[key]])),serverName:input.name,transport:transport==='http'?'streamable-http':transport,startupTimeoutMs:input.startupTimeoutMs??30000,failOnStartupError:true},['monster-hero','mcp',input.name]);
      item.instance=this.host.mount(config);item.status=await item.instance.ready;return this.listMcp();
    }catch(error){item.error=String(error.message);throw new Error('MCP连接失败：'+input.name);}
  }
  async disconnectMcp(name){const item=this.servers.get(name);if(item?.instance){await item.instance.dispose();item.instance=undefined;item.status=undefined;}}
  async setMcp(name,enabled){const item=this.servers.get(name);if(!item)throw new Error('找不到MCP配置。');await this.configureMcp({...item.config,enabled});return this.listMcp();}
  async installMcp(input) {
    validName(input?.name);if(input.name.length>32)throw new Error('MCP名称不能超过32字符。');
    if(this.servers.has(input.name))throw new Error('同名MCP已存在。');
    const spec=input.package;
    if(typeof spec!=='string'||!(/^(?:@[a-z0-9_.-]+\/)?[a-z0-9_.-]+@\d+\.\d+\.\d+(?:-[a-z0-9.-]+)?$/iu.test(spec)||isAbsolute(spec)&&spec.toLowerCase().endsWith('.tgz')))throw new Error('请输入固定版本 package@1.2.3 或本地 .tgz 绝对路径。');
    if(input.args!==undefined&&(!Array.isArray(input.args)||input.args.some(value=>typeof value!=='string')))throw new Error('MCP参数必须是字符串数组。');
    const packages=join(this.directory,'packages');await mkdir(packages,{recursive:true});
    const stage=join(packages,'.install-'+randomUUID()),target=join(packages,input.name);
    if(await lstat(target).catch(error=>{if(error.code==='ENOENT')return null;throw error;}))throw new Error('同名MCP安装目录已存在。');
    await mkdir(stage);let moved=false;
    try {
      await writeState(join(stage,'package.json'),{private:true,name:'monster-local-extension',version:'1.0.0'});
      const npm=join(dirname(process.execPath),'node_modules','npm','bin','npm-cli.js');await lstat(npm);
      await runProcess(process.execPath,[npm,'install','--ignore-scripts','--omit=dev','--no-audit','--no-fund','--',spec],{cwd:stage});
      const manifest=JSON.parse(await readFile(join(stage,'package.json'),'utf8')),names=Object.keys(manifest.dependencies??{});
      if(names.length!==1)throw new Error('安装未返回唯一入口包。');
      const packageDirectory=join(stage,'node_modules',names[0]);
      const metadata=JSON.parse(await readFile(join(packageDirectory,'package.json'),'utf8'));
      const bins=typeof metadata.bin==='string'?{[metadata.name.split('/').at(-1)]:metadata.bin}:metadata.bin??{};
      const keys=Object.keys(bins),key=input.bin??(keys.length===1?keys[0]:undefined);
      if(!key||typeof bins[key]!=='string')throw new Error('此包没有唯一命令入口，请指定 bin。');
      const script=resolve(packageDirectory,bins[key]);if(!inside(packageDirectory,await realpath(script)))throw new Error('MCP入口超出安装包。');
      const installedScript=join(target,relative(stage,script));await rename(stage,target);moved=true;
      const configuration={name:input.name,type:'stdio',command:process.execPath,args:[installedScript,...(input.args??[])],enabled:input.enabled!==false,installedPackage:{name:names[0],version:metadata.version,directory:target}};
      let connectionError;try{await this.configureMcp(configuration);}catch(error){connectionError=error.message;}
      return {configuration,...(connectionError?{connectionError}:{}),installed:true,lifecycleScripts:false};
    }finally {if(!moved)await rm(stage,{recursive:true,force:true});}
  }
  async removeMcp(name){const item=this.servers.get(name);await this.disconnectMcp(name);this.servers.delete(name);const owned=item?.config.installedPackage?.directory;if(owned&&resolve(owned)===join(this.directory,'packages',validName(name)))await rm(owned,{recursive:true,force:true});return {removed:name};}
  async close(){for(const name of this.servers.keys())await this.disconnectMcp(name);this.servers.clear();for(const dispose of this.skillDisposers)dispose();this.skillDisposers=[];}
}
