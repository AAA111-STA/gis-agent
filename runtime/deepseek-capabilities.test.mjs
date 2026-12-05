import test from 'node:test';
import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {once} from 'node:events';
import {writeFile} from 'node:fs/promises';
import {join} from 'node:path';
import {MonsterModelAdapter} from './monster-hero/provider.mjs';
import {configuredCost,validateCost} from './monster-hero/model-capabilities.mjs';
import {runtimeFixture,chatReply} from './test-support/runtime-fixture.mjs';
import {modelConnectionError} from './host-tools/model-discovery.mjs';

// Valid 1x1 red PNG fixture from DeepSeek Harness tool-fs tests (MIT).
const png='iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC';
const pixels=Buffer.from(png,'base64');
const ref={attachmentId:'sha256:fixture',mediaType:'image/png',bytes:pixels.length,width:1,height:1,name:'preview.png'};
const options={provider:'monster-model',model:'fixture',maxTokens:128,signal:new AbortController().signal,messages:[{role:'user',content:[{type:'text',text:'Inspect this image.'},{type:'image',attachment:ref}]}]};
for(const api of ['openai-completions','openai-responses','anthropic-messages','google-generative-ai','ollama-chat'])test(api+' transmits actual admitted image bytes without changing durable history',async t=>{
  let received,reads=0;
  const server=createServer(async(req,res)=>{
    const chunks=[];for await(const part of req)chunks.push(part);received=JSON.parse(Buffer.concat(chunks));
    const event=api==='openai-completions'?{choices:[{delta:{content:'Viewed.'},finish_reason:'stop'}]}:api==='openai-responses'?{type:'response.completed',response:{output:[{type:'message',content:[{type:'output_text',text:'Viewed.'}]}]}}:api==='google-generative-ai'?{candidates:[{content:{parts:[{text:'Viewed.'}]},finishReason:'STOP'}],usageMetadata:{promptTokenCount:10,candidatesTokenCount:2}}:undefined;
    if(api==='ollama-chat')res.end(JSON.stringify({message:{content:'Viewed.'},done:true,prompt_eval_count:10,eval_count:2}));
    else if(api==='anthropic-messages')res.end([{type:'message_start',message:{usage:{input_tokens:10,output_tokens:2}}},{type:'message_delta',delta:{stop_reason:'end_turn'}},{type:'message_stop'}].map(value=>'data: '+JSON.stringify(value)+'\n\n').join(''));
    else res.end('data: '+JSON.stringify(event)+'\n\n');
  });server.listen(0,'127.0.0.1');await once(server,'listening');t.after(()=>{server.closeAllConnections();server.close();});
  const model={api,baseUrl:'http://127.0.0.1:'+server.address().port+'/v1',supportsImages:true};
  const adapter=new MonsterModelAdapter(()=>model,()=>({readImageRequest:async(actual,target)=>{reads++;assert.deepEqual(actual,ref);assert.equal(target.width,1);return {mediaType:'image/png',bytes:pixels.length,data:pixels};}}));
  assert.ok((await adapter.resolveModel('monster-model','fixture')).inputModalities.includes('image'));
  const unchanged=JSON.stringify(options.messages);for await(const _chunk of adapter.stream(options)){}
  assert.equal(reads,1);assert.equal(JSON.stringify(options.messages),unchanged);assert.ok(JSON.stringify(received).includes(png));
  model.supportsImages=false;await assert.rejects(async()=>{for await(const _chunk of adapter.stream(options)){}},/图片/);assert.equal(reads,1);
});

test('native read_image uses the real attachment store and returns pixels to the model',{timeout:25000},async t=>{
  let step=0;
  const f=await runtimeFixture(t,{handler:(body,res)=>{
    if(step++===0)return chatReply(res,{name:'read_image',args:{file_path:join(f.root,'preview.png')}});
    const image=body.messages.flatMap(row=>Array.isArray(row.content)?row.content:[]).find(block=>block.type==='image_url');
    assert.match(image?.image_url?.url??'',/^data:image\/(?:png|jpeg|webp);base64,/);chatReply(res,'已收到本轮图片。');
  }});
  await writeFile(join(f.root,'preview.png'),pixels);await f.configure({supportsImages:true});const end=await f.prompt('查看引用的 preview.png');assert.equal(end.success,true,JSON.stringify({events:f.events,stderr:f.errors()}));
  assert.ok(f.events.some(row=>row.event==='tool_end'&&row.name==='read_image'&&!row.isError));assert.equal(step,2);
});

test('configured prices use disjoint real usage and survive native loop metrics',{timeout:20000},async t=>{
  const price={currency:'¥',input:2,output:8,cacheRead:.2,cacheWrite:0};
  validateCost(price);assert.throws(()=>validateCost({input:-1}),/非负/);assert.equal(configuredCost({},{}),undefined);
  const f=await runtimeFixture(t,{handler:(_body,res)=>chatReply(res,'已回答。',{prompt_tokens:100,prompt_tokens_details:{cached_tokens:40},completion_tokens:20,total_tokens:120})});
  await f.configure({cost:price});assert.equal((await f.prompt('你好')).success,true);
  const value=f.events.findLast(row=>row.event==='run_metrics');assert.equal(value.precision,'reported');assert.equal(value.cost.currency,'¥');assert.equal(value.cost.source,'custom');
  assert.equal(value.cost.total,(60*2+40*.2+20*8)/1e6);assert.equal(value.cost.input,60*2/1e6);assert.equal(value.cost.cacheRead,40*.2/1e6);assert.equal(value.cost.output,20*8/1e6);
});

test('connection failure reports unknown context and a subsequent native turn can reply',{timeout:20000},async t=>{
  const reset=()=>new TypeError('fetch failed',{cause:{code:'ECONNRESET'}});
  assert.doesNotMatch(modelConnectionError(reset(),'https://fixture.invalid/v1').message,/服务已启动/);
  assert.match(modelConnectionError(reset(),'http://127.0.0.1:11434/v1').message,/本地模型服务/);
  const f=await runtimeFixture(t,{handler:(_body,res)=>res.destroy()});
  const failed=await f.prompt('本轮模拟连接中断');assert.equal(failed.success,false);
  const metrics=f.events.findLast(row=>row.event==='run_metrics');assert.equal(metrics.context.usage,null);assert.equal(metrics.inputComplete,false);
  assert.ok(f.events.some(row=>row.event==='error'&&row.message.includes('无法连接模型服务')));
  f.handler=(_body,res)=>chatReply(res,'连接恢复后正常回复。');assert.equal((await f.prompt('下一轮')).success,true);
});
