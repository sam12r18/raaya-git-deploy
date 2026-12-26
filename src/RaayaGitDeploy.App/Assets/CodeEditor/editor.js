'use strict';
const editor=ace.edit('editor');
ace.config.set('basePath','ace');
ace.config.set('modePath','ace');
ace.config.set('themePath','ace');
const languageTools=ace.require('ace/ext/language_tools');
editor.completers=[languageTools.keyWordCompleter,languageTools.textCompleter];
editor.setOptions({showPrintMargin:false,fontSize:14,showLineNumbers:true,showFoldWidgets:true,useSoftTabs:true,tabSize:4,wrap:false,
  highlightActiveLine:true,highlightGutterLine:true,displayIndentGuides:true,enableBasicAutocompletion:false,enableLiveAutocompletion:false,enableSnippets:false});
editor.session.setUseWorker(false);
const modes={php:'php',html:'html',htm:'html',js:'javascript',mjs:'javascript',cjs:'javascript',jsx:'javascript',css:'css',json:'json',cs:'csharp',kt:'kotlin',kts:'kotlin',java:'java',py:'python',md:'markdown',sql:'sql',xml:'xml',xaml:'xml',yml:'yaml',yaml:'yaml',sh:'sh',ps1:'powershell',ts:'typescript',tsx:'typescript',vue:'vue'};
const $=id=>document.getElementById(id);
const maxText=256*1024;
let readOnly=true,busy=false,loaded=false,baseline='',mode='text',fontSize=14,dark=false,refreshQueued=false,outlineTimer=0;
function textBytes(value){return value.length>maxText?maxText+1:new TextEncoder().encode(value).length;}
function text(){const value=editor.getValue();return textBytes(value)<=maxText?value:null;}
function dirty(){return loaded&&!readOnly&&editor.getValue()!==baseline;}
function setTheme(value){dark=!!value;editor.setTheme('ace/theme/'+(dark?'tomorrow_night':'chrome'));document.body.dataset.theme=dark?'dark':'light';$('theme').textContent=dark?'Light':'Dark';}
function setFont(value){fontSize=Math.max(10,Math.min(28,value));editor.setFontSize(fontSize);$('zoomLabel').textContent=fontSize+'px';editor.resize();}
function setPressed(id,value){$(id).setAttribute('aria-pressed',String(!!value));}
function status(){
  refreshQueued=false;
  const value=editor.getValue(),changed=dirty(),pos=editor.getCursorPosition(),selection=editor.getSelectedText(),bytes=textBytes(value);
  const badge=$('documentState');badge.textContent=!loaded?'Loading':busy?'Working…':readOnly?'Read-only':bytes>maxText?'Over limit':changed?'Unsaved':'Saved';
  badge.classList.toggle('dirty',changed);
  $('position').textContent='Ln '+(pos.row+1)+', Col '+(pos.column+1);
  $('selection').textContent=selection.length+' selected';
  $('lineCount').textContent=editor.session.getLength()+' lines';
  $('size').textContent=bytes>maxText?'Over 256 KiB limit':bytes+' B';
  $('save').disabled=!loaded||busy||readOnly||!changed||bytes>maxText;
  $('undo').disabled=!loaded||busy||readOnly||!editor.session.getUndoManager().hasUndo();
  $('redo').disabled=!loaded||busy||readOnly||!editor.session.getUndoManager().hasRedo();
  $('replace').disabled=!loaded||busy||readOnly;
}
function queueStatus(){notifyWorkspace();if(!refreshQueued){refreshQueued=true;requestAnimationFrame(status);}}
function requestSave(){
  if(!loaded||readOnly||busy||!dirty()||text()===null)return false;
  // Only an exact literal command reaches the native host; it reads/validates the buffer itself.
  if(!window.chrome?.webview?.postMessage)return false;
  if(workspaceMode){if(!activeDocument)return false;window.chrome.webview.postMessage("save:"+activeDocument);}else window.chrome.webview.postMessage("save");return true;
}
function goTo(value){
  const line=Number(value);
  if(!Number.isInteger(line)||line<1||line>editor.session.getLength())return false;
  editor.gotoLine(line,0,false);editor.focus();queueStatus();return true;
}
function openGoto(){
  if(!loaded||busy)return;
  $('gotoPanel').hidden=false;$('gotoInput').max=String(editor.session.getLength());
  $('gotoInput').value=String(editor.getCursorPosition().row+1);$('gotoInput').focus();$('gotoInput').select();editor.resize();
}
function closeGoto(){ $('gotoPanel').hidden=true;editor.resize();editor.focus(); }
function outlineEntries(){
  const lines=editor.session.getDocument().getAllLines();const result=[];
  // A bounded textual index, not semantic analysis. All labels become text nodes.
  const patterns=[
    /^\s*(?:(?:export|default|public|private|protected|internal|static|abstract|sealed|final|async|open|data|partial)\s+)*(?:class|interface|enum|trait|struct|record|function|def|fun|namespace|module)\s+([\w$.:\\-]+)/,
    /^\s*(?:(?:export|const|let|var)\s+)+([\w$]+)\s*=\s*(?:async\s*)?\([^)]*\)\s*=>/,
    /^\s*(#{1,6}\s+.+)$/,
    /^\s*<(h[1-6]|section|article|template|script|style)\b/i
  ];
  for(let i=0;i<lines.length&&result.length<200;i++){
    const line=lines[i].trim();if(line.length===0||line.startsWith('//')||line.startsWith('*'))continue;
    const match=patterns.find(p=>p.test(line));if(match)result.push({line:i+1,label:line.slice(0,120)});
  }
  return result;
}
function updateOutline(){
  if($('outlinePanel').hidden)return;
  const query=$('outlineFilter').value.trim().toLowerCase(),items=$('outlineItems');items.replaceChildren();
  const entries=outlineEntries().filter(x=>x.label.toLowerCase().includes(query));
  if(!entries.length){const p=document.createElement('p');p.className='outline-hint';p.textContent='No matching declarations';items.append(p);return;}
  for(const entry of entries){
    const button=document.createElement('button');button.className='outline-item';button.title=entry.label;
    const number=document.createElement('span');number.className='line';number.textContent=entry.line;
    const label=document.createElement('span');label.className='label';label.textContent=entry.label;
    button.append(number,label);button.addEventListener('click',()=>goTo(entry.line));items.append(button);
  }
}
function toggleOutline(force){
  const show=typeof force==='boolean'?force:$('outlinePanel').hidden;
  $('outlinePanel').hidden=!show;setPressed('outline',show);if(show)updateOutline();editor.resize();
}
function setBusy(value){busy=!!value;editor.setReadOnly(readOnly||busy);queueStatus();return editor.getReadOnly()===(readOnly||busy);}
function load(value,path,locked,useDark){
  if(typeof value!=='string'||value.length>maxText||typeof path!=='string')return false;
  const ext=path.toLowerCase().split('.').pop();
  mode=Object.hasOwn(modes,ext)?modes[ext]:'text';
  editor.session.setMode('ace/mode/'+mode);editor.session.setUseWorker(false);setTheme(useDark);
  editor.setValue(value,-1);editor.session.setNewLineMode('unix');
  readOnly=!!locked;busy=false;loaded=true;baseline=editor.getValue();
  editor.setReadOnly(readOnly);
  editor.setOptions({enableBasicAutocompletion:!readOnly,enableLiveAutocompletion:false,enableSnippets:false});
  editor.session.getUndoManager().reset();
  const name=path.split(/[\\/]/).pop();$('fileName').textContent=name;$('fileName').title=path;$('language').textContent=mode==='text'?'Plain text':mode.toUpperCase();
  updateOutline();queueStatus();editor.focus();return true;
}
function markSaved(value){if(typeof value!=='string'||value.length>maxText)return false;baseline=value;queueStatus();return true;}
function find(){if(loaded&&!busy)editor.execCommand('find');}
function replace(){if(loaded&&!busy&&!readOnly)editor.execCommand('replace');}
function undo(){if(loaded&&!busy&&!readOnly){editor.undo();queueStatus();}}
function redo(){if(loaded&&!busy&&!readOnly){editor.redo();queueStatus();}}
function wrap(value){editor.session.setUseWrapMode(!!value);setPressed('wrap',value);editor.resize();}
function listen(id,callback){$(id).addEventListener('click',callback);}
listen('save',requestSave);listen('undo',undo);listen('redo',redo);listen('find',find);listen('replace',replace);listen('gotoLine',openGoto);
listen('gotoApply',()=>{if(goTo($('gotoInput').value))closeGoto();else $('gotoInput').reportValidity();});
listen('gotoCancel',closeGoto);$('gotoInput').addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();$('gotoApply').click();}if(e.key==='Escape'){e.preventDefault();closeGoto();}});
listen('outline',()=>toggleOutline());listen('outlineClose',()=>toggleOutline(false));$('outlineFilter').addEventListener('input',updateOutline);
listen('fold',()=>{if(loaded&&!busy)editor.session.foldAll();editor.focus();});listen('unfold',()=>{if(loaded&&!busy)editor.session.unfold();editor.focus();});
listen('wrap',()=>wrap(!editor.session.getUseWrapMode()));listen('whitespace',()=>{const show=!editor.getShowInvisibles();editor.setShowInvisibles(show);setPressed('whitespace',show);});
$('tabSize').addEventListener('change',()=>editor.session.setTabSize(Number($('tabSize').value)));
listen('zoomOut',()=>setFont(fontSize-1));listen('zoomIn',()=>setFont(fontSize+1));listen('zoomReset',()=>setFont(14));listen('theme',()=>setTheme(!dark));
editor.session.on('change',()=>{queueStatus();clearTimeout(outlineTimer);outlineTimer=setTimeout(updateOutline,180);});
editor.selection.on('changeCursor',queueStatus);editor.selection.on('changeSelection',queueStatus);
editor.commands.on('afterExec',queueStatus);
document.addEventListener('keydown',e=>{
  if(!(e.ctrlKey||e.metaKey)||e.altKey||e.shiftKey)return;
  const key=e.key.toLowerCase();
  if(key==='s'||key==='g'){e.preventDefault();e.stopImmediatePropagation();if(key==='s')requestSave();else openGoto();}
},true);
new ResizeObserver(()=>editor.resize()).observe($('workspace'));
// The fallback uses independent Ace EditSessions, not copies of edited buffers.
const documents=new Map();let workspaceMode=false,activeDocument=null,lastState='';
function workspaceState(){return Array.from(documents,([id,d])=>({id,dirty:d.session.getValue()!==d.baseline}));}
function notifyWorkspace(){if(!workspaceMode||!window.chrome?.webview?.postMessage)return;const state=JSON.stringify(workspaceState());if(state!==lastState){lastState=state;window.chrome.webview.postMessage("changed");}}
function configureWorkbench(useDark){workspaceMode=true;document.body.classList.add('ide-mode');setTheme(useDark);return true;}
function openDocument(id,v,path){
 if(!workspaceMode||documents.size>=12||documents.has(id)||typeof id!=='string'||!/^[a-f0-9]{32}$/.test(id)||typeof v!=='string'||textBytes(v)>maxText||typeof path!=='string')return false;
 const ext=path.toLowerCase().split('.').pop(),language=Object.hasOwn(modes,ext)?modes[ext]:'text';
 const session=ace.createEditSession(v,'ace/mode/'+language);session.setUseWorker(false);session.setNewLineMode('unix');session.getUndoManager().reset();
 session.on('change',()=>{queueStatus();clearTimeout(outlineTimer);outlineTimer=setTimeout(updateOutline,180);});
 documents.set(id,{session,path,language,baseline:session.getValue()});return selectDocument(id);
}
function selectDocument(id){const d=documents.get(id);if(!d)return false;editor.setSession(d.session);activeDocument=id;loaded=true;readOnly=false;mode=d.language;baseline=d.baseline;
 editor.setReadOnly(busy);editor.setOptions({enableBasicAutocompletion:true});$('fileName').textContent=d.path.split('/').pop();$('fileName').title=d.path;$('language').textContent=mode.toUpperCase();
 updateOutline();queueStatus();editor.focus();return true;}
