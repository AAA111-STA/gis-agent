/** Remove the optional Pi integration from the vendored agent kernel source fork. */
import {readFile,writeFile,readdir,stat} from 'node:fs/promises';
import {createRequire} from 'node:module';
import {fileURLToPath} from 'node:url';
import {join,resolve} from 'node:path';
const root=fileURLToPath(new URL('../vendor/agent-kernel/',import.meta.url));
const ts=createRequire(join(root,'package.json'))('typescript');
const retired=new Set(['@deepseek-ai/dsh-llm-pi-ai','@deepseek-ai/dsh-experimental-subagent-oar','@deepseek-ai/dsh-experimental-tool-subagent-oar','@botiverse/oar']);
async function edit(path,transform){const file=join(root,path),before=await readFile(file,'utf8'),after=transform(before);if(after!==before)await writeFile(file,after);}
async function manifests(path){for(const item of await readdir(path,{withFileTypes:true})){if(['node_modules','.git','lib','dist'].includes(item.name))continue;const file=join(path,item.name);if(item.isDirectory())await manifests(file);else if(item.name==='package.json'){
  const value=JSON.parse(await readFile(file,'utf8'));if(value.name==='@deepseek-ai/dsh-llm-pi-ai')continue;let changed=false;
  for(const field of ['dependencies','devDependencies','peerDependencies','optionalDependencies'])for(const key of Object.keys(value[field]??{}))if(retired.has(key)||key.startsWith('@earendil-works/pi-')){delete value[field][key];changed=true;}
  for(const key of Object.keys(value.scripts??{}))if(/llm-pi-ai/u.test(value.scripts[key])){delete value.scripts[key];changed=true;}
  if(changed)await writeFile(file,JSON.stringify(value,null,2)+'\n');
}}}
await manifests(root);
await edit('packages/bundle/base/cordis.patch.yml',text=>text.replace(/    # The pi-ai multi-provider twin[\s\S]*?      name: '@deepseek-ai\/dsh-llm-pi-ai'\r?\n/u,''));
for(const path of ['packages/experimental/webworker-runtime/src/module-proxies.ts','packages/experimental/webworker-runtime/src/node/builtins.ts','packages/experimental/webworker-runtime/src/node/external_packages/replaced-externals.ts','apps/desktop/scripts/runtime-patch-policy.ts','pnpm-workspace.yaml'])
  await edit(path,text=>text.split(/\r?\n/u).filter(line=>!/@earendil-works\/pi-|@botiverse\/oar|piAi|piCodingAgent|external_packages\/pi-ai|external_packages\/pi-coding-agent/u.test(line)).join('\n'));
for(const path of ['tsconfig.base.json','tsconfig.host.json'])await edit(path,text=>text.split(/\r?\n/u).filter(line=>!/llm-pi-ai|subagent-oar/u.test(line)).join('\n'));
await edit('scripts/gen-tool-catalog.ts',text=>{
  const source=ts.createSourceFile('catalog.ts',text,ts.ScriptTarget.Latest,true,ts.ScriptKind.TS),ranges=[];
  const visit=node=>{if(ts.isObjectLiteralExpression(node)&&node.properties.some(property=>ts.isPropertyAssignment(property)&&property.name.getText(source)==='pkg'&&ts.isStringLiteral(property.initializer)&&retired.has(property.initializer.text)))ranges.push([node.getFullStart(),text[node.end]===','?node.end+1:node.end]);else ts.forEachChild(node,visit);};visit(source);
  for(const [start,end] of ranges.sort((a,b)=>b[0]-a[0]))text=text.slice(0,start)+text.slice(end);
  return text.split(/\r?\n/u).filter(line=>!line.includes('import * as ToolSubagentOar')).join('\n');
});
await edit('packages/core/agent-loop/tests/system-prompt-admission.spec.ts',text=>text
  .replace(/^import .*toPiContext.*\r?\n/mu,'')
  .replace(/  const converted = toPiContext\(request\)\r?\n  expect\(converted\.systemPrompt\)\.toBe\(prompt\)\r?\n  expect\(converted\.messages\.filter\(message => message\.role === 'user'\)\.map\(message => message\.content\)\)\r?\n    \.not\.toContain\('prompt one'\)\r?\n/u,'')
  .replace(/      expect\(toPiContext\(request\)\.messages\)\.toContainEqual\(\{[\s\S]*?      \}\)\r?\n/u,''));
await edit('packages/session/session-title-first-prompt-llm/tests/loader-composition.spec.ts',text=>{
  const source=ts.createSourceFile('fixture.ts',text,ts.ScriptTarget.Latest,true,ts.ScriptKind.TS),ranges=[];
  const visit=node=>{if(ts.isCallExpression(node)&&node.expression.getText(source)==='it'&&ts.isStringLiteral(node.arguments[0])&&node.arguments[0].text.includes('pi-ai'))ranges.push([node.getFullStart(),node.end]);else ts.forEachChild(node,visit);};visit(source);
  for(const [start,end] of ranges.sort((a,b)=>b[0]-a[0]))text=text.slice(0,start)+text.slice(end);
  return text.split(/\r?\n/u).filter(line=>!line.includes('LlmPiAi')&&!line.includes('llm-pi-ai/tests/mock-server')&&!line.includes('await closeMockServers()')).join('\n');
});
await writeFile(join(root,'MONSTER_HERO_SOURCE.json'),JSON.stringify({upstream:'https://github.com/deepseek-ai/deepseek-harness',revision:'841f76d3c51966375ebed9b25512ebce4ac02079',license:'MIT',changes:['Remove the optional Pi adapter and its direct dependencies, worker stubs and provider-only integration test.','Preserve upstream Agent Loop source; Monster Hero uses a native kernel profile plugin.']},null,2)+'\n');
process.stdout.write('Updated agent kernel source manifests and optional-provider references.\n');
