/** Additional provider wire formats expressed in the agent kernel's streaming vocabulary. */
import {randomUUID} from 'node:crypto';
import {LlmError,attributionHeaders} from './kernel.mjs';
import {modelPost as post} from './model-http.mjs';
import {readReplay,replayEnvelope} from './provider-replay.mjs';
import {imageVersion} from './model-capabilities.mjs';

const textOf=content=>(content??[]).filter(block=>block.type==='text').map(block=>block.text).join('\n');
const finish=(reason,calls,replayState)=>({type:'finish',reason:{kind:reason==='length'||reason==='max_tokens'||reason==='MAX_TOKENS'?'max-tokens':calls?'tool-calls':'stop'},...(replayState?{replayState}:{})});
async function* jsonLines(body,signal){let buffer='';const decoder=new TextDecoder();for await(const bytes of body){signal?.throwIfAborted();buffer+=decoder.decode(bytes,{stream:true});if(buffer.length>16*1024*1024)throw new LlmError('Ollama事件过大。','INVALID_RESPONSE');let cut;while((cut=buffer.indexOf('\n'))>=0){const line=buffer.slice(0,cut);buffer=buffer.slice(cut+1);if(line.trim())yield JSON.parse(line);}}buffer+=decoder.decode();if(buffer.trim())yield JSON.parse(buffer);}

/** Explicitly set the real loaded Ollama context and output budgets. */
export async function* streamOllama(connection,options) {
  const base=connection.baseUrl.replace(/\/(?:v1|api)\/?$/u,'').replace(/\/$/u,'');
  const names=new Map();for(const message of options.messages)for(const block of message.content)if(block.type==='tool-call')names.set(block.id,block.name);
  const messages=options.messages.flatMap(message=>{const images=message.content.filter(block=>block.type==='image').map(block=>imageVersion(block,options.requestImages).data);const row={role:message.role==='developer'?'system':message.role,content:textOf(message.content),
    ...(message.role==='tool'?{tool_name:names.get(message.toolCallId)}:{}),
    ...(message.role==='assistant'&&message.content.some(block=>block.type==='tool-call')?{tool_calls:message.content.filter(block=>block.type==='tool-call').map(block=>({function:{name:block.name,arguments:JSON.parse(block.arguments)}}))}:{})};
    return images.length&&message.role==='tool'?[row,{role:'user',content:'',images}]:[{...row,...(images.length?{images}:{})}];});
  const body={model:options.model,messages,stream:true,options:{num_ctx:connection.contextWindow,num_predict:options.maxTokens??connection.maxTokens},
    ...(connection.thinking==='off'||connection.thinking==='none'||connection.thinking===false?{think:false}:{}),
    tools:options.tools?.map(tool=>({type:'function',function:{name:tool.name,description:tool.description,parameters:tool.parameters}}))};
  const response=await post(base+'/api/chat',body,connection.headers,options.signal);
  let text='',thinking='',textStarted=false,thinkingStarted=false,ended=false,index=2,calls=0;
  for await(const value of jsonLines(response.body,options.signal)){
      if(value.error)throw new LlmError('Ollama返回错误，请检查服务日志和模型ID。','PROVIDER_ERROR');
      if(value.message?.content){if(!textStarted){textStarted=true;yield {type:'block-start',index:0,blockType:'text'};}text+=value.message.content;yield {type:'text-delta',index:0,text:value.message.content};}
      if(value.message?.thinking){if(!thinkingStarted){thinkingStarted=true;yield {type:'block-start',index:1,blockType:'reasoning'};}thinking+=value.message.thinking;yield {type:'reasoning-delta',index:1,text:value.message.thinking};}
      for(const item of value.message?.tool_calls??[]){const id=item.id??randomUUID(),name=item.function.name,args=typeof item.function.arguments==='string'?item.function.arguments:JSON.stringify(item.function.arguments??{});
        yield {type:'block-start',index,blockType:'tool-call'};yield {type:'tool-call-delta',index,id,name,argumentsDelta:args};yield {type:'block-end',index,block:{type:'tool-call',id,name,arguments:args}};index++;calls++;}
      if(value.done){ended=true;if(textStarted)yield {type:'block-end',index:0,block:{type:'text',text}};if(thinkingStarted)yield {type:'block-end',index:1,block:{type:'reasoning',text:thinking}};
        if(Number.isFinite(value.prompt_eval_count)&&Number.isFinite(value.eval_count))yield {type:'usage',usage:{inputTokens:value.prompt_eval_count,outputTokens:value.eval_count,totalTokens:value.prompt_eval_count+value.eval_count}};
        yield finish(value.done_reason,calls);
        return;
      }
  }
  if(!ended)throw new LlmError('Ollama流未返回done结束事件。','INVALID_RESPONSE');
}

