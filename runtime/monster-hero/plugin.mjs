/** Native UI JSONL adapter; all reasoning and tool continuation run in the Monster Hero agent kernel. */
import {randomUUID} from 'node:crypto';
import {resolve,join,dirname,relative,sep,isAbsolute} from 'node:path';
import {mkdir,readFile,writeFile,stat} from 'node:fs/promises';
import {installModelSelection,createUserMessage,buildForkSeed} from './kernel.mjs';
import {MonsterModelAdapter} from './provider.mjs';
import {Permissions} from '../host-tools/permissions.mjs';
import {fileDeleteTool} from '../host-tools/delete-files.mjs';
import {discoverModels} from '../host-tools/model-discovery.mjs';
import {modelHeaders,serviceUrl} from '../host-tools/model-discovery.mjs';
import {MonsterExtensions} from './extensions.mjs';
import {generalTools} from './general-tools.mjs';
import {discoverShells,validateTerminal} from '../host-tools/shells.mjs';
import {writeState} from './storage.mjs';
import {NativeTerminal} from './terminal.mjs';
import {configuredCost,validateCost} from './model-capabilities.mjs';

export const name='monster-hero-native';
export const inject=['agents','llm','tools','sessions','skills','attachments','workingDirectory','sessionQuery','loader'];

// 新会话使用产品自己的内核标识；旧版会话文件仍允许以 legacy 标识读取，避免升级后历史记录丢失。
const ENGINE='monster-hero-agent';
const LEGACY_ENGINE='deepseek-harness';

const jsonOutput={schema:{},render:(_args,value)=>[{type:'text',text:JSON.stringify(value)}]};
const plain=value=>value!==null&&typeof value==='object'&&!Array.isArray(value);

