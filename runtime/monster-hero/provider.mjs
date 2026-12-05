/** Provider wire translation only; the agent kernel owns the Agent Loop. */
import {LlmAdapter, LlmError, attributionHeaders} from './kernel.mjs';
import {readReplay,replayEnvelope} from './provider-replay.mjs';
import {streamOllama,streamAnthropic,streamGoogle} from './native-protocols.mjs';
import {modelPost} from './model-http.mjs';
import {requestImages,imageTarget,imageUrl} from './model-capabilities.mjs';

const textOf=content=>(content??[]).filter(block=>block.type==='text').map(block=>block.text).join('\n');

/** Keep encrypted reasoning and response item identities only for an unchanged route and content. */
function responseInput(messages,connection,versions) {
  return messages.flatMap(message=>{
    const replay=readReplay(message,connection,'monster-responses');
    if(message.role==='assistant'&&Array.isArray(replay))return replay;
    const images=message.content.filter(block=>block.type==='image').map(block=>({type:'input_image',image_url:imageUrl(block,versions)}));
    if(message.role==='tool')return [{type:'function_call_output',call_id:message.toolCallId,output:textOf(message.content)},...(images.length?[{role:'user',content:images}]:[])];
    const rows=[];const text=textOf(message.content);
    if(text||images.length)rows.push({role:message.role,content:images.length?[{type:'input_text',text},...images]:text});
    for(const block of message.content??[])if(block.type==='tool-call')rows.push({type:'function_call',call_id:block.id,name:block.name,arguments:block.arguments});
    return rows;
  });
}

/** Translate durable kernel messages without inventing tools or user inputs. */
export function chatMessages(messages,versions=new Map()) {
  return messages.flatMap(message=>{
    const row={role:message.role,content:textOf(message.content)};
    const images=message.content.filter(block=>block.type==='image').map(block=>({type:'image_url',image_url:{url:imageUrl(block,versions)}}));
    if(images.length&&message.role!=='tool')row.content=[{type:'text',text:row.content},...images];
    if(message.role==='tool')row.tool_call_id=message.toolCallId;
    if(message.role==='assistant') {
      const calls=message.content.filter(block=>block.type==='tool-call');
      if(calls.length)row.tool_calls=calls.map(call=>({id:call.id,type:'function',function:{name:call.name,arguments:call.arguments}}));
    }
    return images.length&&message.role==='tool'?[row,{role:'user',content:images}]:[row];
  });
}

/** Read SSE events with UTF-8 decoding, multi-line data, cancellation and bounded frames. */
export async function* serverEvents(response,signal) {
  let buffer='';const decoder=new TextDecoder();
  for await(const bytes of response.body) {
    signal?.throwIfAborted();buffer+=decoder.decode(bytes,{stream:true});
    if(buffer.length>16*1024*1024)throw new LlmError('模型流事件超过16 MiB。','INVALID_RESPONSE');
    while(true) {
      const match=/\r?\n\r?\n/u.exec(buffer);if(!match)break;
      const event=buffer.slice(0,match.index);buffer=buffer.slice(match.index+match[0].length);
      const data=event.split(/\r?\n/u).filter(line=>line.startsWith('data:')).map(line=>line.slice(5).trimStart()).join('\n');
      if(data==='[DONE]')return;
      if(!data)continue;
      yield JSON.parse(data);
    }
  }
  buffer+=decoder.decode();
  if(buffer.trim())throw new LlmError('模型流在完整事件之前断开。','INVALID_RESPONSE');
}

function tokenUsage(value) {
  if(!Number.isFinite(value.prompt_tokens??value.input_tokens)||!Number.isFinite(value.completion_tokens??value.output_tokens))return undefined;
  // DeepSeek 官方接口只返回 prompt_cache_hit_tokens（命中数），Ollama/OpenAI 兼容接口则用 cached_tokens。
  const prompt=value.prompt_tokens??value.input_tokens??0,cache=value.prompt_tokens_details?.cached_tokens??value.input_tokens_details?.cached_tokens??value.prompt_cache_hit_tokens??0;
  return {inputTokens:Math.max(0,prompt-cache),outputTokens:value.completion_tokens??value.output_tokens??0,cacheReadTokens:cache,
    ...(Number.isFinite(value.total_tokens)?{totalTokens:value.total_tokens}:{}),reasoningTokens:value.completion_tokens_details?.reasoning_tokens??value.output_tokens_details?.reasoning_tokens??0};
}

