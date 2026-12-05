/** Start the locally built DeepSeek CLI profile used by Monster Hero's native UI. */
import {mkdir,readFile} from 'node:fs/promises';
import {writeState} from './monster-hero/storage.mjs';
import {fileURLToPath,pathToFileURL} from 'node:url';
import {join,resolve} from 'node:path';
import {homedir} from 'node:os';

const root=fileURLToPath(new URL('.',import.meta.url));
const home=resolve(process.env.MONSTER_HERO_HOME??process.env.GIS_AGENT_DATA_DIR??join(process.env.LOCALAPPDATA??homedir(),'GISAgent','settings'),'deepseek');
const profile=join(home,'profiles','monster-hero');await mkdir(profile,{recursive:true});
const manifest={private:true,type:'module',dsh:{profile:{bundles:['@deepseek-ai/dsh-base']}}};
await writeState(join(profile,'package.json'),manifest);
const plugin=fileURLToPath(new URL('monster-hero/plugin.mjs',import.meta.url));
const patch=[
  {id:'hmr',disabled:true},
  {id:'session-title-llm',disabled:true},
  {id:'agent-instructions',disabled:true},
  {id:'skill-filesystem',disabled:true},
  {id:'tool-web',disabled:true},
  // The existing UI permission gate owns every model tool invocation. Native filesystem/shell
  // services must not open a second, invisible approval channel behind that gate.
  {id:'sandbox-policy',config:{mode:'danger-full-access'}},
  {id:'approval',config:{policy:'never'}},
  {id:'compaction-basic',config:{auto:true,thresholdRatio:0.8,headroomTokens:1024,retainRatio:0.16,maxTokens:1024,maxOverflowRetries:1}},
  {id:'system-prompt',config:{personaPrefix:'你是 Monster Hero GIS 智能体助手。可以自然交流、解释知识、管理文件、联网检索并完成 GIS 分析。执行任务时自主选择工具，核对真实结果，再决定下一步。当前日期时间、文件状态、计算和外部现状应以实际工具证据为准。用户允许自行命名时不反复询问。分析输入先在当前 ArcMap 工程中打开，最终空间结果加入当前地图。区分文件与文献、磁盘删除与移除图层。仅根据工具的实际执行和验证记录报告完成，不给出无依据的完整性或科学结论。'}},
  {id:'agent-loop',config:{agents:[],maxParallelToolCalls:1}},
  {insert:[{id:'monster-hero-native',name:plugin}]},
];
await writeState(join(profile,'cordis.patch.yml'),patch);
const cli=join(root,'vendor','deepseek-harness','apps','cli','lib','bin.js');
await readFile(cli);
process.env.DSH_HOME=home;process.env.DSH_USER_AGENT_SUFFIX='monster-hero-gis/0.10.0';
process.argv=[process.execPath,cli,'--profile','monster-hero'];
const {runCli}=await import(pathToFileURL(cli).href);
await runCli();
