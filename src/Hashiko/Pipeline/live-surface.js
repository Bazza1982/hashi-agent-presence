/* A calibrated, optional plane inside the existing video compositor.
   Content is data and local media; no page navigation or background re-encode. */
var LiveSurfaceRuntime = (function () {
  "use strict";
  function project(corners, width, height) {
    var x=corners.map(function(p){return p[0];}), y=corners.map(function(p){return p[1];});
    var dx1=x[1]-x[2], dx2=x[3]-x[2], sx=x[0]-x[1]+x[2]-x[3];
    var dy1=y[1]-y[2], dy2=y[3]-y[2], sy=y[0]-y[1]+y[2]-y[3];
    var den=dx1*dy2-dx2*dy1;
    if (!isFinite(den) || Math.abs(den)<1e-8) throw new Error("Degenerate surface");
    var g=(sx*dy2-dx2*sy)/den, h=(dx1*sy-sx*dy1)/den;
    return [(x[1]-x[0]+g*x[1])/width,(y[1]-y[0]+g*y[1])/width,0,g/width,
      (x[3]-x[0]+h*x[3])/height,(y[3]-y[0]+h*y[3])/height,0,h/height,
      0,0,1,0,x[0],y[0],0,1];
  }
  function create(opt) {
    var spec=null, scenes=[], calibration=null, inView=false, enabled=true, active=false, kind="card", reason="unconfigured";
    var root=null, plane=null, card=null, media=null, picture=null, clock=null, date=null;
    var title=null, body=null, status=null, frame=0, revision=0, stable=0, lastSecond=-1;
    var geometry="", projected=[], audioRouted=false, playError="", disposed=false, widget=null, widgetStream="", locale={language:"en",strings:{}};
    function emit(detail) { if(opt.post) opt.post("livesurface","",JSON.stringify(detail)); }
    function ensure() {
      if(root) return;
      var css=document.createElement("style");
      css.textContent=`
#live-surface {position:absolute;inset:0;z-index:4;overflow:hidden;pointer-events:none;display:none}
#live-surface-plane {position:absolute;left:0;top:0;transform-origin:0 0;overflow:hidden;background:#101d26;color:#e9f1f3;font-family:"Segoe UI","Microsoft YaHei",sans-serif}
/* A glass widget paints text only: the original moving screen supplies its
   full edge, reflected light and foreground occlusion without a second matte. */
#live-surface[data-kind="widget"] #live-surface-plane {background:transparent}
#live-surface-card {position:absolute;inset:0;padding:56px 62px;box-sizing:border-box;background:radial-gradient(ellipse at 95% 15%,#254a4b,transparent 65%),linear-gradient(120deg,#10252b,#19272f)}
#live-surface-card .ls-top {display:flex;justify-content:space-between;align-items:center;color:#b4cecc;font-size:27px;letter-spacing:2px}
#live-surface-card .ls-mark {display:inline-block;width:11px;height:11px;margin-right:16px;border-radius:50%;background:#a5e0ca;animation:ls-breathe 2.5s ease-in-out infinite}
#live-surface-clock {font-size:81px;font-weight:300;letter-spacing:5px;margin-top:28px;font-variant-numeric:tabular-nums}
#live-surface-date {font-size:24px;color:#9eb9b9;margin-top:4px}
#live-surface-title {margin:30px 0 13px;font-size:42px;font-weight:500;letter-spacing:1px}
#live-surface-body {font-size:27px;line-height:1.6;color:#bdcfd1;white-space:pre-wrap;overflow:hidden;max-height:88px}
#live-surface-status {position:absolute;bottom:36px;right:62px;font-size:23px;color:#a5d5ca}
#live-surface-media,#live-surface-image {position:absolute!important;inset:0!important;width:100%!important;height:100%!important;object-fit:contain!important;object-position:center!important;background:#101d26;display:none}
#live-surface[data-active="false"] * {animation-play-state:paused!important}
@keyframes ls-breathe {50% {opacity:.35}}
`;
      document.head.appendChild(css);
      root=document.createElement("div");root.id="live-surface";root.dataset.active="false";
      plane=document.createElement("div");plane.id="live-surface-plane";root.appendChild(plane);
      card=document.createElement("div");card.id="live-surface-card";
      card.innerHTML='<div class="ls-top"><span><i class="ls-mark"></i>LILY · 学习时光</span><span>HASHI</span></div>';
      function field(id) {var e=document.createElement("div");e.id=id;card.appendChild(e);return e;}
      clock=field("live-surface-clock");date=field("live-surface-date");
      title=field("live-surface-title");body=field("live-surface-body");status=field("live-surface-status");
      media=document.createElement("video");media.id="live-surface-media";media.playsInline=true;
      media.preload="auto";media.muted=true;
      picture=document.createElement("img");picture.id="live-surface-image";picture.alt="";
      plane.appendChild(card);plane.appendChild(media);plane.appendChild(picture);
      document.body.appendChild(root);
      media.addEventListener("play",function(){if(!active || kind!=="video") media.pause();});
      media.addEventListener("error",function(){
        if(kind!=="video" || !media.error)return;
        playError="media-decode";emit({event:"failed",reason:playError});hide(playError);
      });
      picture.addEventListener("error",function(){
        if(kind!=="image")return;
        playError="image-decode";emit({event:"failed",reason:playError});hide(playError);
      });
      var observer=new MutationObserver(function(){evaluate(false);});
      ["b0","b1","b2","b3","e0","e1","eh","sp0","sp1","sp2","cv0","cv1","cv2","master","reload-cover"].forEach(function(id){
        var e=document.getElementById(id);if(e)observer.observe(e,{attributes:true,attributeFilter:["style","src"]});
      });
      observer.observe(document.body,{attributes:true,attributeFilter:["style","data-viewport","data-media-mode"]});
      window.addEventListener("resize",function(){geometry="";evaluate(false);});
    }
    function hide(why) {
      reason=why;stable=0;
      if(!root) return;
      var changed=active;active=false;root.dataset.active="false";root.style.display="none";
      if(media) media.pause();
      if(widget)widget.setActive(false);
      if(changed) emit({event:"suspended",reason:why,time:media.currentTime});
    }
    function localUrl(url) {
      var u=new URL(url,location.href);
      if(u.origin!==location.origin || !/^https?:$/.test(u.protocol)) throw new Error("Local pack media required");
      return u.href;
    }
    function content(value) {
      if(!spec) return;
      value=value||{};var next=value.kind||"card";
      if(["card","widget","image","video"].indexOf(next)<0) throw new Error("Unknown surface content");
      // Validate before replacing the visible content.
      var url=(next==="card"||next==="widget")?"":localUrl(value.url||"");
      revision++;if(media)media.pause();
      kind=next;root.dataset.kind=next;playError="";audioRouted=false;lastSecond=-1;
      card.style.display=next==="card"?"block":"none";
      picture.style.display=next==="image"?"block":"none";
      media.style.display=next==="video"?"block":"none";
      if(widget){widget.setActive(false);widget.root.style.display="none";}
      if(next==="widget"){
        var stream=value.stream||"calendar-weather";
        if(["calendar-weather","system-resources"].indexOf(stream)<0)throw new Error("Unknown widget stream");
        if(widget&&widgetStream!==stream){widget.dispose();widget=null;}
        widgetStream=stream;
        if(!widget)widget=(stream==="system-resources"?SystemResources:CalendarWeather).create(plane);
        widget.setLocale(locale);widget.configure(value.options);widget.root.style.display="block";
      }
      if(next==="card") {
        title.textContent=String(value.title||"今天学一点新知识").slice(0,80);
        body.textContent=String(value.body||"把复杂的问题，一步一步讲清楚。").slice(0,280);
        status.textContent=String(value.status||"准备就绪").slice(0,80);
      }
      if(next==="image") picture.src=url;else picture.removeAttribute("src");
      if(next==="video") {
        audioRouted=!!(opt.attachAudio && opt.attachAudio(media.id));
        media.muted=!audioRouted;media.loop=!!value.loop;
        media.src=url;media.load();
      } else {media.removeAttribute("src");media.load();}
      active=false;stable=0;root.style.display="none";root.dataset.active="false";
      evaluate(false);
    }
    function layout(base) {
      var rect=base.getBoundingClientRect(),c=calibration;
      var vw=rect.width,vh=rect.height;
      if(!vw || !vh || base.videoWidth!==c.sourceWidth || base.videoHeight!==c.sourceHeight) return false;
      var pos=getComputedStyle(base).objectPosition;
      var half=document.body.dataset.viewport==="half";
      var key=[c.scene,vw,vh,rect.left,rect.top,half,pos].join(":");
      if(key===geometry) return true;
      var scale=Math.max(vw/c.sourceWidth,vh/c.sourceHeight);
      var ox=rect.left+(vw-c.sourceWidth*scale)*(half?1:.5);
      var oy=rect.top+(vh-c.sourceHeight*scale)*.5;
      projected=c.corners.map(function(p){return [ox+p[0]*c.sourceWidth*scale,oy+p[1]*c.sourceHeight*scale];});
      plane.style.transform="matrix3d("+project(projected,c.contentWidth,c.contentHeight).join(",")+")";
      plane.style.width=c.contentWidth+"px";plane.style.height=c.contentHeight+"px";
      var xs=projected.map(function(p){return p[0];}),ys=projected.map(function(p){return p[1];});
      inView=Math.max.apply(null,xs)>Math.max(0,rect.left) && Math.min.apply(null,xs)<Math.min(innerWidth,rect.right) &&
        Math.max.apply(null,ys)>Math.max(0,rect.top) && Math.min.apply(null,ys)<Math.min(innerHeight,rect.bottom);
      geometry=key;return true;
    }
    function updateClock() {
      var now=new Date(), second=Math.floor(now.getTime()/1000);
      if(second===lastSecond) return;lastSecond=second;
      clock.textContent=[now.getHours(),now.getMinutes(),now.getSeconds()].map(function(v){return String(v).padStart(2,"0");}).join(":");
      date.textContent=now.toLocaleDateString("zh-CN",{year:"numeric",month:"long",day:"numeric",weekday:"long"});
    }
    function startMedia() {
      if(kind!=="video" || playError || media.ended) return;
      var rev=revision;
      var p=media.play();
      if(p&&p.then)p.then(function(){
        if(rev!==revision)return;
        if(!active || kind!=="video")media.pause();
      }).catch(function(e){
        if(rev!==revision || !active)return;
        playError=e.name||"play-failed";hide("play-failed");emit({event:"failed",reason:playError});
      });
    }
    function evaluate(isFrame) {
      if(!spec || disposed) return;
      if(!enabled){hide("disabled");return;}
      var s=opt.stage(),base=s.base;
      if(s.reason){hide(s.reason);return;}
      var selected=base?scenes.find(function(c){return c.scene===base.dataset.src;}):null;
      if(!selected || base.readyState<2 || base.paused || base.ended){
        hide("uncalibrated-scene");return;
      }
      if(calibration!==selected){
        hide("scene-change");calibration=selected;geometry="";
        root.dataset.theme=selected.theme||"";
      }
      if(playError){hide(playError);return;}
      if(!layout(base)){hide("geometry");return;}
      if(!inView){hide("cropped-surface");return;}
      if(!active) {
        if(!isFrame || ++stable<2)return;
        active=true;reason="visible";root.dataset.active="true";root.style.display="block";
        updateClock();startMedia();if(kind==="widget"&&widget)widget.setActive(true);
        emit({event:"resumed",kind:kind,time:media.currentTime});
      }
      if(kind==="card")updateClock();
    }
    function tick() {
      frame=0;if(!spec || disposed)return;
      evaluate(true);frame=requestAnimationFrame(tick);
    }
    function configure(value) {
      if(frame)cancelAnimationFrame(frame);frame=0;
      hide("unconfigured");revision++;spec=null;scenes=[];calibration=null;inView=false;geometry="";projected=[];playError="";
      if(media){media.pause();media.removeAttribute("src");media.load();}
      if(!value)return;
      var views=value.scenes||[value],presentation=value.presentation||"glass";
      if(!Array.isArray(views) || views.length<1 || views.length>4 ||
          ["glass","window"].indexOf(presentation)<0)throw new Error("Surface definition missing");
      views.forEach(function(c){
        if(!c.scene || !c.corners || c.corners.length!==4)throw new Error("Surface calibration missing");
        project(c.corners,c.contentWidth,c.contentHeight);
      });
      spec=value;scenes=views;ensure();root.dataset.presentation=presentation;root.dataset.theme="";
      enabled=value.enabled===undefined?enabled:!!value.enabled;content(value.card||{});
      frame=requestAnimationFrame(tick);
    }
    return {
      configure:configure,
      content:content,
      setLocale:function(value){locale=value;if(widget)widget.setLocale(locale);},
      setEnabled:function(v){enabled=!!v;evaluate(false);},
      refreshWidgetWeather:function(){if(widget&&widgetStream==="calendar-weather")widget.refresh();},
      updateSystemResources:function(value){return !!(widget&&widgetStream==="system-resources"&&widget.update(value));},
      clearPrivateWeatherCache:function(){CalendarWeather.clearPrivateCache();},
      state:function(){return {
        configured:!!spec,enabled:enabled,visible:active,reason:reason,kind:kind,stream:kind==="widget"?widgetStream:"",
        scene:calibration?calibration.scene:"",theme:calibration?calibration.theme||"":"",
        presentation:spec?spec.presentation||"glass":"",
        time:media?media.currentTime:0,paused:media?media.paused:true,
        frames:media?media.getVideoPlaybackQuality().totalVideoFrames:0,
        audioRouted:audioRouted,muted:media?media.muted:true,error:playError,
        clock:clock?clock.textContent:"",title:title?title.textContent:"",
        corners:projected,matrix:plane?plane.style.transform:"",widget:widget?widget.state():null
      };},
      dispose:function(){disposed=true;configure(null);if(widget)widget.dispose();if(root)root.remove();}
    };
  }
  return {create:create,project:project};
})();