export async function* streamAnthropic(connection,options,events) {
  const content=blocks=>blocks.flatMap(block=>block.type==='text'?[{type:'text',text:block.text}]:block.type==='image'?[{type:'image',source:{type:'base64',media_type:imageVersion(block,options.requestImages).mediaType,data:imageVersion(block,options.requestImages).data}}]:block.type==='tool-call'?[{type:'tool_use',id:block.id,name:block.name,input:JSON.parse(block.arguments)}]:[]);
  const system=options.messages.filter(message=>message.role==='system'||message.role==='developer').map(message=>textOf(message.content)).join('\n');
  const messages=options.messages.filter(message=>message.role!=='system'&&message.role!=='developer').map(message=>{
    if(message.role==='tool')return {role:'user',content:[{type:'tool_result',tool_use_id:message.toolCallId,content:content(message.content),is_error:message.isError===true}]};
    return {role:message.role,content:content(message.content)};
  });
  const base=connection.baseUrl.replace(/\/$/u,''),url=base+(new URL(base).pathname==='/'?'/v1/messages':'/messages');
  const response=await post(url,{model:options.model,system,messages,max_tokens:options.maxTokens??connection.maxTokens,stream:true,tools:options.tools?.map(tool=>({name:tool.name,description:tool.description,input_schema:tool.parameters}))},
    {...connection.headers,'x-api-key':connection.apiKey??'','anthropic-version':'2023-06-01'},options.signal);
  const blocks=new Map();let usage={},reason,ended=false,calls=0;
  for await(const value of events(response,options.signal)){
    if(value.type==='error')throw new LlmError('模型返回错误，请检查服务状态。','PROVIDER_ERROR');
    if(value.type==='message_start')usage={...value.message?.usage};
    if(value.type==='content_block_start'){
      const raw=value.content_block,block=raw.type==='tool_use'?{type:'tool-call',id:raw.id,name:raw.name,arguments:Object.keys(raw.input??{}).length?JSON.stringify(raw.input):''}:raw.type==='thinking'?{type:'reasoning',text:raw.thinking??''}:{type:'text',text:raw.text??''};
      blocks.set(value.index,block);yield {type:'block-start',index:value.index,blockType:block.type};
      if(block.type==='tool-call'){calls++;yield {type:'tool-call-delta',index:value.index,id:block.id,name:block.name,argumentsDelta:''};}
      else if(block.text)yield {type:block.type==='text'?'text-delta':'reasoning-delta',index:value.index,text:block.text};
    }
    if(value.type==='content_block_delta'){
      const block=blocks.get(value.index);if(!block)throw new LlmError('模型内容块缺少起始事件。','INVALID_RESPONSE');
      if(value.delta.type==='input_json_delta'){block.arguments+=value.delta.partial_json;yield {type:'tool-call-delta',index:value.index,id:block.id,argumentsDelta:value.delta.partial_json};}
      else if(value.delta.type==='text_delta'||value.delta.type==='thinking_delta'){const text=value.delta.text??value.delta.thinking??'';block.text+=text;yield {type:block.type==='text'?'text-delta':'reasoning-delta',index:value.index,text};}
    }
    if(value.type==='content_block_stop'){const block=blocks.get(value.index);if(block){if(block.type==='tool-call'&&!block.arguments)block.arguments='{}';yield {type:'block-end',index:value.index,block};}}
    if(value.type==='message_delta'){usage={...usage,...value.usage};reason=value.delta?.stop_reason;}
    if(value.type==='message_stop'){ended=true;if(Number.isFinite(usage.input_tokens)&&Number.isFinite(usage.output_tokens))yield {type:'usage',usage:{inputTokens:usage.input_tokens,outputTokens:usage.output_tokens,cacheReadTokens:usage.cache_read_input_tokens??0,cacheWriteTokens:usage.cache_creation_input_tokens??0}};yield finish(reason,calls);return;}
  }
  if(!ended)throw new LlmError('模型流未返回message_stop。','INVALID_RESPONSE');
}

