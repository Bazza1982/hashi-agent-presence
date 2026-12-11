/* A local, read-only resource stream. Native Windows sampling owns the clock.
   No network requests, invented samples, browser polling, or persistent history. */
var SystemResources = (function () {
  "use strict";
  function finite(v) { return typeof v==="number" && Number.isFinite(v) && v>=0; }
  function percent(v) { return finite(v) && v<=100 ? v : null; }
  function bytes(v) {
    if(!finite(v))return "—";
    var units=["B","KiB","MiB","GiB","TiB"],i=0;
    while(v>=1024&&i<units.length-1){v/=1024;i++;}
    return (v>=100?Math.round(v):v.toFixed(v>=10?1:2))+" "+units[i];
  }
  function clean(value) {
    if(!value || !finite(value.timestamp) || Math.abs(Date.now()-value.timestamp)>15000)return null;
    function list(v){return Array.isArray(v)?v.slice(0,32):[];}
    function name(v){return typeof v==="string"?v.slice(0,160):"";}
    function number(v){return finite(v)?v:null;}
    return {timestamp:value.timestamp,cpu:percent(value.cpu),ramUsed:number(value.ramUsed),ramTotal:number(value.ramTotal),
      gpus:list(value.gpus).map(function(g){return {id:name(g.id),name:name(g.name),percent:percent(g.percent),
        dedicatedUsed:number(g.dedicatedUsed),dedicatedTotal:number(g.dedicatedTotal),sharedUsed:number(g.sharedUsed),sharedTotal:number(g.sharedTotal)};}),
      disks:list(value.disks).map(function(d){return {name:name(d.name),percent:percent(d.percent),read:number(d.read),write:number(d.write)};}),
      networks:list(value.networks).map(function(n){return {id:name(n.id),name:name(n.name),kind:n.kind==="wifi"?"wifi":"ethernet",
        receive:number(n.receive),send:number(n.send)};})};
  }
  function create(parent) {
    var root=document.createElement("div");root.id="live-surface-widget";root.dataset.widget="system-resources";
    root.style.display="none";parent.appendChild(root);
    var active=false,sample=null,received=0,history={},stale=false,staleTimer=0,locale={language:"en",strings:{}},tiles={};
    if(!document.getElementById("system-resources-style")){
      var css=document.createElement("style");css.id="system-resources-style";
      css.textContent=`
#live-surface-widget[data-widget="system-resources"] {position:absolute;inset:0;box-sizing:border-box;padding:36px 58px 30px;background:transparent;color:#eee8df;font-family:"Segoe UI","Microsoft YaHei",sans-serif;opacity:.92;display:flex!important;flex-direction:column;font-variant-numeric:tabular-nums}
#live-surface-widget[data-widget="system-resources"][style*="display: none"] {display:none!important}
.sr-heading {display:flex;align-items:baseline;justify-content:space-between;gap:20px;margin-bottom:18px;white-space:nowrap}
.sr-title {font-size:35px;letter-spacing:2px;font-weight:500}
.sr-status {font-size:22px;opacity:.78}
.sr-grid {display:grid;grid-template-columns:1fr 1fr;grid-template-rows:repeat(3,minmax(0,1fr));gap:17px 45px;flex:1;min-height:0}
.sr-tile {min-width:0;overflow:hidden;border-top:1px solid #c5b69f54;padding-top:9px}
.sr-top {display:flex;align-items:baseline;justify-content:space-between;gap:12px;white-space:nowrap}
.sr-label {font-size:29px;opacity:.8}
.sr-main {font-size:43px;font-weight:500;white-space:nowrap}
.sr-detail {font-size:23px;white-space:nowrap;text-overflow:ellipsis;overflow:hidden;opacity:.8;margin-top:2px}
.sr-graph {width:100%;height:22px;display:block;margin-top:4px;overflow:visible;opacity:.75}
.sr-graph polyline {fill:none;stroke:#b6d2ca;stroke-width:2;vector-effect:non-scaling-stroke}
.sr-graph .sr-send {stroke:#e7cda9;opacity:.8}
.sr-footer {font-size:20px;opacity:.68;margin-top:10px;white-space:nowrap}
#live-surface[data-presentation="window"] #live-surface-widget[data-widget="system-resources"] {padding:32px 50px 28px;opacity:1}
#live-surface[data-presentation="window"] .sr-heading {margin-bottom:10px}
#live-surface[data-presentation="window"] .sr-title {font-size:38px;font-weight:600}
#live-surface[data-presentation="window"] .sr-status {font-size:23px}
#live-surface[data-presentation="window"] .sr-grid {grid-template-columns:1fr;grid-template-rows:repeat(6,minmax(0,1fr));gap:6px}
#live-surface[data-presentation="window"] .sr-tile {padding-top:6px;border-color:var(--projection-line);position:relative}
#live-surface[data-presentation="window"] .sr-label {font-size:35px;opacity:1}
#live-surface[data-presentation="window"] .sr-main {font-size:44px;font-weight:600}
#live-surface[data-presentation="window"] .sr-detail {font-size:25px;max-width:70%;color:var(--projection-soft);opacity:1}
#live-surface[data-presentation="window"] .sr-graph {position:absolute;right:0;bottom:5px;width:26%;height:24px;margin:0}
#live-surface[data-presentation="window"] .sr-graph polyline {stroke:var(--projection-line)}
#live-surface[data-presentation="window"] .sr-graph .sr-send {stroke:var(--projection-soft)}
#live-surface[data-presentation="window"] .sr-footer {font-size:21px;color:var(--projection-soft);opacity:1;margin-top:8px}
`;
      document.head.appendChild(css);
    }
    function node(tag,cls,parent){var e=document.createElement(tag);e.className=cls;parent.appendChild(e);return e;}
    var heading=node("div","sr-heading",root),title=node("span","sr-title",heading),status=node("span","sr-status",heading);
    var grid=node("div","sr-grid",root),footer=node("div","sr-footer",root);
    ["cpu","ram","gpu","vram","disk","network"].forEach(function(id){
      var tile=node("div","sr-tile",grid);tile.dataset.metric=id;
      var top=node("div","sr-top",tile),label=node("span","sr-label",top),main=node("span","sr-main",top);
      var detail=node("div","sr-detail",tile),svg=document.createElementNS("http://www.w3.org/2000/svg","svg");
      svg.setAttribute("viewBox","0 0 300 24");svg.setAttribute("preserveAspectRatio","none");svg.classList.add("sr-graph");tile.appendChild(svg);
      tiles[id]={label:label,main:main,detail:detail,svg:svg};
    });
    function t(key){return locale.strings["resources."+key]||key;}
    function pct(v){return v===null||v===undefined?"—":Math.round(v)+"%";}
    function total(used,capacity){return finite(used)&&finite(capacity)&&capacity>0?bytes(used)+" / "+bytes(capacity):t("unavailable");}
    function ratio(used,capacity){return finite(used)&&finite(capacity)&&capacity>0?Math.min(100,used/capacity*100):null;}
    function record(key,a,b){
      var h=history[key]||(history[key]=[]);h.push([a,b]);if(h.length>30)h.shift();
    }
    function graph(tile,key,rate){
      tile.svg.replaceChildren();
      var h=history[key]||[],max=rate?Math.max(1,...h.flat().filter(finite)):100;
      [0,1].forEach(function(series){
        var points=[];
        function flush(){if(points.length>1){var line=document.createElementNS("http://www.w3.org/2000/svg","polyline");
          line.setAttribute("points",points.join(" "));if(series)line.classList.add("sr-send");tile.svg.appendChild(line);}points=[];}
        h.forEach(function(v,i){if(!finite(v[series])){flush();return;}points.push((i*300/29).toFixed(1)+","+(23-Math.min(1,v[series]/max)*22).toFixed(1));});
        flush();
      });
    }
    function paint(){
      title.textContent=t("title");
      status.textContent=!active?t("paused"):stale?t("unavailable"):sample?t("live"):t("sampling");
      footer.textContent=t("footer");
      var s=sample||{},page=s.timestamp?Math.floor(s.timestamp/6000):0;
      var gpu=(s.gpus||[])[page%(s.gpus||[]).length],disk=(s.disks||[])[page%(s.disks||[]).length],
        net=(s.networks||[])[page%(s.networks||[]).length];
      function tile(id,label,value,detail,key,rate){var e=tiles[id];e.label.textContent=label;e.main.textContent=value;e.detail.textContent=detail;graph(e,key||id,rate);}
      tile("cpu","CPU",pct(s.cpu),t("machine"));
      tile("ram","RAM",pct(ratio(s.ramUsed,s.ramTotal)),total(s.ramUsed,s.ramTotal));
      var gpuIndex=gpu?(s.gpus.indexOf(gpu)):0,gpuLabel="GPU"+(gpu?" "+gpuIndex+(s.gpus.length>1?"/"+s.gpus.length:""):"");
      tile("gpu",gpuLabel,pct(gpu?gpu.percent:null),gpu?gpu.name:t("unavailable"),gpu?"gpu:"+gpu.id:"gpu");
      var shared=gpu&&gpu.dedicatedTotal===0;
      var used=gpu?(shared?gpu.sharedUsed:gpu.dedicatedUsed):null,cap=gpu?(shared?gpu.sharedTotal:gpu.dedicatedTotal):null;
      tile("vram",shared?t("shared"):"VRAM",pct(ratio(used,cap)),gpu?total(used,cap):t("unavailable"),gpu?"vram:"+gpu.id:"vram");
      tile("disk",t("disk"),pct(disk?disk.percent:null),disk?disk.name+" · R "+bytes(disk.read)+"/s  W "+bytes(disk.write)+"/s":t("unavailable"),disk?"disk:"+disk.name:"disk");
      tile("network",net?t(net.kind):t("network"),net?"↓ "+bytes(net.receive)+"/s":"—",
        net?"↑ "+bytes(net.send)+"/s · "+net.name:t("unavailable"),net?"net:"+net.id:"network",true);
    }
    function update(value){
      if(!active)return false;
      var s=clean(value);if(!s||sample&&s.timestamp<=sample.timestamp)return false;
      sample=s;received++;stale=false;clearTimeout(staleTimer);
      staleTimer=setTimeout(function(){if(active){sample=null;history={};stale=true;paint();}},4500);
      record("cpu",s.cpu,null);record("ram",ratio(s.ramUsed,s.ramTotal),null);
      s.gpus.forEach(function(g){record("gpu:"+g.id,g.percent,null);record("vram:"+g.id,
        g.dedicatedTotal===0?ratio(g.sharedUsed,g.sharedTotal):ratio(g.dedicatedUsed,g.dedicatedTotal),null);});
      s.disks.forEach(function(d){record("disk:"+d.name,d.percent,null);});
      s.networks.forEach(function(n){record("net:"+n.id,n.receive,n.send);});
      // Device hot-plug cannot grow history indefinitely.
      var valid=new Set(["cpu","ram",...s.gpus.flatMap(g=>["gpu:"+g.id,"vram:"+g.id]),
        ...s.disks.map(d=>"disk:"+d.name),...s.networks.map(n=>"net:"+n.id)]);
      Object.keys(history).forEach(k=>{if(!valid.has(k))delete history[k];});
      paint();return true;
    }
    paint();
    return {root:root,configure:function(){},setLocale:function(v){locale=v||{language:"en",strings:{}};paint();},
      setActive:function(v){v=!!v;if(active===v)return;active=v;sample=null;history={};stale=false;clearTimeout(staleTimer);paint();},
      update:update,refresh:function(){},
      state:function(){return {stream:"system-resources",active:active,status:stale?"unavailable":sample?"ready":"sampling",
        received:received,snapshot:sample,historyLength:Math.max(0,...Object.values(history).map(h=>h.length)),
        labels:Object.fromEntries(Object.entries(tiles).map(([k,v])=>[k,{label:v.label.textContent,value:v.main.textContent,detail:v.detail.textContent}]))};},
      dispose:function(){active=false;clearTimeout(staleTimer);history={};sample=null;root.remove();}};
  }
  return {create:create,clean:clean,bytes:bytes};
})();
