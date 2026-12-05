import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdir,writeFile,readFile,readdir,stat} from 'node:fs/promises';
import {join,dirname} from 'node:path';
import {runtimeFixture,chatReply} from './test-support/runtime-fixture.mjs';
import {runProcess} from './monster-hero/extensions.mjs';

test('native loop preserves Unicode, resumes and forks actual persisted sessions without forced GIS tools',{timeout:45000},async t=>{
  const f=await runtimeFixture(t,{handler:(body,res)=>chatReply(res,'回答：'+body.messages.filter(row=>row.role==='user').at(-1).content)});
  assert.equal((await f.prompt('你好\u2028文件\u2029folder')).success,true);
  assert.equal(f.requests.length,1);assert.equal(f.events.some(row=>row.event==='tool_start'),false);
  const parent=await f.command({type:'session_state'}),fork=await f.command({type:'fork_session'});
  assert.notEqual(fork.sessionId,parent.sessionId);
  await f.command({type:'initialize',project:{researchRoot:f.root},sessionFile:fork.file,permissions:{mode:'full',root:f.root}});
  assert.equal((await f.prompt('child-only-'+f.root)).success,true);
  await f.command({type:'initialize',project:{researchRoot:f.root},sessionFile:parent.file,permissions:{mode:'full',root:f.root}});
  assert.equal((await f.prompt('parent-only')).success,true);
  assert.ok(f.requests.at(-1).messages.some(row=>row.content?.includes('你好\u2028文件\u2029folder')));
  assert.ok(!f.requests.at(-1).messages.some(row=>row.content?.includes('child-only-')));
  await f.close();
  const reopened=await runtimeFixture(t,{root:f.root,initialize:{sessionFile:parent.file},handler:(body,res)=>{assert.ok(body.messages.some(row=>row.content?.includes('parent-only')));chatReply(res,'恢复成功。');}});
  assert.equal((await reopened.prompt('继续')).success,true);
});

test('filesystem deletion follows actual preview, asks at execution, verifies absence and restores bytes',{timeout:30000},async t=>{
  let planId,step=0;const f=await runtimeFixture(t,{initialize:{permissions:{mode:'ask'}},handler:(body,res)=>{
    const result=body.messages.at(-1);if(result.role==='tool'){const value=JSON.parse(result.content);if(value.planId)planId=value.planId;}
    if(step++===0)chatReply(res,{name:'delete_files',args:{action:'preview',path:join(f.root,'reclass'),contentsOnly:true}});
    else if(step===2)chatReply(res,{name:'delete_files',args:{action:'delete',path:join(f.root,'reclass'),planId}});
    else chatReply(res,'根据删除回读结果，指定目录已清空，备份可恢复。');
  }});
  const target=join(f.root,'reclass');await mkdir(target);await writeFile(join(target,'test.tif'),'fixture-pixels');await writeFile(join(f.root,'neighbor.txt'),'keep');
  f.onEvent=async value=>{if(value.event==='approval_request'){assert.equal(await readFile(join(target,'test.tif'),'utf8'),'fixture-pixels');await f.command({type:'approval_response',approvalId:value.approvalId,allow:true});}};
  assert.equal((await f.prompt('删除已确定目录中的数据。')).success,true);
  assert.deepEqual(await readdir(target),[]);assert.equal(await readFile(join(f.root,'neighbor.txt'),'utf8'),'keep');
  assert.equal(f.events.filter(row=>row.event==='approval_request').length,1);
  assert.equal(f.events.some(row=>row.event==='tool_start'&&row.name==='gis_manage_layers'),false);
  f.handler=(body,res)=>body.messages.at(-1).role==='tool'?chatReply(res,'已恢复。'):chatReply(res,{name:'delete_files',args:{action:'restore',planId}});
  f.onEvent=async value=>{if(value.event==='approval_request')await f.command({type:'approval_response',approvalId:value.approvalId,allow:true});};
  assert.equal((await f.prompt('恢复刚才删除的数据')).success,true);
  assert.equal(await readFile(join(target,'test.tif'),'utf8'),'fixture-pixels');
});