/** Mutable connection selection is captured once per request by the adapter. */
export class MonsterModelAdapter extends LlmAdapter {
  constructor(connection,attachments=()=>undefined) {super();this.connection=connection;this.attachments=attachments;}
  imageRequestTarget(_provider,_model,image){return imageTarget(image);}
  async resolveModel(provider,model) {
    const value=this.connection();
    return {provider,id:model,name:model,inputModalities:value.supportsImages===true?['text','image']:['text'],outputModalities:['text'],context:{contextWindow:value.contextWindow},defaultMaxTokens:value.maxTokens};
  }
  async *stream(options) {
    const connection={...this.connection()};
    if(!connection.baseUrl)throw new LlmError('请先配置模型服务地址。','INVALID_CONFIG');
    // 切换模型时内核会先用“上一个模型”压缩历史，但本适配器只服务当前配置的模型；
    // 若沿用旧模型 ID，请求会发到新地址却带旧模型名，被服务端拒绝（404）。统一用当前模型。
    if(connection.modelId)options={...options,model:connection.modelId};
    const protocol=connection.api??'openai-completions';
    options=await requestImages(options,connection,this.attachments());
    if(protocol==='ollama-chat')return yield* streamOllama(connection,options);
    if(protocol==='anthropic-messages')return yield* streamAnthropic(connection,options,serverEvents);
    if(protocol==='google-generative-ai')return yield* streamGoogle(connection,options,serverEvents);
    if(protocol!=='openai-completions'&&protocol!=='openai-responses')throw new LlmError('此模型协议迁移尚未就绪：'+protocol,'UNSUPPORTED_API');
    const base=connection.baseUrl.replace(/\/$/u,''),responses=protocol==='openai-responses';
    const endpoint=base+(responses?'/responses':'/chat/completions');
    const messages=chatMessages(options.messages,options.requestImages);
    const body={model:options.model,stream:true,...(connection.disableResponseStorage===false?{}:{store:false})};
    if(responses) {
      body.max_output_tokens=options.maxTokens;
      body.input=responseInput(options.messages,connection,options.requestImages);
      body.include=['reasoning.encrypted_content'];
      body.tools=options.tools?.map(tool=>({type:'function',name:tool.name,description:tool.description,parameters:tool.parameters,strict:false}));
    } else {
      body.messages=messages;body.max_tokens=options.maxTokens;body.stream_options={include_usage:true};
      body.tools=options.tools?.map(tool=>({type:'function',function:{name:tool.name,description:tool.description,parameters:tool.parameters}}));
    }
    const effort=connection.thinking;
    if(['none','minimal','low','medium','high','xhigh'].includes(effort)) {
      if(responses)body.reasoning={effort};else body.reasoning_effort=effort;
    }
    if(options.temperature!==undefined)body.temperature=options.temperature;
    const headers={...attributionHeaders(),...connection.headers,'Content-Type':'application/json'};
    if(connection.apiKey)headers.Authorization='Bearer '+connection.apiKey;
    const response=await modelPost(endpoint,body,headers,options.signal);
    let text='',reasoning='',textStarted=false,reasoningStarted=false,finish,usage,rawOutput;
    const calls=new Map(),order=[],rawItems=new Map();
    for await(const event of serverEvents(response,options.signal)) {
      if(event.error)throw new LlmError('模型流返回错误，请检查服务状态。','PROVIDER_ERROR');
      let delta='',thinking='';
      if(responses) {
        if(event.type==='response.output_text.delta')delta=event.delta??'';
        if(event.type==='response.output_item.added'&&event.item?.type==='function_call') {
          const index=event.output_index+2,call={index,id:event.item.call_id,name:event.item.name,arguments:event.item.arguments??''};calls.set(event.output_index,call);
          yield {type:'block-start',index,blockType:'tool-call'};
          order.push(index);
          yield {type:'tool-call-delta',index,id:call.id,name:call.name,argumentsDelta:call.arguments};
        }
        if(event.type==='response.function_call_arguments.delta') {
          const call=calls.get(event.output_index);if(!call)throw new LlmError('工具参数缺少调用起始事件。','INVALID_RESPONSE');
          call.arguments+=event.delta;yield {type:'tool-call-delta',index:call.index,id:call.id,argumentsDelta:event.delta};
        }
        if(event.type==='response.output_item.done')rawItems.set(event.output_index,event.item);
        if(event.type==='response.completed'||event.type==='response.incomplete') {finish=event.type==='response.incomplete'?'length':'stop';usage=event.response?.usage;rawOutput=event.response?.output??[...rawItems].sort((a,b)=>a[0]-b[0]).map(item=>item[1]);break;}
        if(event.type==='response.failed')throw new LlmError('模型生成失败，请检查服务状态。','PROVIDER_ERROR');
      } else {
        const choice=event.choices?.[0];delta=choice?.delta?.content??'';thinking=choice?.delta?.reasoning_content??'';
        for(const item of choice?.delta?.tool_calls??[]) {
          let call=calls.get(item.index);
          if(!call) {call={index:item.index+2,id:item.id,name:item.function?.name??'',arguments:''};calls.set(item.index,call);yield {type:'block-start',index:call.index,blockType:'tool-call'};}
          if(item.id)call.id=item.id;if(item.function?.name)call.name=item.function.name;
          const fragment=item.function?.arguments??'';call.arguments+=fragment;
          yield {type:'tool-call-delta',index:call.index,id:call.id,name:call.name,argumentsDelta:fragment};
        }
        if(choice?.finish_reason)finish=choice.finish_reason;if(event.usage)usage=event.usage;
      }
      if(delta) {if(!textStarted){textStarted=true;order.push(0);yield {type:'block-start',index:0,blockType:'text'};}text+=delta;yield {type:'text-delta',index:0,text:delta};}
      if(thinking) {if(!reasoningStarted){reasoningStarted=true;yield {type:'block-start',index:1,blockType:'reasoning'};}reasoning+=thinking;yield {type:'reasoning-delta',index:1,text:thinking};}
    }
    if(!finish)throw new LlmError('模型响应流未收到结束事件。','INVALID_RESPONSE');
    // Some compatible relays deliver text only in the terminal response item.
    // Recover actual final text, never promote private reasoning into an answer.
    if(responses&&!textStarted&&Array.isArray(rawOutput)){
      text=rawOutput.flatMap(item=>item.type==='message'?(item.content??[]):[]).map(block=>block.type==='output_text'?block.text:block.type==='refusal'?block.refusal:'').join('');
      if(text){textStarted=true;order.push(0);yield {type:'block-start',index:0,blockType:'text'};yield {type:'text-delta',index:0,text};}
    }
    if(textStarted)yield {type:'block-end',index:0,block:{type:'text',text}};
    if(reasoningStarted)yield {type:'block-end',index:1,block:{type:'reasoning',text:reasoning}};
    for(const call of calls.values())yield {type:'block-end',index:call.index,block:{type:'tool-call',id:call.id,name:call.name,arguments:call.arguments}};
    const normalized=usage&&tokenUsage(usage);if(normalized)yield {type:'usage',usage:normalized};
    const canonical=order.map(index=>index===0?{type:'text',text}:[...calls.values()].find(call=>call.index===index)).filter(Boolean).map(block=>block.type==='text'?block:{type:'tool-call',id:block.id,name:block.name,arguments:block.arguments});
    yield {type:'finish',reason:{kind:finish==='length'?'max-tokens':calls.size?'tool-calls':'stop'},
      ...(responses&&rawOutput?.length?{replayState:replayEnvelope('monster-responses',connection,canonical,rawOutput)}:{})};
  }
}
