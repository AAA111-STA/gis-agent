/** Build the pinned local agent kernel source with the declared pnpm version. */
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
const cwd=fileURLToPath(new URL('vendor/agent-kernel/',import.meta.url));
for(const args of [['install','--ignore-scripts','--frozen-lockfile'],['build:artifacts'],['build:check']]) {
  const result=spawnSync(process.platform==='win32'?'pnpm.cmd':'pnpm',args,{cwd,stdio:'inherit',shell:process.platform==='win32'});
  if(result.error)throw result.error;if(result.status!==0)process.exit(result.status??1);
}
