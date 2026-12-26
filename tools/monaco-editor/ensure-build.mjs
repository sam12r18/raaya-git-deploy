import fs from 'node:fs/promises';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {spawnSync} from 'node:child_process';
const root=path.dirname(fileURLToPath(import.meta.url));
if(!process.argv[2])throw Error('Specify generated assets directory');
const out=path.resolve(process.argv[2]);
const lock=JSON.parse(await fs.readFile(path.join(root,'package-lock.json'),'utf8'));
async function depsCurrent(){
  try{
    for(const name of ['monaco-editor','esbuild','dompurify','marked']){
      const key='node_modules/'+name;
      const installed=JSON.parse(await fs.readFile(path.join(root,key,'package.json'),'utf8'));
      if(installed.version!==lock.packages[key].version)return false;
    }
    return true;
  }catch{return false;}
}
if(!await depsCurrent()){
  // Build-time download only. Constant arguments; no project or file text in npm.
  const npm=process.platform==='win32'?'npm.cmd':'npm';
  const result=spawnSync(npm,['ci','--ignore-scripts','--prefer-offline','--fetch-retries=0','--fetch-timeout=20000','--no-audit','--no-fund'],{
    cwd:root,stdio:'inherit',shell:process.platform==='win32',timeout:120000});
  if(result.status!==0||!await depsCurrent())throw Error('Locked Monaco dependencies unavailable; Ace fallback remains available.');
}
const result=spawnSync(process.execPath,[path.join(root,'build.mjs'),out],{cwd:root,stdio:'inherit',timeout:60000});
if(result.status!==0)throw Error('Monaco bundle build failed; Ace fallback remains available.');
