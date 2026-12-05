/** Request projections and configured prices; never infer capabilities from a relay alias. */
import {LlmError,projectOffloadedImages,offloadedImageText} from './deepseek.mjs';

export function imageTarget(image) {
  const scale=Math.min(1,2048/Math.max(image.width,image.height));
  return {width:Math.max(1,Math.round(image.width*scale)),height:Math.max(1,Math.round(image.height*scale)),maxImageBytes:4*1024*1024,imageTargetBytes:1024*1024};
}

export async function requestImages(options,connection,attachments) {
  const messages=projectOffloadedImages(options.messages,ref=>offloadedImageText(ref,attachments?.imageHostPath(ref)?{readonlyPath:attachments.imageHostPath(ref)}:undefined));
  const versions=new Map();let bytes=0,count=0;
  for(const message of messages)for(const block of message.content??[])if(block.type==='image') {
    if(connection.supportsImages!==true||!attachments)throw new LlmError('此模型未声明图片能力；请在模型设置中确认支持图片输入。','UNSUPPORTED_CONTENT');
    const ref=block.attachment;
    if(++count>20)throw new LlmError('单次模型请求的图片数量超过20张，请减少图片或压缩上下文。','UNSUPPORTED_CONTENT');
    let version=versions.get(ref.attachmentId);
    if(!version){const value=await attachments.readImageRequest(ref,imageTarget(ref),options.signal);version={mediaType:value.mediaType,data:Buffer.from(value.data).toString('base64'),bytes:value.bytes};versions.set(ref.attachmentId,version);}
    bytes+=version.bytes;if(bytes>16*1024*1024)throw new LlmError('单次模型请求图片总量超过16 MiB，请减少图片或压缩上下文。','UNSUPPORTED_CONTENT');
  }
  return {...options,messages,requestImages:versions};
}

export const imageVersion=(block,versions)=>versions.get(block.attachment.attachmentId);
export const imageUrl=(block,versions)=>{const value=imageVersion(block,versions);return 'data:'+value.mediaType+';base64,'+value.data;};

export function validateCost(value) {
  if(value==null)return;
  if(typeof value!=='object'||Array.isArray(value)||!['$','¥','€'].includes(value.currency??'$'))throw new Error('模型单价或货币设置无效。');
  for(const key of ['input','output','cacheRead','cacheWrite'])if(value[key]!==undefined&&(!Number.isFinite(value[key])||value[key]<0))throw new Error('每百万 Token 单价须为非负数字。');
}

export function configuredCost(model,usage) {
  const price=model?.cost;if(!price)return undefined;
  const input=(usage.uncachedInputTokens??0)*(price.input??0)/1e6,output=(usage.outputTokens??0)*(price.output??0)/1e6;
  const cacheRead=(usage.cachedInputTokens??0)*(price.cacheRead??0)/1e6,cacheWrite=(usage.cacheWriteTokens??0)*(price.cacheWrite??0)/1e6;
  return {currency:price.currency??'$',source:'custom',input,output,cacheRead,cacheWrite,total:input+output+cacheRead+cacheWrite,
    cacheUnpriced:((usage.cachedInputTokens??0)>0&&!price.cacheRead)||((usage.cacheWriteTokens??0)>0&&!price.cacheWrite)};
}
