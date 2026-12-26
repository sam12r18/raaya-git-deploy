import * as monaco from 'monaco-editor';
const workers={json:'json.worker.js',css:'css.worker.js',scss:'css.worker.js',less:'css.worker.js',html:'html.worker.js',handlebars:'html.worker.js',razor:'html.worker.js',typescript:'ts.worker.js',javascript:'ts.worker.js'};
globalThis.MonacoEnvironment={getWorker(_id,label){return new Worker(new URL(workers[label]||'editor.worker.js',import.meta.url),{type:'module'});}};
// Do not retrieve schemas or project metadata from the network.
monaco.languages.json?.jsonDefaults?.setDiagnosticsOptions({validate:true,enableSchemaRequest:false,schemas:[]});
const $=id=>document.getElementById(id);
const maxText=256*1024;
const modes={php:'php',html:'html',htm:'html',js:'javascript',mjs:'javascript',cjs:'javascript',jsx:'javascript',css:'css',scss:'scss',json:'json',cs:'csharp',kt:'kotlin',kts:'kotlin',java:'java',py:'python',md:'markdown',sql:'sql',xml:'xml',xaml:'xml',yml:'yaml',yaml:'yaml',sh:'shell',ps1:'powershell',ts:'typescript',tsx:'typescript',vue:'html'};
let readOnly=true,busy=false,loaded=false,baseline='',mode='plaintext',fontSize=14,dark=false,refreshQueued=false,outlineTimer=0,wrapped=false,spaces=false,minimap=true,loadedPath=null;
const editor=monaco.editor.create($('editor'),{value:'',language:'plaintext',readOnly:true,automaticLayout:true,
  fontFamily:'"Cascadia Mono", Consolas, monospace',fontSize,tabSize:4,insertSpaces:true,
  minimap:{enabled:true},wordWrap:'off',renderWhitespace:'none',renderLineHighlight:'all',
  bracketPairColorization:{enabled:true},guides:{bracketPairs:true,indentation:true},
  folding:true,stickyScroll:{enabled:true},lineNumbers:'on',scrollBeyondLastLine:false,
  contextmenu:true,quickSuggestions:false,suggestOnTriggerCharacters:false,wordBasedSuggestions:'currentDocument',
  links:false,mouseWheelZoom:true});
function model(){return editor.getModel();}
function value(){return model()?.getValue(monaco.editor.EndOfLinePreference.LF)??'';}
function bytes(v){return v.length>maxText?maxText+1:new TextEncoder().encode(v).length;}
function text(){const v=value();return bytes(v)<=maxText?v:null;}
function dirty(){return loaded&&!readOnly&&value()!==baseline;}
function setTheme(v){dark=!!v;monaco.editor.setTheme(dark?'vs-dark':'vs');document.body.dataset.theme=dark?'dark':'light';$('theme').textContent=dark?'Light':'Dark';}
function setFont(n){fontSize=Math.max(10,Math.min(28,n));editor.updateOptions({fontSize});$('zoomLabel').textContent=fontSize+'px';}
function pressed(id,v){$(id).setAttribute('aria-pressed',String(!!v));}
function status(){refreshQueued=false;const v=value(),changed=dirty(),p=editor.getPosition(),selection=editor.getSelection(),count=selection&&model()?model().getValueInRange(selection).length:0,n=bytes(v);
  $('documentState').textContent=!loaded?'Loading':busy?'Working…':readOnly?'Read-only':n>maxText?'Over limit':changed?'Unsaved':'Saved';
  $('documentState').classList.toggle('dirty',changed);
  $('position').textContent=p?'Ln '+p.lineNumber+', Col '+p.column:'Ln 1, Col 1';
  $('selection').textContent=count+' selected';$('lineCount').textContent=(model()?.getLineCount()??1)+' lines';
  $('size').textContent=n>maxText?'Over 256 KiB limit':n+' B';
  $('save').disabled=!loaded||busy||readOnly||!changed||n>maxText;
  $('undo').disabled=!loaded||busy||readOnly;$('redo').disabled=!loaded||busy||readOnly;$('replace').disabled=!loaded||busy||readOnly;
}
function queueStatus(){notifyWorkspace();if(!refreshQueued){refreshQueued=true;requestAnimationFrame(status);}}
function requestSave(){if(!loaded||readOnly||busy||!dirty()||text()===null||!window.chrome?.webview?.postMessage)return false;if(workspaceMode){if(!activeDocument)return false;window.chrome.webview.postMessage("save:"+activeDocument);}else window.chrome.webview.postMessage("save");return true;}
function goTo(n){n=Number(n);if(!Number.isInteger(n)||n<1||n>(model()?.getLineCount()??0))return false;
  editor.setPosition({lineNumber:n,column:1});editor.revealLineInCenter(n);editor.focus();queueStatus();return true;}