test('cancellation stops a stalled model and a waiting host call; a new task can run',{timeout:30000},async t=>{
  const f=await runtimeFixture(t,{initialize:{tools:[{name:'gis_project_context',description:'Read map',parameters:{type:'object',properties:{}}}]},handler:(body,res)=>{
    const user=body.messages.filter(row=>row.role==='user').at(-1).content;if(user==='stall')return;
    if(user==='host')return chatReply(res,{name:'gis_project_context'});chatReply(res,'下一轮正常。');
  }});
  let after=f.events.length;await f.command({type:'prompt',id:'stall-run',text:'stall'});await f.wait(row=>row.event==='model_request_start',after);await f.command({type:'abort'});
  assert.equal((await f.wait(row=>row.event==='run_end',after)).aborted,true);
  after=f.events.length;await f.command({type:'prompt',id:'host-run',text:'host'});const call=await f.wait(row=>row.event==='tool_call',after);await f.command({type:'abort'});
  assert.equal((await f.wait(row=>row.event==='run_end',after)).aborted,true);
  assert.equal((await f.command({type:'tool_result',callId:call.callId,result:{late:true}})).ignored,true);
  assert.equal((await f.prompt('继续')).success,true);
});

test('native skill and MCP registries load, execute, disable and remove real local extensions',{timeout:35000},async t=>{
  const f=await runtimeFixture(t);const skill=join(f.root,'skill-source');await mkdir(skill);
  await writeFile(join(skill,'SKILL.md'),'---\nname: test-skill\ndescription: Read the fixture reference\n---\nFixture instructions.\n');
  await f.command({type:'install_skill',skill:{source:skill}});
  assert.equal((await f.command({type:'list_skills'})).skills[0].name,'test-skill');
  await f.command({type:'set_skill_enabled',name:'test-skill',enabled:false});assert.equal((await f.command({type:'list_skills'})).skills[0].enabled,false);
  await f.command({type:'remove_skill',name:'test-skill'});assert.equal((await f.command({type:'list_skills'})).skills.length,0);
  const script=join(f.root,'mcp-server.mjs');await writeFile(script,`import {createInterface} from 'node:readline';for await(const line of createInterface({input:process.stdin})){const value=JSON.parse(line);if(value.id==null)continue;let result;if(value.method==='initialize')result={protocolVersion:value.params.protocolVersion,capabilities:{tools:{}},serverInfo:{name:'fixture',version:'1'}};else if(value.method==='tools/list')result={tools:[{name:'echo',description:'Echo fixture',inputSchema:{type:'object',properties:{text:{type:'string'}}}}]};else if(value.method==='tools/call')result={content:[{type:'text',text:'mcp-real-'+value.params.arguments.text}]};else result={};process.stdout.write(JSON.stringify({jsonrpc:'2.0',id:value.id,result})+'\\n');}`);
  await f.command({type:'configure_mcp',server:{name:'fixture',type:'stdio',command:process.execPath,args:[script]}});
  assert.equal((await f.command({type:'list_mcp'})).servers[0].status,'connected');
  const tools=(await f.command({type:'list_tools'})).tools,remote=tools.find(row=>row.name.includes('fixture')&&row.name.endsWith('echo'));assert.ok(remote,JSON.stringify(tools.map(row=>row.name)));
  let step=0;f.handler=(body,res)=>{if(step++===0)chatReply(res,{name:'tool_search',args:{query:remote.name}});else if(step===2)chatReply(res,{name:remote.name,args:{text:'hello'}});else {assert.match(body.messages.at(-1).content,/mcp-real-hello/);chatReply(res,'MCP执行成功。');}};
  assert.equal((await f.prompt('调用已安装测试扩展')).success,true);
  await f.command({type:'set_mcp_enabled',name:'fixture',enabled:false});assert.equal((await f.command({type:'list_mcp'})).servers[0].status,'disabled');
  await f.command({type:'remove_mcp',name:'fixture'});assert.equal((await f.command({type:'list_mcp'})).servers.length,0);
  const packageRoot=join(f.root,'mcp-package');await mkdir(packageRoot);
  await writeFile(join(packageRoot,'server.mjs'),await readFile(script));
  await writeFile(join(packageRoot,'package.json'),JSON.stringify({name:'monster-fixture-mcp',version:'1.0.0',type:'module',bin:{fixture:'server.mjs'}}));
  const npm=join(dirname(process.execPath),'node_modules/npm/bin/npm-cli.js');
  const pack=await runProcess(process.execPath,[npm,'pack','--ignore-scripts','--json','--pack-destination',f.root],{cwd:packageRoot,env:{npm_config_cache:join(f.root,'npm-cache'),npm_config_update_notifier:'false'}});
  const installed=await f.command({type:'install_mcp',package:{name:'packed',package:join(f.root,JSON.parse(pack.stdout)[0].filename)}});
  assert.equal(installed.installed,true);assert.equal(installed.lifecycleScripts,false);
  assert.equal((await f.command({type:'list_mcp'})).servers[0].status,'connected');
  await f.command({type:'remove_mcp',name:'packed'});
  await assert.rejects(stat(installed.configuration.installedPackage.directory),{code:'ENOENT'});
});

