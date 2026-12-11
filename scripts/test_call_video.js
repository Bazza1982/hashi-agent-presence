"use strict";
const fs=require("fs"),vm=require("vm"),assert=require("assert");
class Video {
 constructor(id){Object.assign(this,{id,dataset:{},style:{display:"none"},listeners:{},frames:[],readyState:4,currentTime:0,
 duration:2,videoWidth:512,videoHeight:288,paused:true,muted:true,volume:1,loop:false,plays:0});}
 play(){this.paused=false;this.plays++;return Promise.resolve();}
 pause(){this.paused=true;} load(){} removeAttribute(k){delete this[k];}
 addEventListener(k,f){(this.listeners[k]||=[]).push(f);}
 removeEventListener(k,f){this.listeners[k]=(this.listeners[k]||[]).filter(x=>x!==f);}
 requestVideoFrameCallback(f){this.frames.push(f);return this.frames.length;}
 dispatch(k){if(this["on"+k])this["on"+k]();for(const f of [...(this.listeners[k]||[])])f();}
 present(t=.1){this.currentTime=t;for(const f of this.frames.splice(0))f(0,{mediaTime:t});}
}
const param=()=>({value:1,setTargetAtTime(v){this.value=v;},cancelScheduledValues(){},setValueAtTime(v){this.value=v;},linearRampToValueAtTime(v){this.value=v;}});
function harness(){
 let bootRemoved=false;
 const videos={},nodes={},messages=[];for(const id of ["b0","b1","b2","b3","e0","e1","g0","g1","sp0","sp1","sp2","cv0","cv1","cv2"])videos[id]=new Video(id);
 const canvas=()=>({getContext:()=>new Proxy({},{get:(_,k)=>k==="getImageData"?()=>({data:new Uint8ClampedArray(640*360*4)}):()=>{}})});
 class AC {constructor(){this.state="running";this.currentTime=0;this.destination={};}createGain(){return{gain:param(),connect(){}};}
 createMediaElementSource(){return{connect(){}};}createDynamicsCompressor(){return{threshold:param(),knee:param(),ratio:param(),attack:param(),release:param(),connect(){}};}
 createAnalyser(){return{fftSize:32,connect(){},getFloatTimeDomainData(){}};}resume(){return Promise.resolve();}}
 const sandbox={innerWidth:640,innerHeight:360,performance:{now:()=>30000},requestAnimationFrame(){},
 setTimeout(){return 1;},clearTimeout(){},setInterval(){return 1;},clearInterval(){},
 navigator:{mediaDevices:{enumerateDevices:()=>Promise.resolve([]),addEventListener(){}}},fetch:()=>Promise.resolve({ok:true,arrayBuffer:()=>Promise.resolve(new ArrayBuffer(8))}),
 window:{AudioContext:AC,addEventListener(){},removeEventListener(){},chrome:{webview:{postMessage:s=>messages.push(JSON.parse(s))}}},
 document:{body:{setAttribute(){},appendChild(v){videos[v.id]=v;}},addEventListener(){},removeEventListener(){},
 createElement:t=>t==="canvas"?canvas():new Video("dynamic-audio"),getElementById(id){if(id==="cv-1"||(id==="boot"&&bootRemoved))return null;return videos[id]||(nodes[id]||={dataset:{},style:{},addEventListener(){},removeEventListener(){},getContext:()=>({})});}},
 Float32Array,Uint8ClampedArray,ArrayBuffer,JSON,Math,Number,Object,Promise,String,isFinite};
 const html=fs.readFileSync(process.argv[2]||"src/Hashiko/Pipeline/player.html","utf8");
 vm.runInNewContext(html.match(/<script>([\s\S]*)<\/script>/)[1],sandbox);
 return{api:sandbox.window.hashiko,v:videos,messages,removeBoot(){bootRemoved=true;},
 reports:()=>messages.filter(x=>x.type==="callvideo").map(x=>JSON.parse(x.detail))};
}
let checks=0;const check=(v,m)=>{assert(v,m);checks++;};
const begin=h=>h.api.callVideoBegin({context_id:"context",enter:"enter.mp4",idle:"idle.mp4",exit:"exit.mp4"});
const load=(h,id)=>{h.v[id].dispatch("loadeddata");h.v[id].present();};
const prepare=(h,g=0,id="reply")=>h.api.callVideoPrepare({context_id:"context",utterance_id:id,generation:g,url:"reply.mp4"});
const commit=(h,g=0,id="reply")=>h.api.callVideoCommit({context_id:"context",utterance_id:id,generation:g});
{
 const h=harness();begin(h);load(h,"cv0");prepare(h);load(h,"cv2");
 check(h.v.cv2.paused&&h.v.cv2.muted,"preparation cannot play audio");
 check(h.reports().some(x=>x.event==="prepared"),"preparation has its own receipt");
 commit(h);check(h.v.cv2.paused,"reply waits for enter animation");
 h.v.cv0.dispatch("ended");
 check(h.v.cv0.src==="enter.mp4"&&h.v.cv0.style.display==="block","outgoing frame stays until incoming frame is presented");
 h.v.cv1.dispatch("loadeddata");
 check(h.v.cv0.src==="enter.mp4","loadeddata alone does not release the outgoing frame");
 h.v.cv1.currentTime=.2;
 h.v.cv1.dispatch("playing");
 h.v.cv1.dispatch("timeupdate");
 check(h.v.cv0.src==="enter.mp4"&&h.v.cv0.style.display==="block","playback clock is not proof of an incoming frame");
 h.v.cv1.present(0);
 check(h.v.cv0.src===undefined&&h.v.cv0.paused&&h.v.cv0.style.display==="none","presented frame releases the retired clip");
 check(!h.v.cv2.paused&&!h.v.cv2.muted,"committed reply plays with its own audio");
 h.v.cv2.present();check(h.reports().some(x=>x.event==="started"),"started requires a presented frame");
 commit(h);check(h.v.cv2.plays===1,"commit retry never replays");
 const stale=h.v.cv2.onended;
 h.api.callVideoInterrupt({context_id:"context",generation:1});
 check(h.v.cv2.paused&&h.v.cv2.muted,"barge-in immediately stops audio");
 const n=h.reports().length;stale();check(h.reports().length===n,"cancelled completion callback is fenced");
 prepare(h,0,"late");check(h.v.cv2.src===undefined,"old generation is not loaded");
 prepare(h,1,"next");load(h,"cv2");commit(h,1,"next");h.v.cv2.present();
 h.v.cv2.dispatch("ended");check(h.reports().at(-1).event==="completed"&&h.v.cv2.muted,"finish returns to silent idle");
 h.api.callVideoEnd("context");load(h,"cv0");h.v.cv0.dispatch("ended");
 check(h.reports().at(-1).event==="finished","exit finishes cleanly");
 const plays=h.v.cv2.plays;prepare(h,1,"after-end");commit(h,1,"after-end");
 check(h.v.cv2.plays===plays,"ended call cannot restart");
}
{
 const h=harness();begin(h);load(h,"cv0");h.api.callVideoEnd("context");
 h.v.cv0.dispatch("ended");check(h.v.cv1.src==="exit.mp4","early hang-up goes from complete enter to exit");
 load(h,"cv1");h.v.cv1.dispatch("ended");check(h.reports().at(-1).event==="finished","early hang-up settles");
}
{
 const h=harness();begin(h);load(h,"cv0");h.v.cv0.dispatch("ended");load(h,"cv1");
 prepare(h);h.v.cv2.dispatch("error");check(h.reports().at(-1).event==="failed"&&h.v.cv2.muted,"media failure stays silent");
 const before=h.v.cv2.plays;h.api.callVideoCommit({context_id:"wrong",utterance_id:"reply",generation:0});
 check(h.v.cv2.plays===before,"wrong context cannot play");
 h.api.callVideoAbort("context");check(h.reports().at(-1).event==="aborted","pause/reload abort is observable");
}
{
 const h=harness();h.api.setScene(0,"work.mp4");h.api.playPhase(0,true,"");
 begin(h);check(h.v.b0.plays>0,"call takeover prepares a visible work underlay even during boot");
 load(h,"cv0");h.api.callVideoEnd("context");h.v.cv0.dispatch("ended");load(h,"cv1");h.v.cv1.dispatch("ended");
 check(h.v.b0.style.display==="block"&&h.v.cv2.muted,"early call finish reveals work without waiting for startup");
}
{
 const h=harness();h.removeBoot();begin(h);load(h,"cv0");
 check(h.reports().some(x=>x.event==="stage"&&x.stage==="entering"),"a call starts after startup removed its overlay");
}
for(const part of ["full","enter","idle","exit"]) {
 const h=harness();
 h.api.setScene(1,"night-work.mp4");h.api.playPhase(1,true,"");
 h.api.callVideoBegin({context_id:"preview-test",enter:"enter.mp4",idle:"idle.mp4",exit:"exit.mp4",preview_part:part});
 const first=part==="idle"?"idle.mp4":part==="exit"?"exit.mp4":"enter.mp4";
 check(h.v.cv0.src===first,"single preview selects its requested material: "+part);
 load(h,"cv0");check(!h.v.cv0.loop&&h.v.cv0.muted,"preview is silent and bounded: "+part);
 h.v.cv0.dispatch("timeupdate");h.v.cv0.present();
 check(h.reports().filter(x=>x.event==="stage").length===1,"presentation receipt is emitted once despite multiple browser frame signals");
 h.api.callVideoPrepare({context_id:"preview-test",utterance_id:"injected",generation:0,url:"generated.mp4"});
 check(h.v.cv2.src===undefined,"local preview cannot accept generated call speech");
 h.v.cv0.dispatch("ended");
 if(part==="full"){
  check(h.v.cv1.src==="idle.mp4"&&!h.v.cv1.loop,"full preview plays idle exactly once");
  load(h,"cv1");h.v.cv1.dispatch("ended");check(h.v.cv0.src==="exit.mp4","full preview reaches hang-up");
  load(h,"cv0");h.v.cv0.dispatch("ended");
 }
 check(h.reports().at(-1).event==="finished","preview finishes automatically: "+part);
 check(h.v.b1.style.display==="block"&&h.v.cv0.paused&&h.v.cv1.paused,"preview returns to the original scene");
}
{
 const h=harness();
 h.api.callVideoBegin({context_id:"preview-old",enter:"enter.mp4",idle:"idle.mp4",exit:"exit.mp4",preview_part:"full"});
 load(h,"cv0");const late=h.v.cv0.onended;
 h.api.callVideoAbort("preview-old");const count=h.reports().length;late();
 check(h.reports().length===count,"cancelled preview completion is fenced");
 begin(h);load(h,"cv0");late();
 check(h.reports().at(-1).stage==="entering","a late preview cannot move the real call");
}
{
 const h=harness();
 h.api.callVideoBegin({context_id:"preview-failed",enter:"enter.mp4",idle:"idle.mp4",exit:"exit.mp4",preview_part:"idle"});
 h.v.cv0.dispatch("error");
 check(h.reports().at(-1).event==="visual_failed"&&h.v.cv0.paused,"failed preview clears its presentation");
}
console.log("Call video presentation: "+checks+" assertions passed.");
