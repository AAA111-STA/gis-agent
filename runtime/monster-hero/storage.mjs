/** Small owned state files are replaced atomically; concurrent launches never read a partial profile. */
import {writeFile,rename,rm,readFile} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';
export async function writeState(file,value) {
  const text=typeof value==='string'?value:JSON.stringify(value,null,2)+'\n';
  try{if(await readFile(file,'utf8')===text)return;}catch(error){if(error.code!=='ENOENT')throw error;}
  const temporary=file+'.'+randomUUID()+'.tmp';
  try {await writeFile(temporary,text,{mode:0o600,flag:'wx'});await rename(temporary,file);}
  finally {await rm(temporary,{force:true});}
}