test('default CMD terminal executes Unicode in an actual project directory',{timeout:20000},async t=>{
  const f=await runtimeFixture(t);const after=f.events.length;
  await f.command({type:'start_terminal',id:'terminal-fixture',command:'echo Monster-terminal & echo %CD%',terminal:{shell:'cmd'}});
  const end=await f.wait(row=>row.event==='terminal_end',after);assert.equal(end.success,true,JSON.stringify(end));assert.match(end.text,/Monster-terminal/);assert.ok(end.text.includes(f.root));
});

test('native filesystem, shell and task-plan tools use the visible approval gate',{timeout:30000},async t=>{
  let step=0;const f=await runtimeFixture(t,{initialize:{permissions:{mode:'ask'}},handler:(body,res)=>{
    if(step++===0)chatReply(res,{name:'todo_write',args:{todos:[{content:'验证原生终端',status:'in_progress'}]}});
    else if(step===2)chatReply(res,{name:'pwsh',args:{command:"Write-Output 'native-harness-shell'",description:'验证原生终端',timeoutMs:5000,workdir:f.root}});
    else if(step===3){assert.match(body.messages.at(-1).content,/native-harness-shell/);chatReply(res,{name:'write',args:{file_path:'native-file.txt',content:'真实文件内容，文件不是文献。'}});}
    else if(step===4)chatReply(res,{name:'read',args:{file_path:'native-file.txt'}});
    else {assert.match(body.messages.at(-1).content,/真实文件内容/);chatReply(res,'已根据真实终端和文件回读核对。');}
  }});
  f.onEvent=async value=>{if(value.event==='approval_request')await f.command({type:'approval_response',approvalId:value.approvalId,allow:true});};
  assert.equal((await f.prompt('记录当前任务并运行测试命令')).success,true);
  assert.ok(f.events.some(row=>row.event==='approval_request'&&row.name==='pwsh'));
  assert.ok(f.events.some(row=>row.event==='plan_update'&&row.plan[0].status==='in_progress'));
  assert.equal(await readFile(join(f.root,'native-file.txt'),'utf8'),'真实文件内容，文件不是文献。');
});

test('follow-up is claimed by the native inbox after a host operation and keeps its actual text',{timeout:20000},async t=>{
  let step=0;const f=await runtimeFixture(t,{initialize:{tools:[{name:'gis_project_context',description:'Read map',parameters:{type:'object',properties:{}}}]},handler:(body,res)=>{
    if(step++===0)return chatReply(res,{name:'gis_project_context'});
    chatReply(res,'处理：'+body.messages.filter(row=>row.role==='user').at(-1).content);
  }});
  const after=f.events.length;await f.command({type:'prompt',id:'follow-parent',text:'读取工程'});
  const call=await f.wait(row=>row.event==='tool_call',after);
  await f.command({type:'queue_message',runId:'follow-parent',behavior:'followUp',text:'接着解释坐标系',id:'follow-child'});
  await f.command({type:'tool_result',callId:call.callId,result:{layers:2}});
  assert.equal((await f.wait(row=>row.event==='run_end',after)).success,true);
  assert.ok(f.events.some(row=>row.event==='queued_message_started'&&row.messageId==='follow-child'));
  assert.ok(f.requests.at(-1).messages.some(row=>row.role==='user'&&row.content==='接着解释坐标系'));
});

test('an empty final reply cannot turn earlier commentary into a successful task',{timeout:20000},async t=>{
  const f=await runtimeFixture(t,{initialize:{tools:[{name:'gis_project_context',description:'Read map',parameters:{type:'object',properties:{}}}]},handler:(body,res)=>{
    if(body.messages.at(-1).role==='tool')chatReply(res,'');else chatReply(res,{name:'gis_project_context',text:'准备查看工程。'});
  },onEvent:async(value,fixture)=>{if(value.event==='tool_call')await fixture.command({type:'tool_result',callId:value.callId,result:{layers:2}});}});
  assert.equal((await f.prompt('检查工程')).success,false);
  assert.ok(f.events.some(row=>row.event==='error'));
});
