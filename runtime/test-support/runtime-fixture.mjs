/** Integration fixture runs the normal source-built dsh profile, never a substitute Agent Loop. */
import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {randomUUID} from 'node:crypto';
import {stopTree} from '../monster-hero/terminal.mjs';

export function chatReply(res,content,usage={prompt_tokens:100,completion_tokens:20,total_tokens:120}) {
  const tool=typeof content!=='string',delta=tool?{content:content.text,tool_calls:[{index:0,id:randomUUID(),type:'function',function:{name:content.name,arguments:JSON.stringify(content.args??{})}}]}:{content};
  res.writeHead(200,{'Content-Type':'text/event-stream'});
  res.end([{choices:[{index:0,delta,finish_reason:null}]},{choices:[{index:0,delta:{},finish_reason:tool?'tool_calls':'stop'}],usage}].map(value=>'data: '+JSON.stringify(value)+'\n\n').join('')+'data: [DONE]\n\n');
}
export async function runtimeFixture(t,options={}) {
  const root=options.root??await mkdtemp(join(tmpdir(),'monster-native-'));
  const events=[],requests=[],waiters=[],pending=new Map();let buffer='',errors='',exited=false,ready=false;
  const fixture={root,events,requests,handler:options.handler??((_body,res)=>chatReply(res,'正常回答。')),onEvent:options.onEvent};
  const server=createServer(async(req,res)=>{try{const chunks=[];for await(const chunk of req)chunks.push(chunk);const body=JSON.parse(Buffer.concat(chunks));requests.push(body);await fixture.handler(body,res,req);}catch(error){errors+=error.stack;res.writeHead(500);res.end();}});
  server.listen(0,'127.0.0.1');await once(server,'listening');
  const node=process.env.MONSTER_TEST_NODE??fileURLToPath(new URL('../toolchain/node-v24.22.3-win-x64/node.exe',import.meta.url));
  const entry=process.env.MONSTER_TEST_ENTRY??fileURLToPath(new URL('../index.mjs',import.meta.url));
  const child=spawn(node,[entry],{windowsHide:true,env:{...process.env,MONSTER_HERO_HOME:root,npm_config_cache:join(root,'npm-cache'),npm_config_update_notifier:'false'},stdio:['pipe','pipe','pipe']});
  const rejectAll=error=>{for(const value of pending.values())value.reject(error);pending.clear();for(const waiter of waiters.splice(0))waiter.reject(error);};
  child.stderr.on('data',chunk=>errors=(errors+chunk).slice(-32768));
  fixture.errors=()=>errors;
  child.once('error',rejectAll);child.once('exit',(code,signal)=>{exited=true;rejectAll(new Error('runtime exited '+code+'/'+signal+' '+errors));});
  const exit=once(child,'exit');
  fixture.send=value=>child.stdin.write(JSON.stringify(value)+'\n');
  child.stdout.on('data',chunk=>{buffer+=chunk;const lines=buffer.split('\n');buffer=lines.pop();for(const line of lines){if(!line.trim())continue;let value;try{value=JSON.parse(line);}catch(error){rejectAll(new Error('Invalid JSONL: '+line.slice(0,500)));continue;}events.push(value);if(value.event==='ready')ready=true;
    if(value.type==='response'){const resolver=pending.get(value.id);pending.delete(value.id);resolver?.resolve(value);}
    if(fixture.onEvent)Promise.resolve(fixture.onEvent(value,fixture)).catch(rejectAll);
    for(const waiter of [...waiters])if(waiter.test(value)){waiters.splice(waiters.indexOf(waiter),1);waiter.resolve(value);}
  }});
  fixture.wait=(test,after=0,timeout=15000)=>{const found=events.slice(after).find(test);if(found)return Promise.resolve(found);return new Promise((resolve,reject)=>{const waiter={test,resolve:value=>{clearTimeout(timer);resolve(value);},reject:error=>{clearTimeout(timer);reject(error);}};const timer=setTimeout(()=>{waiters.splice(waiters.indexOf(waiter),1);reject(new Error('Runtime wait timed out. '+errors+' Recent: '+JSON.stringify(events.slice(-5))));},timeout);waiters.push(waiter);});};
  fixture.raw=async value=>{value={...value,id:value.id??randomUUID()};const result=new Promise((resolve,reject)=>{const timer=setTimeout(()=>{pending.delete(value.id);reject(new Error('Command timeout '+value.type+' '+errors));},15000);pending.set(value.id,{resolve:value=>{clearTimeout(timer);resolve(value);},reject:error=>{clearTimeout(timer);reject(error);}});});fixture.send(value);return result;};
  fixture.command=async value=>{const result=await fixture.raw(value);assert.equal(result.success,true,JSON.stringify(result));return result.result;};
  fixture.configure=async extra=>fixture.command({type:'configure_model',model:{provider:'fixture',modelId:'fixture',api:'openai-completions',baseUrl:'http://127.0.0.1:'+server.address().port+'/v1',contextWindow:32768,maxTokens:4096,...extra}});
  fixture.prompt=async text=>{const after=events.length;await fixture.command({type:'prompt',text});return fixture.wait(value=>value.event==='run_end',after);};
  fixture.close=async()=>{if(!exited&&ready)try{await fixture.command({type:'shutdown'});}catch(error){/* fall back to killing only this owned child */}if(!exited)await stopTree(child);await exit.catch(()=>{});};
  t.after(async()=>{await fixture.close();server.closeAllConnections();await new Promise(resolve=>server.close(resolve));if(!options.root)await rm(root,{recursive:true,force:true});});
  await fixture.wait(value=>value.event==='ready');
  await fixture.command({type:'initialize',project:{researchRoot:root},permissions:{mode:'full',root},...options.initialize});
  await fixture.configure();return fixture;
}
