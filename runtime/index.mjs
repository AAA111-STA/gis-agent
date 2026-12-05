/** Monster Hero native entry: the Agent Loop is built from DeepSeek source. */
import {spawn} from 'node:child_process';
import {existsSync} from 'node:fs';
import {fileURLToPath} from 'node:url';
import {resolve} from 'node:path';
const [major,minor,patch]=process.versions.node.split('.').map(Number);
const supported=major===24&&(minor>22||minor===22&&patch>=3)||major>26||major===26&&(minor>13||minor===13&&patch>=1);
if(supported)await import('./deepseek-entry.mjs');
else {
  const root=fileURLToPath(new URL('.',import.meta.url));
  const binary=[resolve(root,'../node/node.exe'),resolve(root,'toolchain/node-v24.22.3-win-x64/node.exe')].find(path=>path.toLowerCase()!==process.execPath.toLowerCase()&&existsSync(path));
  if(!binary)throw new Error('Monster Hero 的 DeepSeek 内核需要 Node 24.22.3 或兼容的新版本，请安装完整运行组件。');
  const child=spawn(binary,[fileURLToPath(import.meta.url)],{windowsHide:true,stdio:'inherit',env:process.env});
  child.on('error',error=>{process.stderr.write(error.message+'\n');process.exitCode=1;});child.on('exit',code=>{process.exitCode=code??1;});
}
