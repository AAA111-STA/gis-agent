/** Bounded provider-error decoding; never echo a proxy response body or credentials. */
import {LlmError,attributionHeaders} from './deepseek.mjs';
import {modelConnectionError} from '../host-tools/model-discovery.mjs';
export async function modelPost(url,body,headers,signal) {
  let response;
  try{response=await fetch(url,{method:'POST',headers:{...attributionHeaders(),...headers,'Content-Type':'application/json'},body:JSON.stringify(body),signal,redirect:'error'});}
  catch(error){signal?.throwIfAborted();throw modelConnectionError(error,url);}
  if(response.ok)return response;
  let text='',code;
  try{for await(const bytes of response.body){text+=new TextDecoder().decode(bytes);if(text.length>65536)break;}const value=JSON.parse(text);code=value.error?.code??value.error?.type;}
  catch(error){/* Error-body shape is optional; HTTP status remains authoritative. */}
  const overflow=response.status===413||['context_length_exceeded','context_window_exceeded','prompt_too_long'].includes(code);
  throw new LlmError(overflow?'模型上下文超过服务上限，将由内核尝试压缩。':'模型服务返回 HTTP '+response.status+'，请检查服务地址、模型ID或凭据。',overflow?'CONTEXT_WINDOW_EXCEEDED':'HTTP_'+response.status,{status:response.status});
}
