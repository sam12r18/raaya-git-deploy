import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";

// Synthetic renderer protocol fixture: a first write lands before fit/reflow,
// then the same current cursor becomes readable. No actual shell is created.
const posts=[], frames=[], writes=[];
let handler,screen=null,afterFit=null;
const host={clientWidth:800,clientHeight:400,appendChild(){}};
class FakeTerminal {
    constructor(){this.cols=80;this.rows=24;this.options={};this.parser={registerOscHandler(){}};
        this.buffer={active:{type:"normal",baseY:0,cursorY:0,cursorX:100,getLine:()=>screen===null?null:{
            isWrapped:false,translateToString:(trim,start)=>trim&&start===100?"":screen
        }}};}
    loadAddon(){} open(){} onData(){} onResize(){} attachCustomKeyEventHandler(){} focus(){} blur(){}
    write(data,callback){writes.push(()=>{screen=data;callback();});}
    reset(){screen=null;} clear(){screen=null;} dispose(){}
}
class FakeFit {fit(){if(afterFit!==null)screen=afterFit;}}
const context={window:{chrome:{webview:{postMessage:value=>posts.push(value),addEventListener:(_,fn)=>handler=fn}}},
 document:{getElementById:()=>host,createElement:()=>({dataset:{},remove(){}})},
 Terminal:FakeTerminal,FitAddon:{FitAddon:FakeFit},ResizeObserver:class{observe(){}},
 requestAnimationFrame:fn=>(frames.push(fn),frames.length),cancelAnimationFrame(){},console};
vm.runInNewContext(fs.readFileSync(new URL("../src/RaayaGitDeploy.App/Assets/Terminal/terminal.js",import.meta.url),"utf8"),context);
const receive=(type,generation,fields={})=>handler({data:{type,generation,...fields}});
const promptPosts=()=>posts.filter(value=>value.type==="prompt-snapshot");
const frame=()=>{while(frames.length)frames.shift()();};
receive("session",1,{running:true,focus:true});frame();
receive("output",1,{data:null,revision:1}); // invalid output is ignored
receive("output",1,{data:"",revision:2});writes.shift()();
assert.equal(promptPosts().at(-1).revision,2);
assert.equal(promptPosts().at(-1).line,"");
afterFit="PS C:\\repo [RD-test:1]> ";
receive("select",1);frame();
assert.equal(promptPosts().at(-1).line,afterFit);
assert.equal(promptPosts().at(-1).revision,2);
const count=promptPosts().length;
receive("output",1,{data:"partial input",revision:3});
receive("select",1);frame();
assert.equal(promptPosts().length,count); // Never replay prior revision while a newer write is pending.
writes.shift()();
assert.equal(promptPosts().at(-1).revision,3);
assert.equal(promptPosts().at(-1).line,"partial input");
receive("clear",1);
receive("select",1);frame();
assert.equal(promptPosts().at(-1).revision,3); // Reflow after clear must not report another snapshot.
assert.equal(promptPosts().length,count+1);
console.log("PASS: renderer reflow retry, latest revision only, and clear invalidation");