function openGoto(){if(!loaded||busy)return;$('gotoPanel').hidden=false;$('gotoInput').max=String(model().getLineCount());$('gotoInput').value=String(editor.getPosition()?.lineNumber??1);$('gotoInput').focus();$('gotoInput').select();editor.layout();}
function closeGoto(){$('gotoPanel').hidden=true;editor.layout();editor.focus();}
function outlineEntries(){
  const result=[];const lines=model()?.getLinesContent()??[];
  const patterns=[/^\s*(?:(?:export|default|public|private|protected|internal|static|abstract|sealed|final|async|open|data|partial)\s+)*(?:class|interface|enum|trait|struct|record|function|def|fun|namespace|module)\s+([\w$.:\\-]+)/,
    /^\s*(?:(?:export|const|let|var)\s+)+([\w$]+)\s*=\s*(?:async\s*)?\([^)]*\)\s*=>/,/^\s*(#{1,6}\s+.+)$/, /^\s*<(h[1-6]|section|article|template|script|style)\b/i];
  for(let i=0;i<lines.length&&result.length<200;i++){const line=lines[i].trim();if(line&&patterns.some(p=>p.test(line)))result.push({line:i+1,label:line.slice(0,120)});}return result;
}
function updateOutline(){if($('outlinePanel').hidden)return;const q=$('outlineFilter').value.trim().toLowerCase(),items=$('outlineItems');items.replaceChildren();
 const entries=outlineEntries().filter(x=>x.label.toLowerCase().includes(q));
 if(!entries.length){const p=document.createElement('p');p.className='outline-hint';p.textContent='No matching declarations';items.append(p);return;}
 for(const entry of entries){const b=document.createElement('button');b.className='outline-item';b.title=entry.label;const n=document.createElement('span'),l=document.createElement('span');n.className='line';n.textContent=entry.line;l.className='label';l.textContent=entry.label;b.append(n,l);b.addEventListener('click',()=>goTo(entry.line));items.append(b);}
}
function toggleOutline(force){const show=typeof force==='boolean'?force:$('outlinePanel').hidden;$('outlinePanel').hidden=!show;pressed('outline',show);if(show)updateOutline();editor.layout();}
function setBusy(v){busy=!!v;editor.updateOptions({readOnly:readOnly||busy});queueStatus();return editor.getOption(monaco.editor.EditorOption.readOnly)===(readOnly||busy);}
function load(v,path,locked,useDark){if(typeof v!=='string'||bytes(v)>maxText||typeof path!=='string'||loaded&&(dirty()||path!==loadedPath))return false;
  const ext=path.toLowerCase().split('.').pop();mode=Object.hasOwn(modes,ext)?modes[ext]:'plaintext';
  // A native editor window is bound to one exact file. Reuse its model when
  // switching the read-only historical snapshot to the verified working copy.
  // Disposing a language worker model during a pending completion is unnecessary.
  let next=model();
  if(!loaded){
    const previous=next;
    next=monaco.editor.createModel(v,mode,monaco.Uri.parse('inmemory://raaya/file.'+(Object.hasOwn(modes,ext)?ext:'txt')));
    editor.setModel(next);previous?.dispose();
  }else next.setValue(v);
  next.setEOL(monaco.editor.EndOfLineSequence.LF);next.updateOptions({tabSize:Number($('tabSize').value),insertSpaces:true});
  editor.setPosition({lineNumber:1,column:1});
  readOnly=!!locked;busy=false;loaded=true;loadedPath=path;baseline=value();setTheme(useDark);
  editor.updateOptions({readOnly,quickSuggestions:!readOnly,suggestOnTriggerCharacters:!readOnly});
  const name=path.split(/[\\/]/).pop();$('fileName').textContent=name;$('fileName').title=path;$('language').textContent=mode==='plaintext'?'Plain text':mode.toUpperCase();
  updateOutline();queueStatus();editor.focus();return true;
}
function markSaved(v){if(typeof v!=='string'||bytes(v)>maxText)return false;baseline=v;queueStatus();return true;}
function action(id){return editor.getAction(id)?.run();}
function find(){if(loaded&&!busy)action('actions.find');}
function replace(){if(loaded&&!busy&&!readOnly)action('editor.action.startFindReplaceAction');}
function undo(){if(loaded&&!busy&&!readOnly){editor.trigger('keyboard','undo',null);queueStatus();}}
function redo(){if(loaded&&!busy&&!readOnly){editor.trigger('keyboard','redo',null);queueStatus();}}
function wrap(v){wrapped=!!v;editor.updateOptions({wordWrap:wrapped?'on':'off'});pressed('wrap',wrapped);}
function listen(id,fn){$(id).addEventListener('click',fn);}
listen('save',requestSave);listen('undo',undo);listen('redo',redo);listen('find',find);listen('replace',replace);listen('gotoLine',openGoto);
listen('gotoApply',()=>{if(goTo($('gotoInput').value))closeGoto();else $('gotoInput').reportValidity();});
listen('gotoCancel',closeGoto);$('gotoInput').addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();$('gotoApply').click();}if(e.key==='Escape'){e.preventDefault();closeGoto();}});
listen('outline',()=>toggleOutline());listen('outlineClose',()=>toggleOutline(false));$('outlineFilter').addEventListener('input',updateOutline);
listen('palette',()=>{if(loaded&&!busy)action('editor.action.quickCommand');});
listen('fold',()=>{if(loaded&&!busy)action('editor.foldAll');editor.focus();});listen('unfold',()=>{if(loaded&&!busy)action('editor.unfoldAll');editor.focus();});
listen('wrap',()=>wrap(!wrapped));listen('whitespace',()=>{spaces=!spaces;editor.updateOptions({renderWhitespace:spaces?'all':'none'});pressed('whitespace',spaces);});
listen('minimap',()=>{minimap=!minimap;editor.updateOptions({minimap:{enabled:minimap}});pressed('minimap',minimap);});
$('tabSize').addEventListener('change',()=>model()?.updateOptions({tabSize:Number($('tabSize').value)}));
listen('zoomOut',()=>setFont(fontSize-1));listen('zoomIn',()=>setFont(fontSize+1));listen('zoomReset',()=>setFont(14));listen('theme',()=>setTheme(!dark));
editor.onDidChangeModelContent(()=>{queueStatus();clearTimeout(outlineTimer);outlineTimer=setTimeout(updateOutline,180);});
editor.onDidChangeCursorPosition(queueStatus);editor.onDidChangeCursorSelection(queueStatus);
document.addEventListener('keydown',e=>{if(!(e.ctrlKey||e.metaKey)||e.altKey||e.shiftKey)return;const key=e.key.toLowerCase();if(key==='s'||key==='g'){e.preventDefault();e.stopImmediatePropagation();if(key==='s')requestSave();else openGoto();}},true);
new ResizeObserver(()=>editor.layout()).observe($('workspace'));
// Workbench mode: native host owns opaque document ids and all paths, while Monaco
// retains model, undo stack, and view state independently for each open tab.
const documents=new Map();let workspaceMode=false,activeDocument=null,lastState='';
function notifyWorkspace(){
 if(!workspaceMode||!window.chrome?.webview?.postMessage)return;
 const state=JSON.stringify(workspaceState());if(state!==lastState){lastState=state;window.chrome.webview.postMessage("changed");}
}
function workspaceState(){return Array.from(documents,([id,d])=>({id,dirty:d.model.getValue(monaco.editor.EndOfLinePreference.LF)!==d.baseline}));}
function configureWorkbench(useDark){workspaceMode=true;document.body.classList.add('ide-mode');setTheme(useDark);return true;}
function openDocument(id,v,path){
 if(!workspaceMode||documents.size>=12||documents.has(id)||typeof id!=='string'||!/^[a-f0-9]{32}$/.test(id)||typeof v!=='string'||bytes(v)>maxText||typeof path!=='string')return false;
 const ext=path.toLowerCase().split('.').pop(),language=Object.hasOwn(modes,ext)?modes[ext]:'plaintext';
 const docModel=monaco.editor.createModel(v,language,monaco.Uri.parse('inmemory://raaya/'+id+'.'+(Object.hasOwn(modes,ext)?ext:'txt')));
 docModel.setEOL(monaco.editor.EndOfLineSequence.LF);docModel.updateOptions({tabSize:Number($('tabSize').value),insertSpaces:true});
 documents.set(id,{model:docModel,path,language,baseline:docModel.getValue(),view:null});
 return selectDocument(id);
}
function selectDocument(id){
 const d=documents.get(id);if(!d)return false;
 const previous=documents.get(activeDocument);if(previous)previous.view=editor.saveViewState();
 const old=model();editor.setModel(d.model);if(!previous&&old&&!Array.from(documents.values()).some(x=>x.model===old))old.dispose();
 activeDocument=id;loaded=true;loadedPath=d.path;baseline=d.baseline;readOnly=false;mode=d.language;
 editor.updateOptions({readOnly:busy,quickSuggestions:true,suggestOnTriggerCharacters:true});
 if(d.view)editor.restoreViewState(d.view);else editor.setPosition({lineNumber:1,column:1});
 $('fileName').textContent=d.path.split('/').pop();$('fileName').title=d.path;$('language').textContent=mode.toUpperCase();
 updateOutline();queueStatus();editor.focus();return true;
}
function readDocument(id){const d=documents.get(id);if(!d)return null;const v=d.model.getValue(monaco.editor.EndOfLinePreference.LF);return bytes(v)<=maxText?v:null;}
function markDocumentSaved(id,v){const d=documents.get(id);if(!d||typeof v!=='string'||bytes(v)>maxText)return false;d.baseline=v;if(activeDocument===id)baseline=v;queueStatus();return true;}
function closeDocument(id){const d=documents.get(id);if(!d)return false;if(activeDocument===id){editor.setModel(null);activeDocument=null;loaded=false;readOnly=true;}documents.delete(id);d.model.dispose();if(!activeDocument&&documents.size)selectDocument(documents.keys().next().value);else if(!documents.size){editor.updateOptions({readOnly:true});$('fileName').textContent='No file';$('language').textContent='Plain text';}queueStatus();return true;}
function tool(id){if(!['find','replace','undo','redo','gotoLine','outline','palette','fold','unfold','wrap','minimap','whitespace','zoomIn','zoomOut','zoomReset'].includes(id))return false;$(id)?.click();return true;}
window.raayaEditor=Object.freeze({configureWorkbench,openDocument,selectDocument,readDocument,markDocumentSaved,closeDocument,workspaceState,setTheme,tool,load,text,find,replace,undo,redo,wrap,goTo,setBusy,markSaved,requestSave});
queueStatus();
