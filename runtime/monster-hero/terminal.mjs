/** Explicit user terminal commands; model shell tools remain owned by DeepSeek Harness. */
import {spawn} from 'node:child_process';
import {mkdtemp,writeFile,rm} from 'node:fs/promises';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {discoverShells} from '../host-tools/shells.mjs';

export async function stopTree(child) {
  if(!child?.pid||child.exitCode!==null||child.signalCode!==null)return;
  if(process.platform==='win32')await new Promise(resolve=>{
    const killer=spawn(join(process.env.SystemRoot??'C:\\Windows','System32','taskkill.exe'),['/PID',String(child.pid),'/T','/F'],{windowsHide:true,stdio:'ignore'});
    killer.once('error',()=>{child.kill();resolve();});killer.once('exit',resolve);
  });else child.kill('SIGTERM');
}

export class NativeTerminal {
  constructor(publish){this.publish=publish;}
  async start(id,command,selection,cwd) {
    if(this.current)throw new Error('终端命令仍在运行。');
    if(typeof command!=='string'||!command.trim()||command.includes('\0')||command.length>65536)throw new Error('终端命令为空或超过长度限制。');
    const profile=discoverShells().find(item=>item.id===selection.shell),executable=selection.path??profile?.path;
    if(!executable||!selection.path&&!profile.available)throw new Error(profile?.reason??'终端不可用。');
    const directory=await mkdtemp(join(tmpdir(),'monster-terminal-'));
    let file,args;
    if(selection.shell==='cmd'){file=join(directory,'command.cmd');await writeFile(file,'@echo off\r\nchcp 65001 >nul\r\n'+command+'\r\n','utf8');args=['/d','/c',file];}
    else if(selection.shell==='powershell'){file=join(directory,'command.ps1');await writeFile(file,'\uFEFF'+command,'utf8');args=['-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',file];}
    else if(selection.shell==='wsl'){args=[...(selection.distribution?['--distribution',selection.distribution]:[]),'--cd',cwd,'--','sh','-lc',command];}
    else {file=join(directory,'command.sh');await writeFile(file,command+'\n','utf8');args=['--noprofile','--norc',file];}
    const child=spawn(executable,args,{cwd,windowsHide:true,stdio:['ignore','pipe','pipe']});
    const state={id,child,text:'',aborted:false};this.current=state;
    state.done=new Promise(resolve=>{
      let error;const decoder=new TextDecoder();
      const append=bytes=>{state.text=(state.text+decoder.decode(bytes,{stream:true})).slice(-2*1024*1024);this.publish('terminal_output',{terminalId:id,text:state.text});};
      child.stdout.on('data',append);child.stderr.on('data',append);child.on('error',value=>error=value.message);
      child.on('close',async code=>{state.text+=decoder.decode();this.current=undefined;await rm(directory,{recursive:true,force:true});this.publish('terminal_end',{terminalId:id,text:state.text,error,exitCode:code,success:code===0&&!state.aborted&&!error,aborted:state.aborted});resolve();});
    });
    return {started:true,terminalId:id,cwd,shell:selection.shell};
  }
  async abort(){const state=this.current;if(!state)return {aborted:false};state.aborted=true;await stopTree(state.child);await state.done;return {aborted:true};}
}
