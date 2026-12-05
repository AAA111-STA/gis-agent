// Deterministic Unicode statistics, with explicit counting conventions.
import { readFile, stat } from 'node:fs/promises';
export function textStatistics(text) {
  if(typeof text!=='string'||text.length>2000000)throw new Error('文本须为不超过200万UTF-16单元的字符串。');
  const chars=Array.from(text),words=Array.from(new Intl.Segmenter(undefined,{granularity:'word'}).segment(text)).filter(item=>item.isWordLike);
  return {codePoints:chars.length,nonWhitespaceCodePoints:chars.filter(char=>!/\s/u.test(char)).length,graphemes:Array.from(new Intl.Segmenter(undefined,{granularity:'grapheme'}).segment(text)).length,hanCharacters:chars.filter(char=>/\p{Script=Han}/u.test(char)).length,wordSegments:words.length,lines:text.length?text.split(/\r\n|\r|\n/).length:0,utf8Bytes:Buffer.byteLength(text),convention:'Unicode code points include punctuation and whitespace; nonWhitespace excludes whitespace; graphemes count displayed clusters; wordSegments use Intl word segmentation, not a universal Chinese word-count standard'};
}
export function textStatisticsTool(format) {
  return {name:'text_statistics',label:'核对文字统计',executionMode:'parallel',description:'Count supplied text or an actual UTF-8 file reliably. Returns Unicode code points, visible clusters, non-whitespace count, Han characters, segmented words, lines and bytes with explicit conventions. Do not guess exact counts.',parameters:{type:'object',properties:{text:{type:'string'},path:{type:'string'}},oneOf:[{required:['text']},{required:['path']}]},
    async execute(_id,args,signal){let text=args.text;if(args.path!==undefined){const info=await stat(args.path);if(info.size>4*1024*1024)throw new Error('统计文件超过4MiB，请缩小范围。');text=new TextDecoder('utf-8',{fatal:true}).decode(await readFile(args.path,{signal}));}return format({...textStatistics(text),...(args.path&&{source:args.path}),...(!args.path&&{source:'supplied_text'})});}};
}
