'use strict';
const editor=ace.edit('editor');
ace.config.set('basePath','ace');
ace.config.set('modePath','ace');
ace.config.set('themePath','ace');
editor.setOptions({showPrintMargin:false,fontSize:14,showLineNumbers:true,showFoldWidgets:true,useSoftTabs:true,tabSize:4,wrap:false});
editor.session.setUseWorker(false);
const modes={php:'php',html:'html',htm:'html',js:'javascript',mjs:'javascript',cjs:'javascript',jsx:'javascript',css:'css',json:'json',cs:'csharp',kt:'kotlin',kts:'kotlin',java:'java',py:'python',md:'markdown',sql:'sql',xml:'xml',xaml:'xml',yml:'yaml',yaml:'yaml',sh:'sh',ps1:'powershell',ts:'typescript',tsx:'typescript',vue:'vue'};
window.raayaEditor=Object.freeze({
  load(text,path,readOnly,dark){
    const extension=path.toLowerCase().split('.').pop();
    editor.session.setMode('ace/mode/'+(Object.hasOwn(modes,extension)?modes[extension]:'text'));
    editor.setTheme('ace/theme/'+(dark?'tomorrow_night':'chrome'));
    editor.session.setUseWorker(false);
    editor.setValue(text,-1);
    editor.session.setNewLineMode('unix');
    editor.setReadOnly(readOnly);
    editor.session.getUndoManager().reset();
    editor.focus();
    return true;
  },
  text(){return editor.getValue();},
  find(){editor.execCommand('find');},
  undo(){editor.undo();},
  redo(){editor.redo();},
  wrap(enabled){editor.session.setUseWrapMode(enabled);}
});
editor.setReadOnly(true);
