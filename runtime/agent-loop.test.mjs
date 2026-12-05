import test from 'node:test';
import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';

for(const api of ['openai-completions','openai-responses','ollama-chat','anthropic-messages','google-generative-ai'])test('Monster Hero agent kernel runs a real multi-step host tool loop: '+api,{timeout:40000},async t=>{
  const root=await mkdtemp(join(tmpdir(),'monster-dsh-'));t.after(()=>rm(root,{recursive:true,force:true}));const requests=[];
  const server=createServer(async(req,res)=>{
    const bytes=[];for await(const part of req)bytes.push(part);const body=JSON.parse(Buffer.concat(bytes));requests.push(body);
    const done=body.messages?.at(-1)?.role==='tool'||body.input?.at(-1)?.type==='function_call_output'||body.messages?.at(-1)?.content?.[0]?.type==='tool_result'||Boolean(body.contents?.at(-1)?.parts?.[0]?.functionResponse);
    const answer='已读取本轮真实宿主返回，图层数量为 2。';
    const sse=events=>{res.writeHead(200,{'Content-Type':'text/event-stream'});res.end(events.map(value=>'data: '+JSON.stringify(value)+'\n\n').join(''));};
    if(api==='openai-responses')return sse([...(done?[{type:'response.output_text.delta',delta:answer}]:[{type:'response.output_item.added',output_index:0,item:{type:'function_call',call_id:'host-context',name:'gis_project_context',arguments:'{}'}}]),{type:'response.completed',response:{usage:{input_tokens:100,output_tokens:20,total_tokens:120}}}]);
    if(api==='ollama-chat'){
      assert.equal(body.options.num_ctx,32768);assert.equal(body.options.num_predict,1024);
      res.writeHead(200,{'Content-Type':'application/x-ndjson'});return res.end(JSON.stringify({message:done?{role:'assistant',content:answer}:{role:'assistant',content:'',tool_calls:[{function:{name:'gis_project_context',arguments:{}}}]},done:false})+'\n'+JSON.stringify({done:true,done_reason:'stop',prompt_eval_count:100,eval_count:20}));
    }
    if(api==='anthropic-messages')return sse([{type:'message_start',message:{usage:{input_tokens:100,output_tokens:0}}},{type:'content_block_start',index:0,content_block:done?{type:'text',text:''}:{type:'tool_use',id:'host-context',name:'gis_project_context',input:{}}},...(done?[{type:'content_block_delta',index:0,delta:{type:'text_delta',text:answer}}]:[]),{type:'content_block_stop',index:0},{type:'message_delta',delta:{stop_reason:done?'end_turn':'tool_use'},usage:{output_tokens:20}},{type:'message_stop'}]);
    if(api==='google-generative-ai'){
      if(done)assert.ok(body.contents.some(row=>row.role==='model'&&row.parts.some(part=>part.thoughtSignature==='fixture-signature')));
      return sse([{candidates:[{content:{role:'model',parts:done?[{text:answer.slice(0,6)}]:[{functionCall:{name:'gis_project_context',args:{}},thoughtSignature:'fixture-signature'}]}}]}, {candidates:[{content:{role:'model',parts:done?[{text:answer.slice(6)}]:[]},finishReason:'STOP'}],usageMetadata:{promptTokenCount:100,candidatesTokenCount:20,totalTokenCount:120}}]);
    }
    const delta=done?{content:'已读取本轮真实宿主返回，图层数量为 2。'}:{tool_calls:[{index:0,id:'host-context',type:'function',function:{name:'gis_project_context',arguments:'{}'}}]};
    const base={id:'fixture',object:'chat.completion.chunk',created:1,model:'fixture'};
    res.writeHead(200,{'Content-Type':'text/event-stream'});res.end('data: '+JSON.stringify({...base,choices:[{index:0,delta,finish_reason:null}]})+'\n\ndata: '+JSON.stringify({...base,choices:[{index:0,delta:{},finish_reason:done?'stop':'tool_calls'}],usage:{prompt_tokens:100,prompt_cache_hit_tokens:25,completion_tokens:20,total_tokens:120}})+'\n\ndata: [DONE]\n\n');
  });server.listen(0,'127.0.0.1');await once(server,'listening');t.after(()=>{server.closeAllConnections();server.close();});
  const node=process.env.MONSTER_TEST_NODE??fileURLToPath(new URL('toolchain/node-v24.22.3-win-x64/node.exe',import.meta.url));
  const child=spawn(node,[process.env.MONSTER_TEST_ENTRY??fileURLToPath(new URL('index.mjs',import.meta.url))],{windowsHide:true,env:{...process.env,MONSTER_HERO_HOME:root},stdio:['pipe','pipe','pipe']});t.after(()=>child.kill());
  const events=[],waiters=[],pending=new Map();let buffer='',errors='';child.stderr.on('data',chunk=>errors+=chunk);
  const send=value=>child.stdin.write(JSON.stringify(value)+'\n');
  child.stdout.on('data',chunk=>{buffer+=chunk;const lines=buffer.split('\n');buffer=lines.pop();for(const line of lines){if(!line.trim())continue;const value=JSON.parse(line);events.push(value);
    if(value.type==='response'){pending.get(value.id)?.(value);pending.delete(value.id);}
    if(value.event==='tool_call')send({type:'tool_result',id:'host-result',callId:value.callId,result:{layerCount:2,fixture:root}});
    for(const waiter of [...waiters])if(waiter.test(value)){waiters.splice(waiters.indexOf(waiter),1);waiter.resolve(value);}
  }});
  const wait=predicate=>{const value=events.find(predicate);return value?Promise.resolve(value):new Promise(resolve=>waiters.push({test:predicate,resolve}));};
  async function command(value){const answer=new Promise(resolve=>pending.set(value.id,resolve));send(value);const result=await answer;assert.equal(result.success,true,JSON.stringify(result));return result.result;}
  assert.equal((await wait(value=>value.event==='ready')).engine,'monster-hero-agent');
  await command({id:'init',type:'initialize',project:{researchRoot:root},permissions:{mode:'full',root},tools:[{name:'gis_project_context',description:'Read actual map context',parameters:{type:'object',properties:{}}}]});
  await command({id:'model',type:'configure_model',model:{provider:'fixture',modelId:'fixture',api,baseUrl:'http://127.0.0.1:'+server.address().port+'/v1',contextWindow:32768,maxTokens:1024}});
  await command({id:'prompt',type:'prompt',text:'检查当前 GIS 工程，告诉我有几个图层。'});
  const end=await wait(value=>value.event==='run_end');
  assert.equal(end.success,true,JSON.stringify({events,errors}));assert.equal(requests.length,2);
  assert.ok(events.some(value=>value.event==='tool_start'&&value.name==='gis_project_context'));
  assert.ok(events.some(value=>value.event==='tool_end'&&!value.isError));
  assert.ok(events.some(value=>value.event==='message_delta'&&value.text.includes('2')));
  assert.match(JSON.stringify(requests[1]),/layerCount/);
  assert.equal(events.find(value=>value.event==='message_complete').text,'已读取本轮真实宿主返回，图层数量为 2。');
  const metrics=events.findLast(value=>value.event==='run_metrics');assert.equal(metrics.inputComplete,true);assert.equal(metrics.requests,2);assert.equal(metrics.inputTokens,200);assert.equal(metrics.outputTokens,40);assert.equal(metrics.totalTokens,240);
  if(api==='openai-completions'){assert.equal(metrics.cachedInputTokens,50);assert.equal(metrics.uncachedInputTokens,150);assert.equal(metrics.loopStats.cacheHitRatePct,25);}
  await command({id:'shutdown',type:'shutdown'});
});
