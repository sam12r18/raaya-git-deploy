import { build } from 'esbuild';
import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import crypto from 'node:crypto';

const root=path.dirname(fileURLToPath(import.meta.url));
if(!process.argv[2]) throw Error('Specify the generated assets directory');
const out=path.resolve(process.argv[2]);
const stage=out+'.next';
await fs.rm(stage,{recursive:true,force:true});
await fs.mkdir(stage,{recursive:true});
const monaco=path.join(root,'node_modules','monaco-editor');
const pkg=JSON.parse(await fs.readFile(path.join(monaco,'package.json'),'utf8'));
if(pkg.version!=='0.55.1'||pkg.license!=='MIT')throw Error('Unexpected Monaco package');
const purify=JSON.parse(await fs.readFile(path.join(root,'node_modules','dompurify','package.json'),'utf8'));
if(purify.version!=='3.5.2')throw Error('Unexpected DOMPurify version; install locked dependencies');
const worker=(name)=>path.join(monaco,'esm','vs',name);
await build({
  entryPoints:{
    editor:path.join(root,'editor.mjs'),
    'editor.worker':worker('editor/editor.worker.js'),
    'json.worker':worker('language/json/json.worker.js'),
    'css.worker':worker('language/css/css.worker.js'),
    'html.worker':worker('language/html/html.worker.js'),
    'ts.worker':worker('language/typescript/ts.worker.js')
  },
  outdir:stage, bundle:true, minify:true, format:'esm', platform:'browser',
  target:'es2022', legalComments:'eof', sourcemap:false, entryNames:'[name]',
  assetNames:'assets/[name]-[hash]', loader:{'.ttf':'file','.woff':'file','.woff2':'file'},
  logLevel:'warning'
});
for(const f of ['LICENSE','ThirdPartyNotices.txt'])await fs.copyFile(path.join(monaco,f),path.join(stage,f));
await fs.copyFile(path.join(root,'node_modules','marked','LICENSE.md'),path.join(stage,'LICENSE-marked.md'));
await fs.copyFile(path.join(root,'node_modules','dompurify','LICENSE'),path.join(stage,'LICENSE-dompurify'));
const files={};
async function walk(dir){
  for(const entry of await fs.readdir(dir,{withFileTypes:true})){
    const full=path.join(dir,entry.name);
    if(entry.isDirectory())await walk(full);
    else files[path.relative(stage,full).replaceAll('\\','/')]=crypto.createHash('sha256').update(await fs.readFile(full)).digest('hex');
  }
}
await walk(stage);
await fs.writeFile(path.join(stage,'manifest.json'),JSON.stringify({package:'monaco-editor@0.55.1',dompurify:'3.5.2',sha256:files},null,2)+'\n');
await fs.rm(out,{recursive:true,force:true});
await fs.rename(stage,out);
console.log('Bundled local Monaco 0.55.1 with '+Object.keys(files).length+' verified asset files.');