function readDocument(id){const d=documents.get(id);if(!d)return null;const v=d.session.getValue();return textBytes(v)<=maxText?v:null;}
function markDocumentSaved(id,v){const d=documents.get(id);if(!d||typeof v!=='string'||textBytes(v)>maxText)return false;d.baseline=v;if(activeDocument===id)baseline=v;queueStatus();return true;}
function closeDocument(id){const d=documents.get(id);if(!d)return false;if(activeDocument===id){editor.setSession(ace.createEditSession(''));activeDocument=null;loaded=false;readOnly=true;}documents.delete(id);d.session.destroy();if(!activeDocument&&documents.size)selectDocument(documents.keys().next().value);else if(!documents.size){editor.setReadOnly(true);$('fileName').textContent='No file';$('language').textContent='Plain text';}queueStatus();return true;}
function tool(id){if(!['find','replace','undo','redo','gotoLine','outline','fold','unfold','wrap','whitespace','zoomIn','zoomOut','zoomReset'].includes(id))return false;$(id)?.click();return true;}
window.raayaEditor=Object.freeze({configureWorkbench,openDocument,selectDocument,readDocument,markDocumentSaved,closeDocument,workspaceState,setTheme,tool,load,text,find,replace,undo,redo,wrap,goTo,setBusy,markSaved,requestSave});
editor.setReadOnly(true);queueStatus();
