/** Opaque provider continuations are valid only for identical content and connection selection. */
import {createHash} from 'node:crypto';
const hash=value=>createHash('sha256').update(JSON.stringify(value)).digest('hex');
const contentHash=content=>hash(content.filter(block=>block.type!=='reasoning'));
const routeHash=value=>hash([value.api,value.baseUrl,value.modelId,value.apiKey??'',Object.entries(value.headers??{}).sort()]);
export function replayEnvelope(kind,connection,content,payload){return {response:{kind,version:1,route:routeHash(connection),content:contentHash(content),payload}};}
export function readReplay(message,connection,kind){const value=message.source?.replayState?.response;return value?.kind===kind&&value.version===1&&value.route===routeHash(connection)&&value.content===contentHash(message.content)?value.payload:undefined;}