export async function* streamGoogle(connection,options,events) {
  const image=block=>({inlineData:{mimeType:imageVersion(block,options.requestImages).mediaType,data:imageVersion(block,options.requestImages).data}});
  const names=new Map();for(const message of options.messages)for(const block of message.content)if(block.type==='tool-call')names.set(block.id,block.name);
  const system=options.messages.filter(message=>['system','developer'].includes(message.role)).map(message=>textOf(message.content)).join('\n');
  const contents=options.messages.filter(message=>!['system','developer'].includes(message.role)).map(message=>({role:message.role==='assistant'?'model':'user',parts:message.role==='tool'?[{functionResponse:{name:names.get(message.toolCallId)??'tool',response:{result:textOf(message.content)}}},...message.content.filter(block=>block.type==='image').map(image)]:readReplay(message,connection,'monster-google')??message.content.flatMap(block=>block.type==='text'?[{text:block.text}]:block.type==='image'?[image(block)]:block.type==='tool-call'?[{functionCall:{name:block.name,args:JSON.parse(block.arguments)}}]:[])}));
  const base=connection.baseUrl.replace(/\/$/u,''),url=base+'/models/'+encodeURIComponent(options.model.replace(/^models\//u,''))+':streamGenerateContent?alt=sse';
  const response=await post(url,{contents,systemInstruction:{parts:[{text:system}]},generationConfig:{maxOutputTokens:options.maxTokens??connection.maxTokens},tools:options.tools?.length?[{functionDeclarations:options.tools.map(tool=>({name:tool.name,description:tool.description,parameters:tool.parameters}))}]:undefined},{...connection.headers,'x-goog-api-key':connection.apiKey??''},options.signal);
  let index=0,calls=0,reason,usage,text='',thinking='',textIndex,thinkingIndex;const rawParts=[],canonical=[];
  for await(const value of events(response,options.signal)){
    if(value.error)throw new LlmError('模型返回错误，请检查服务状态。','PROVIDER_ERROR');const candidate=value.candidates?.[0];
    for(const part of candidate?.content?.parts??[]){if(typeof part.text==='string'||part.functionCall)rawParts.push(part);if(typeof part.text==='string'){
      if(part.thought){if(thinkingIndex===undefined){thinkingIndex=index++;canonical[thinkingIndex]={type:'reasoning',text:''};yield {type:'block-start',index:thinkingIndex,blockType:'reasoning'};}thinking+=part.text;canonical[thinkingIndex].text=thinking;yield {type:'reasoning-delta',index:thinkingIndex,text:part.text};}
      else {if(textIndex===undefined){textIndex=index++;canonical[textIndex]={type:'text',text:''};yield {type:'block-start',index:textIndex,blockType:'text'};}text+=part.text;canonical[textIndex].text=text;yield {type:'text-delta',index:textIndex,text:part.text};}}
      if(part.functionCall){const call=part.functionCall,id=call.id??randomUUID(),args=JSON.stringify(call.args??{});canonical[index]={type:'tool-call',id,name:call.name,arguments:args};yield {type:'block-start',index,blockType:'tool-call'};yield {type:'tool-call-delta',index,id,name:call.name,argumentsDelta:args};yield {type:'block-end',index,block:canonical[index]};index++;calls++;}}
    if(candidate?.finishReason)reason=candidate.finishReason;if(value.usageMetadata)usage=value.usageMetadata;
    if(reason&&usage)break;
  }
  if(!reason)throw new LlmError('模型流缺少finishReason。','INVALID_RESPONSE');
  if(textIndex!==undefined)yield {type:'block-end',index:textIndex,block:{type:'text',text}};if(thinkingIndex!==undefined)yield {type:'block-end',index:thinkingIndex,block:{type:'reasoning',text:thinking}};
  if(usage&&Number.isFinite(usage.promptTokenCount)&&Number.isFinite(usage.candidatesTokenCount))yield {type:'usage',usage:{inputTokens:Math.max(0,usage.promptTokenCount-(usage.cachedContentTokenCount??0)),cacheReadTokens:usage.cachedContentTokenCount??0,outputTokens:usage.candidatesTokenCount+(usage.thoughtsTokenCount??0),reasoningTokens:usage.thoughtsTokenCount??0,totalTokens:usage.totalTokenCount}};
  yield finish(reason,calls,replayEnvelope('monster-google',connection,canonical,rawParts));
}