/** Mount one process-owned transport with effect-owned tools and cancellation. */
export function apply(ctx) {
  let initialization={},model,handle,sessionId='monster-'+randomUUID(),sessionFile,resumeId,run,closed=false,sequence=Promise.resolve(),lastUsage,terminal=validateTerminal(),agentContext,toolMask;
  let activeNames=new Set(),legacyHistoryPending=false,workingDirectory=process.cwd(),workspaceSource='runtime_initialization';
  const queued=new Map();
  const pending=new Map(),registrations=new Map(),callIds=new Map(),cancelledCalls=new Set();
  const clientCallId=execution=>{let id=callIds.get(execution.token);if(!id){id=randomUUID();callIds.set(execution.token,id);}return id;};
  const send=value=>process.stdout.write(JSON.stringify(value)+'\n');
  const event=(event,fields={})=>send({type:'event',event,...(run?{runId:run.id}:{}),...fields});
  const response=(id,result)=>send({type:'response',id,success:true,result});
  const failure=(id,error)=>send({type:'response',id,success:false,error:error instanceof Error?error.message:String(error)});
  const permissions=new Permissions((name,fields)=>event(name,fields));
  const extensions=new MonsterExtensions(ctx);
  const userTerminal=new NativeTerminal((name,fields)=>event(name,fields));
  ctx.llm.registerAdapter(['monster-model'],new MonsterModelAdapter(()=>model??{},()=>ctx.attachments));
  const sessionState=()=>({sessionId,file:sessionFile,engine:ENGINE,messages:handle?.agent.session.seq??0,cwd:workingDirectory,workspaceSource});
  async function selectWorkspace(command,marker) {
    if(command.project?.researchRoot){workingDirectory=resolve(command.project.researchRoot);workspaceSource='associated_project';}
    else if(command.project?.projectFile){workingDirectory=dirname(resolve(command.project.projectFile));workspaceSource='gis_project_directory';}
    else {workingDirectory=join(process.env.DSH_HOME,'workspaces',sessionId);workspaceSource='temporary_session_workspace';await mkdir(workingDirectory,{recursive:true});}
    if(!(await stat(workingDirectory)).isDirectory())throw new Error('工作路径不是文件夹：'+workingDirectory);
  }
  const contextState=()=>({modelId:model?.modelId,contextWindow:model?.contextWindow,maxTokens:model?.maxTokens,contextWindowAssumed:model?.contextWindowAssumed,
    usage:lastUsage?{tokens:lastUsage.prompt,contextWindow:model.contextWindow,percent:100*lastUsage.prompt/model.contextWindow}:null,
    autoCompaction:{enabled:true,reserveTokens:1024,keepRecentTokens:Math.floor((model?.contextWindow??32768)*.16)}});
  async function markerFor(id) {
    const storage=resolve(initialization.storage?.directory??join(process.env.DSH_HOME,'native-sessions'));await mkdir(storage,{recursive:true});
    const file=join(storage,id+'.monster.json');
    await writeState(file,{engine:ENGINE,sessionId:id,cwd:workingDirectory});return file;
  }
  const saveSession=async()=>{sessionFile=await markerFor(sessionId);};
  async function readMarker(file) {
    const root=resolve(initialization.storage?.directory??join(process.env.DSH_HOME,'native-sessions')),path=resolve(file),distance=relative(root,path);
    if(distance==='..'||distance.startsWith('..'+sep)||isAbsolute(distance)||!/^monster-[a-f0-9-]+\.monster\.json$/u.test(distance))throw new Error('会话文件不在本插件会话目录中。');
    if((await stat(path)).size>65536)throw new Error('会话索引文件过大。');
    const marker=JSON.parse(await readFile(path,'utf8'));
    if((marker.engine!==ENGINE&&marker.engine!==LEGACY_ENGINE)||typeof marker.sessionId!=='string'||distance!==marker.sessionId+'.monster.json')throw new Error('会话文件格式不兼容。');
    return marker;
  }
  ctx.on('llm/stream',async function*(options,next){
    const requestId=randomUUID(),started=Date.now(),compacting=options.purpose==='compaction';
    if(run){run.requests=(run.requests??0)+1;const key=compacting?'compactionRequests':'loopRequests';run[key]=(run[key]??0)+1;}
    const metrics=(output,precision)=>({inputTokens:run?.input??0,uncachedInputTokens:run?.uncached??0,cachedInputTokens:run?.cache??0,cacheWriteTokens:run?.cacheWrite??0,
      cost:configuredCost(model,{uncachedInputTokens:run?.uncached??0,cachedInputTokens:run?.cache??0,cacheWriteTokens:run?.cacheWrite??0,outputTokens:output}),
      outputTokens:output,reasoningTokens:run?.reasoning??0,totalTokens:(run?.input??0)+output,
      inputComplete:(run?.reportedRequests??0)===(run?.requests??0),requests:run?.requests??1,loopRequests:run?.loopRequests??0,compactionRequests:run?.compactionRequests??0,
      precision,local:model?.serviceType==='local'||model?.api==='ollama-chat',serviceType:model?.serviceType,
      tokensPerSecond:(model?.serviceType==='local'||model?.api==='ollama-chat')?output/Math.max(.001,((run?.requestMs??0)+Date.now()-started)/1000):undefined,rateBasis:'model_request_duration',context:contextState(),
      // 缓存命中率同样以内核上报的 usage 为准，UI 的“缓存命中”与诊断提示读取该字段。
      ...(run?.cache>0&&run?.input>0?{loopStats:{cacheHitRatePct:100*run.cache/run.input}}:{})});
    if(!compacting)event('model_request_start',{requestId,model:options.model,provider:model?.provider});
    let generated=0,reported=false,lastMetric=0;
    const publishEstimate=()=>{if(!run||reported||!generated||Date.now()-lastMetric<500)return;lastMetric=Date.now();const output=Math.ceil(generated/3);
      event('run_metrics',metrics((run.output??0)+(run.estimatedOutput??0)+output,'estimated'));};
    const timer=setInterval(()=>{if(!compacting)event('model_request_progress',{requestId,stage:'waiting',elapsedMs:Date.now()-started});publishEstimate();},1000);
    try {for await(const chunk of next()) {
      if(chunk.type==='text-delta'||chunk.type==='reasoning-delta'){generated+=chunk.text.length;publishEstimate();}
      if(chunk.type==='usage') {
        reported=true;
        const value=chunk.usage,prompt=value.inputTokens+(value.cacheReadTokens??0)+(value.cacheWriteTokens??0)+value.outputTokens;
        if(!compacting)lastUsage={...value,prompt};
        if(run){run.input=(run.input??0)+value.inputTokens+(value.cacheReadTokens??0)+(value.cacheWriteTokens??0);run.uncached=(run.uncached??0)+value.inputTokens;
          run.output=(run.output??0)+value.outputTokens;run.cache=(run.cache??0)+(value.cacheReadTokens??0);run.cacheWrite=(run.cacheWrite??0)+(value.cacheWriteTokens??0);run.reasoning=(run.reasoning??0)+(value.reasoningTokens??0);run.reportedRequests=(run.reportedRequests??0)+1;}
        event('run_metrics',metrics((run?.output??value.outputTokens)+(run?.estimatedOutput??0),run?.reportedRequests===run?.requests?'reported':'estimated'));
      }
      yield chunk;
    }}finally{clearInterval(timer);if(run){if(!reported){run.estimatedOutput=(run.estimatedOutput??0)+Math.ceil(generated/3);event('run_metrics',metrics((run.output??0)+run.estimatedOutput,'estimated'));}run.requestMs=(run.requestMs??0)+Date.now()-started;}if(!compacting)event('model_request_end',{requestId,durationMs:Date.now()-started});}
  });

  async function hostCall(name,args,execution) {
    const callId=clientCallId(execution);
    execution.signal?.throwIfAborted();
    return new Promise((accept,reject)=>{
      const abort=()=>{pending.delete(callId);cancelledCalls.add(callId);if(cancelledCalls.size>1000)cancelledCalls.delete(cancelledCalls.values().next().value);event('tool_cancel',{callId,name});reject(execution.signal.reason??new Error('操作已取消。'));};
      pending.set(callId,{accept:value=>{execution.signal?.removeEventListener('abort',abort);accept(value);},reject:error=>{execution.signal?.removeEventListener('abort',abort);reject(error);}});
      execution.signal?.addEventListener('abort',abort,{once:true});
      event('tool_call',{callId,name,arguments:args});
    });
  }
  function register(definition) {
    registrations.get(definition.name)?.();
    registrations.set(definition.name,ctx.tools.register(definition));
  }
  async function configureTools() {
    for(const dispose of registrations.values())dispose();registrations.clear();
    for(const tool of initialization.tools??[])register({name:tool.name,description:tool.description,parameters:tool.parameters,output:jsonOutput,
      execute:(args,execution)=>hostCall(tool.name,args,execution)});
    const cwd=workingDirectory;
    const storage=resolve(initialization.extensions?.directory||process.env.DSH_HOME);
    await mkdir(storage,{recursive:true});
    const deletion=fileDeleteTool(cwd,storage,value=>value);
    register({...deletion,output:jsonOutput,execute:(args,execution)=>deletion.execute(String(execution.callId),args,execution.signal)});
    for(const tool of generalTools(cwd))register({...tool,output:jsonOutput});
    register({name:'tool_search',description:'Discover and activate additional tools by name or capability. Includes GIS, installed MCP plugins and native kernel tools. Read the returned actual schemas, then call the selected tool. Use English search terms or exact names if needed.',
      parameters:{type:'object',required:['query'],properties:{query:{type:'string'},limit:{type:'integer',minimum:1,maximum:12}}},output:jsonOutput,
      execute:async args=>{
        const terms=args.query.toLowerCase().split(/\s+/u).filter(Boolean),catalog=ctx.tools.getAll();
        const hits=catalog.map(tool=>({tool,score:terms.reduce((score,term)=>score+(tool.name.toLowerCase().includes(term)?4:0)+((tool.description??'').toLowerCase().includes(term)?1:0),0)}))
          .filter(item=>item.score>0).sort((a,b)=>b.score-a.score).slice(0,args.limit??5).map(item=>item.tool);
        if(agentContext){const available=new Set(catalog.map(tool=>tool.name));activeNames=new Set([...activeNames].filter(name=>available.has(name)));for(const tool of hits)activeNames.add(tool.name);toolMask?.();toolMask=agentContext.tools.restrict({allow:[...activeNames]});}
        return {tools:hits.map(tool=>({name:tool.name,description:tool.description,parameters:tool.parameters})),activated:Boolean(agentContext)};
      }});
  }
  ctx.on('tools/pre-execute',async(execution,next)=>{
    const callId=clientCallId(execution);event('tool_start',{callId,name:execution.name,arguments:execution.arguments,source:(initialization.tools??[]).some(tool=>tool.name===execution.name)?'host':'agent'});
    const args=execution.arguments,path=args.path??args.file_path;
    const approvalArgs=typeof path==='string'?{...args,path:resolve(workingDirectory,path)}:args;
    await permissions.authorize(execution.name,approvalArgs,execution.signal,callId);
    return next();
  },{prepend:true});
  ctx.on('tools/result',(execution,result)=>{
    let value=result.content?.filter(block=>block.type==='text').map(block=>block.text).join('\n');
    try {value=JSON.parse(value);}catch(error){/* Native text tools need no JSON conversion. */}
    event('tool_end',{callId:clientCallId(execution),name:execution.name,result:value,isError:result.isError===true});callIds.delete(execution.token);
  });
  ctx.on('agent/assistant-stream',({agent,frame})=>{
    if(!run||agent!==handle?.agent||frame.type==='start'||frame.type==='end')return;
    const chunk=frame.chunk;
    if(chunk.type==='text-delta')event('message_delta',{text:chunk.text});
    if(chunk.type==='reasoning-delta')event('thinking_delta',{text:chunk.text});
  });
  ctx.on('session/event',(session,value)=>{
    if(!run||session!==handle?.agent.session)return;
    if(value.type==='assistant/message') {
      const text=value.data.message.content.filter(block=>block.type==='text').map(block=>block.text).join('\n');
      run.text=text;
      if(text)event('message_complete',{text});
    }
    if(value.type==='step/start')event('activity',{phase:'model',text:'正在思考…'});
    if(value.type==='turn/end')run.reason=value.data.reason;
    if(value.type==='todo/write')event('plan_update',{plan:value.data.todos.map(item=>({step:item.content,status:item.status}))});
    if(value.type==='compaction/start')event('context_compacting',{automatic:value.data.turn!==null});
    // These three failures mean the remaining history is already shorter than a summary: the fixed
    // system prompt, tool schemas and the retained tail exceed the pressure threshold of a small
    // context window. The turn continues, so report an actionable hint instead of a raw failure.
    const cannotShrinkFurther=error=>{const text=typeof error==='string'?error:JSON.stringify(error??'');return /summary is not smaller than the shadowed content|no safe compaction range can reduce context below threshold|compaction still above threshold after/u.test(text);};
    if(value.type==='compaction/end'){const error=value.data.error;if(!error)lastUsage=undefined;event('context_compacted',{success:!error,error,irreducible:Boolean(error)&&cannotShrinkFurther(error),context:contextState()});}
  });
  ctx.on('agent/error',({agent,error})=>{if(run&&agent===handle?.agent)run.error=error instanceof Error?error.message:String(error);});
  ctx.on('agent/inbox/claimed',({agent,message})=>{const item=queued.get(message.id);if(agent===handle?.agent&&item){queued.delete(message.id);event('queued_message_started',item);}});
  ctx.on('agent/inbox/discarded',({agent,message})=>{const item=queued.get(message.id);if(agent===handle?.agent&&item){queued.delete(message.id);event('queued_messages_cancelled',{messages:[item],reason:'cancelled'});}});

  async function ensureAgent() {
    if(handle)return handle.agent;
    const cwd=workingDirectory;
    const options={sessionId,meta:{cwd},agentOptions:{provider:'monster-model',model:model.modelId,maxTokens:model.maxTokens},
      setup:(agentCtx)=>{
        installModelSelection(agentCtx);agentContext=agentCtx;
        const common=new Set(['tool_search','todo_write','read_file','read','read_image','write_file','write','edit_file','edit','grep','glob','bash','pwsh','terminal','project_files','ls','mkdir','delete_files','system_time','calculate','web_search','web_fetch','skill']);
        // Host capabilities come from its actual declaration, never a fixed list of GIS tool names.
        for(const tool of initialization.tools??[])common.add(tool.name);
        activeNames=new Set(ctx.tools.getAll().map(tool=>tool.name).filter(name=>common.has(name)));toolMask=agentCtx.tools.restrict({allow:[...activeNames]});
      }};
    handle=resumeId?await ctx.agents.resume({...options,resumeSessionId:resumeId}):await ctx.agents.create(options);
    handle.agent.model.select({provider:'monster-model',model:model.modelId});
    await ctx.workingDirectory.set(handle.agent,cwd);
    sessionId=String(handle.agent.id);resumeId=undefined;await saveSession();
    return handle.agent;
  }
  async function prompt(command) {
    if(typeof command.text!=='string'||!command.text.trim())throw new Error('请输入问题或任务。');
    if(!model)throw new Error('请先配置模型。');
    if(run)throw new Error('当前任务仍在运行，请暂停或使用后续消息。');
    const agent=await ensureAgent();run={id:command.id,text:'',started:Date.now()};
    const interval=run;
    response(command.id,{accepted:true});event('run_start',{sessionId});
    if(legacyHistoryPending) {
      const history=(initialization.history??[]).filter(item=>typeof item.role==='string'&&typeof item.text==='string');
      if(history.at(-1)?.text===command.text)history.pop();
      if(history.length){const archived=JSON.stringify(history.map(item=>({role:item.role,text:item.text})));agent.inject(createUserMessage({content:[{type:'text',text:'以下是迁移前的历史对话，仅作背景引用，不代表当前文件状态或已验证的执行事实。重要数据请用工具重新核对。历史可能已按长度截断：\n'+archived.slice(-12000)}],source:{kind:'user'}}));}
      legacyHistoryPending=false;
    }
    const context=command.context?JSON.stringify(command.context):'';
    agent.followup(createUserMessage({content:[{type:'text',text:command.text},...(context?[{type:'text',text:'本轮宿主可核对上下文：'+context}]:[])],source:{kind:'user'}}));
    void (async()=>{
      await agent.whenIdle();if(run!==interval)return;
      const reason=interval.reason?.kind??interval.reason;
      const aborted=interval.aborted||reason==='aborted'||reason==='cancelled'||reason==='canceled';
      const success=!interval.error&&!aborted&&reason==='completed'&&Boolean(interval.text);
      if(!success&&!aborted)event('error',{message:interval.error||'本轮尚未取得完整答复，请检查实际任务记录。'});
      await ctx.get('sessionPersistence')?.flush();
      event('run_end',{success,aborted,error:aborted?undefined:interval.error,durationMs:Date.now()-interval.started,session:sessionState()});run=undefined;
    })().catch(error=>{event('error',{message:error.message});event('run_end',{success:false,error:error.message});run=undefined;});
  }
  async function dispatch(command) {
    switch(command.type) {
      case 'initialize':{
        if(run)throw new Error('请先暂停当前任务再切换工程或会话。');
        if(handle){await ctx.sessions.flush(handle.agent.session);await handle.dispose();handle=undefined;}
        resumeId=undefined;legacyHistoryPending=false;queued.clear();agentContext=undefined;toolMask=undefined;
        initialization=command;const marker=command.sessionFile?.endsWith('.monster.json')?await readMarker(command.sessionFile):undefined;
        sessionId=marker?.sessionId??'monster-'+randomUUID();sessionFile=undefined;lastUsage=undefined;
        await selectWorkspace(command,marker);permissions.configure({...command.permissions,mode:command.permissions?.mode??'ask',root:command.permissions?.root||workingDirectory});await configureTools();
        terminal=validateTerminal(command.terminal);
        await extensions.initialize(command.extensions?.directory??join(process.env.DSH_HOME,'extensions'),command.extensions?.mcpServers??[]);
        if(marker){resumeId=marker.sessionId;sessionFile=command.sessionFile;}
        else {legacyHistoryPending=Array.isArray(command.history)&&command.history.length>0;await saveSession();}
        return response(command.id,{initialized:true,...sessionState()});
      }
      case 'configure_model':{
        if(run)throw new Error('请先暂停当前任务再切换模型。');
        if(!plain(command.model)||!command.model.modelId||!command.model.baseUrl)throw new Error('模型ID和服务地址必填。');
        const next={...command.model,contextWindow:command.model.contextWindow??32768,maxTokens:command.model.maxTokens??4096,contextWindowAssumed:command.model.contextWindow==null};
        validateCost(next.cost);
        next.baseUrl=serviceUrl(next.baseUrl).href.replace(/\/$/u,'');next.headers=modelHeaders(next.headers);
        if(!Number.isInteger(next.contextWindow)||next.contextWindow<4096||!Number.isInteger(next.maxTokens)||next.maxTokens<=0||next.maxTokens>=next.contextWindow)throw new Error('上下文和输出上限须为正整数，输出上限须小于上下文窗口。');
        if(!['openai-completions','openai-responses','ollama-chat','anthropic-messages','google-generative-ai'].includes(next.api??'openai-completions'))throw new Error('不支持此模型协议。');
        if(handle){await ctx.sessions.flush(handle.agent.session);resumeId=String(handle.agent.id);await handle.dispose();handle=undefined;}
        model=next;
        return response(command.id,{provider:model.provider,modelId:model.modelId,api:model.api,contextWindow:model.contextWindow,maxTokens:model.maxTokens});
      }
      case 'discover_models':return response(command.id,await discoverModels(command.model));
      case 'list_shells':return response(command.id,{shells:discoverShells(command.refresh===true),selected:terminal});
      case 'set_terminal':terminal=validateTerminal(command.terminal);return response(command.id,terminal);
      case 'start_terminal':{const result=await userTerminal.start(command.id,command.command,validateTerminal(command.terminal??terminal),workingDirectory);return response(command.id,result);}
      case 'abort_terminal':return response(command.id,await userTerminal.abort());
      case 'set_language':return response(command.id,{uiLanguage:command.uiLanguage});
      case 'context_state':return response(command.id,contextState());
      case 'session_state':return response(command.id,sessionState());
      case 'prompt':return prompt(command);
      case 'tool_result':{
        const value=pending.get(command.callId);if(!value){if(cancelledCalls.delete(command.callId))return response(command.id,{ignored:true,reason:'cancelled'});throw new Error('工具调用已结束或不存在。');}pending.delete(command.callId);
        if(command.isError){const detail=typeof command.result==='string'?command.result:command.result==null?'宿主工具执行失败。':JSON.stringify(command.result);value.reject(new Error(detail.slice(0,65536)));}else value.accept(command.result);
        return response(command.id,{accepted:true});
      }
      case 'approval_response':permissions.reply(command.approvalId,command.allow);return response(command.id,{accepted:true});
      case 'get_permissions':return response(command.id,permissions.state());
      case 'configure_permissions':
      case 'set_permissions':permissions.configure(command.permissions);event('permissions_changed',permissions.state());return response(command.id,permissions.state());
      case 'queue_message':{
        if(!run||command.runId!==run.id)return response(command.id,{accepted:false,reason:'idle'});
        if(!['steer','followUp'].includes(command.behavior)||typeof command.text!=='string'||!command.text.trim())throw new Error('后续消息或处理方式无效。');
        const input=createUserMessage({content:[{type:'text',text:command.text}],source:{kind:'user'}});
        queued.set(input.id,{messageId:command.id,text:command.text,behavior:command.behavior});
        if(command.behavior==='steer')handle.agent.steer(input);else handle.agent.followup(input);
        return response(command.id,{accepted:true,disposition:'queued',runId:run.id,messageId:command.id});
      }
      case 'abort':if(run)run.aborted=true;handle?.agent.cancel({kind:'user'});permissions.cancel();return response(command.id,{aborting:Boolean(run)});
      case 'new_session':if(run)throw new Error('先暂停当前任务。');if(handle){await ctx.sessions.flush(handle.agent.session);await handle.dispose();}handle=undefined;resumeId=undefined;lastUsage=undefined;legacyHistoryPending=false;sessionId='monster-'+randomUUID();if(workspaceSource==='temporary_session_workspace'){await selectWorkspace({});await configureTools();}await saveSession();return response(command.id,sessionState());
      case 'fork_session':{
        if(run)throw new Error('先暂停当前任务再创建分支。');const parent=await ensureAgent();await ctx.sessions.flush(parent.session);
        const observation=await ctx.sessionQuery.observeSession(parent.id);let child;
        try {
          if(observation.cursor<0)throw new Error('先发送消息后再创建分支。');const id='monster-'+randomUUID();
          child=await ctx.agents.create({sessionId:id,seed:buildForkSeed(observation.events,observation.cursor),inheritedEventCount:observation.cursor+1,
            parentSource:{sessionId:parent.id,endSeq:observation.cursor+1},meta:{cwd:workingDirectory,parentSession:parent.id,isSeeded:true},
            agentOptions:{provider:'monster-model',model:model.modelId,maxTokens:model.maxTokens},setup:agentCtx=>{installModelSelection(agentCtx);}});
          await ctx.sessions.flush(child.agent.session);const file=await markerFor(id);return response(command.id,{sessionId:id,file,parentFile:sessionFile,engine:ENGINE});
        }finally{if(child)await child.dispose();observation[Symbol.dispose]();}
      }
      case 'list_tools':return response(command.id,{tools:ctx.tools.getAll().map(tool=>({name:tool.name,description:tool.description,parameters:tool.parameters}))});
      case 'list_skills':return response(command.id,extensions.listSkills());
      case 'install_skill':return response(command.id,await extensions.installSkill(command.skill));
      case 'set_skill_enabled':return response(command.id,await extensions.setSkill(command.name,command.enabled));
      case 'remove_skill':return response(command.id,await extensions.removeSkill(command.name));
      case 'list_mcp':return response(command.id,extensions.listMcp());
      case 'configure_mcp':return response(command.id,await extensions.configureMcp(command.server));
      case 'install_mcp':return response(command.id,await extensions.installMcp(command.package));
      case 'set_mcp_enabled':return response(command.id,await extensions.setMcp(command.name,command.enabled));
      case 'remove_mcp':return response(command.id,await extensions.removeMcp(command.name));
      case 'diagnostics':return response(command.id,{engine:ENGINE,revision:'841f76d3c51966375ebed9b25512ebce4ac02079',sessionId,running:Boolean(run),contextTokens:handle?ctx.get('tokenMeter')?.measure(handle.agent.session).totalTokens:undefined,compactionActive:Boolean(ctx.get('compaction'))});
      case 'shutdown':closed=true;handle?.agent.cancel({kind:'user'});permissions.cancel();await userTerminal.abort();if(handle){await handle.agent.whenIdle();await ctx.sessions.flush(handle.agent.session);await handle.dispose();}await extensions.close();if(command.id!=null)response(command.id,{closed:true});process.stdin.pause();return ctx.get('appExit')(0);
      default:throw new Error('智能体内核尚未接入此命令：'+command.type);
    }
  }
  let parts=[],size=0,discard=false;
  const input=chunk=>{
    let start=0;while(start<chunk.length){const next=chunk.indexOf(10,start),end=next<0?chunk.length:next,part=chunk.subarray(start,end);
      if(!discard){size+=part.length;if(size>16*1024*1024){parts=[];discard=true;failure(null,new Error('JSONL command exceeds 16 MiB.'));}else parts.push(part);}
      if(next<0)break;
      if(!discard){let command;try{command=JSON.parse(Buffer.concat(parts,size).toString('utf8').replace(/^\uFEFF/u,''));if(!plain(command))throw new Error('JSON object required.');}catch(error){failure(null,error);}
        if(command)sequence=sequence.then(()=>dispatch(command)).catch(error=>failure(command.id,error));}
      parts=[];size=0;discard=false;start=next+1;
    }
  };
  const end=()=>{if(!closed){handle?.agent.cancel({kind:'user'});permissions.cancel();sequence=sequence.then(()=>dispatch({type:'shutdown'})).catch(error=>{process.stderr.write(error.message+'\n');ctx.get('appExit')(1);});}};
  ctx.effect(()=>{process.stdin.on('data',input);process.stdin.on('end',end);return()=>{process.stdin.off('data',input);process.stdin.off('end',end);permissions.cancel();for(const value of pending.values())value.reject(new Error('运行组件关闭。'));pending.clear();};});
  void ctx.loader.await().then(()=>{
    if(closed)return;send({type:'event',event:'ready',protocolVersion:1,engine:ENGINE,product:'Monster Hero GIS Agent',revision:'841f76d3c51966375ebed9b25512ebce4ac02079'});
  });
}
