import test from 'node:test';
import assert from 'node:assert/strict';
import {runtimeFixture,chatReply} from './test-support/runtime-fixture.mjs';
import {serverEvents} from './monster-hero/provider.mjs';

test('Responses reasoning and call identities survive the real native Agent tool continuation',{timeout:20000},async t=>{
  let calls=0;const f=await runtimeFixture(t,{initialize:{tools:[{name:'gis_project_context',description:'Read map',parameters:{type:'object',properties:{}}}]},handler:(body,res)=>{
    const done=++calls===2;
    if(done){assert.ok(body.input.some(item=>item.type==='reasoning'&&item.encrypted_content==='fixture-encrypted'));assert.equal(body.input.filter(item=>item.type==='function_call'&&item.call_id==='call-1').length,1);}
    const output=done?[{id:'msg-1',type:'message',role:'assistant',content:[{type:'output_text',text:'已核对结果。',annotations:[]}],status:'completed'}]:[{id:'rs-1',type:'reasoning',summary:[],encrypted_content:'fixture-encrypted'},{id:'fc-1',type:'function_call',call_id:'call-1',name:'gis_project_context',arguments:'{}',status:'completed'}];
    const events=done?[]:[{type:'response.output_item.added',output_index:1,item:output[1]}];
    events.push({type:'response.completed',response:{output,usage:{input_tokens:120,output_tokens:30}}});res.writeHead(200,{'Content-Type':'text/event-stream'});res.end(events.map(value=>'data: '+JSON.stringify(value)+'\n\n').join(''));
  },onEvent:async(value,fixture)=>{if(value.event==='tool_call')await fixture.command({type:'tool_result',callId:value.callId,result:{count:2}});}});
  await f.configure({api:'openai-responses'});assert.equal((await f.prompt('查看当前地图')).success,true);assert.equal(calls,2);
});

test('SSE accepts CRLF and multiline data, rejects partial frames, and preserves Unicode separators',async()=>{
  const text='data: {"value":\r\ndata: "a\u2028b\u2029c"}\r\n\r\n';const values=[];
  for await(const value of serverEvents(new Response(text)))values.push(value);
  assert.equal(values[0].value,'a\u2028b\u2029c');
  await assert.rejects(async()=>{for await(const _value of serverEvents(new Response('data: {"value":1}'))){}},/断开/);
  let cancelled=false;const stream=new ReadableStream({start(controller){controller.enqueue(new TextEncoder().encode('data: {"value":2}\n\ndata: [DONE]\n\n'));},cancel(){cancelled=true;}});
  const ended=[];for await(const value of serverEvents(new Response(stream)))ended.push(value);
  assert.equal(ended[0].value,2);assert.equal(cancelled,true);
});

test('native automatic compaction emits actual start/end and continues the conversation',{timeout:30000},async t=>{
  let summaries=0;const f=await runtimeFixture(t,{handler:(body,res)=>{
    // The profile uses a separate 1024-token cap for native summary requests.
    if(body.max_tokens===1024){summaries++;return chatReply(res,'Summary: fixture history and pending intent.',{prompt_tokens:15000,completion_tokens:50,total_tokens:15050});}
    const first=body.messages.filter(item=>item.role==='user').length===1;
    chatReply(res,first?'可压缩的上下文记录。'.repeat(1600):'压缩后继续回答。',{prompt_tokens:first?29000:2000,completion_tokens:first?2000:20,total_tokens:first?31000:2020});
  }});
  await f.configure({contextWindow:16384});
  for(const input of ['第一轮记录','接着继续 '+'next '.repeat(5000),'继续 '+'next '.repeat(2500),'请回答当前任务'])assert.equal((await f.prompt(input)).success,true);
  assert.ok(summaries>0,JSON.stringify({diagnostics:await f.command({type:'diagnostics'}),events:f.events.filter(row=>row.event?.includes('compact')),requests:f.requests.map(row=>({cap:row.max_tokens,count:row.messages.length})),stderr:f.errors()}));
  assert.ok(f.events.some(row=>row.event==='context_compacting'));assert.ok(f.events.some(row=>row.event==='context_compacted'&&row.success));
});
