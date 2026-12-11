/* Local calendar and Open-Meteo weather for coordinates supplied by the native host.
   Windows consent and optional IP discovery belong to the host, never this widget. */
var CalendarWeather = (function () {
  "use strict";
  var memoryCache={},formatters={}, PREFIX="ap.calendar-weather.v1:", FRESH=15*60*1000, MAX_AGE=24*60*60*1000;
  function languageData(value) {
    value=value||{};
    return {language:value.language==="zh"||value.language==="ja"?value.language:"en",strings:value.strings||{}};
  }
  function text(locale,key,args) {
    var value=locale.strings[key];
    return typeof value==="string"?value.replace(/\{(\d+)\}/g,function(_,i){return args&&args[i]!==undefined?args[i]:"";}):key;
  }
  function formats(zone,language) {
    var id=zone+":"+language,tag={zh:"zh-CN",en:"en",ja:"ja-JP"}[language];
    if(!formatters[id])formatters[id]={
      date:new Intl.DateTimeFormat(tag,{timeZone:zone,year:"numeric",month:"long",day:"numeric"}),
      weekday:new Intl.DateTimeFormat(tag,{timeZone:zone,weekday:"long"}),
      time:new Intl.DateTimeFormat(tag,{timeZone:zone,hour:"2-digit",minute:"2-digit",second:"2-digit",hourCycle:"h23"}),
      lunar:language==="zh"?new Intl.DateTimeFormat(tag+"-u-ca-chinese",{timeZone:zone,year:"numeric",month:"long",day:"numeric"}):null
    };
    return formatters[id];
  }
  function calendar(value,zone,locale) {
    locale=languageData(locale);
    var f=formats(zone,locale.language),result={
      date:f.date.format(value),weekday:f.weekday.format(value),time:f.time.format(value),lunar:""};
    if(locale.language!=="zh")return result;
    var parts=f.lunar.formatToParts(value);
    function part(name){var p=parts.find(function(x){return x.type===name;});return p?p.value:"";}
    var n=Number(part("day")),year=part("yearName")||part("relatedYear");
    var day=text(locale,"lunar.days").split(" ")[n-1]||String(n),month=part("month");
    result.lunar=n>=1&&n<=30?text(locale,"lunar.format",[month,day,year]):text(locale,"lunar.unavailable");
    return result;
  }
  function condition(code,day,locale) {
    locale=languageData(locale);
    var key="condition."+code+(code===0?(day?".day":".night"):"");
    return text(locale,Object.hasOwn(locale.strings,key)?key:"condition.unknown");
  }
  function weatherUrl(o) {
    var q=new URLSearchParams({latitude:String(o.latitude),longitude:String(o.longitude),
      current:"temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day",timezone:o.autoTimeZone?"auto":o.timeZone});
    return "https://api.open-meteo.com/v1/forecast?"+q.toString();
  }
  function weatherData(raw,now) {
    var c=raw&&raw.current,u=raw&&raw.current_units,offset=raw&&raw.utc_offset_seconds;
    if(!c||!u||u.temperature_2m!=="°C"||!Number.isFinite(c.temperature_2m)||
       !Number.isInteger(c.weather_code)||!Number.isFinite(offset)||typeof c.time!=="string")
      throw new Error("Invalid weather response");
    var observed=Date.parse(c.time+"Z")-offset*1000;
    if(!Number.isFinite(observed)||observed>now+30*60*1000||now-observed>MAX_AGE||
       c.temperature_2m < -100 || c.temperature_2m > 70)throw new Error("Weather time or value out of range");
    var zone=typeof raw.timezone==="string"?raw.timezone:null;
    if(zone)new Intl.DateTimeFormat("en",{timeZone:zone});
    return {timeZone:zone,temperature:c.temperature_2m,code:c.weather_code,day:c.is_day===1,
      observedAt:observed,observation:c.time,receivedAt:now};
  }
  function create(parent) {
    var locale=languageData(),options=null,active=false,clockTimer=0,weatherTimer=0,requestTimer=0,controller=null;
    var version=0,inFlight=false,nextTry=0,data=null,status="loading",error="",requests=0;
    var root=document.createElement("div");root.id="live-surface-widget";root.style.display="none";
    if(!document.getElementById("calendar-weather-style")){
      var css=document.createElement("style");css.id="calendar-weather-style";
      css.textContent=`
#live-surface-widget {position:absolute;inset:0;box-sizing:border-box;padding:62px 64px;color:#eee8df;background:transparent;font-family:"Segoe UI","Microsoft YaHei",sans-serif;opacity:.9}
#pw-date {font-size:40px;letter-spacing:1px}
#pw-date,#pw-weekday,#pw-time,#pw-lunar {max-width:704px;white-space:nowrap}
#pw-city,#pw-temperature,#pw-condition,#pw-updated {white-space:nowrap}
#pw-weekday {font-size:32px;color:#c4bcb1;margin-top:12px}
#pw-time {font-size:144px;font-weight:300;font-variant-numeric:tabular-nums;letter-spacing:2px;margin-top:27px;line-height:1.25}
#pw-lunar {font-size:34px;color:#d0c6b8;margin-top:22px;letter-spacing:1px}
#pw-weather {position:absolute;top:62px;bottom:62px;left:800px;right:56px;border-left:1px solid #c5b69f36;padding-left:44px}
#pw-city {font-size:37px;letter-spacing:2px;color:#d4cabc}
#pw-temperature {font-size:113px;font-weight:300;margin-top:20px;line-height:1.25;font-variant-numeric:tabular-nums}
#pw-condition {font-size:36px;margin-top:9px;color:#e3d9c8}
#pw-updated {font-size:23px;margin-top:29px;line-height:1.5;color:#bdb4a7}
#pw-source {position:absolute;bottom:22px;right:58px;max-width:calc(100% - 116px);white-space:nowrap;font-size:18px;color:#aaa090}
`;
      document.head.appendChild(css);
    }
    function field(id,host){var n=document.createElement("div");n.id=id;(host||root).appendChild(n);return n;}
    var date=field("pw-date"),weekday=field("pw-weekday"),time=field("pw-time"),lunar=field("pw-lunar");
    var weather=field("pw-weather"),city=field("pw-city",weather),temperature=field("pw-temperature",weather);
    var sky=field("pw-condition",weather),updated=field("pw-updated",weather),source=field("pw-source");
    parent.appendChild(root);
    function key(){return PREFIX+[options.latitude,options.longitude,options.autoTimeZone?"auto":options.timeZone].join(":");}
    function cancel() {
      version++;clearTimeout(requestTimer);requestTimer=0;
      if(controller)controller.abort();controller=null;inFlight=false;
    }
    // Keep translated labels within their existing glass regions. Fonts only
    // shrink when a longer translation needs it; no cropping or lost text.
    function fit(fields) {
      fields.forEach(function(e){
        e.style.fontSize="";
        var size=parseFloat(getComputedStyle(e).fontSize),width=e.clientWidth;
        if(width>0&&e.scrollWidth>width)e.style.fontSize=(size*(width-.5)/e.scrollWidth)+"px";
      });
    }
    function renderCalendar() {
      if(!options)return;
      var showLunar=locale.language==="zh";
      lunar.style.display=showLunar?"":"none";
      try{
        var c=calendar(new Date(),options.autoTimeZone&&data&&data.timeZone||options.timeZone,locale);
        date.textContent=c.date;weekday.textContent=c.weekday;time.textContent=c.time;lunar.textContent=c.lunar;
      }catch(e){lunar.textContent=showLunar?text(locale,"lunar.unavailable"):"";}
      fit([date,weekday,time,lunar]);
    }
    function clock() {
      if(!active||!options)return;
      renderCalendar();
      clearTimeout(clockTimer);clockTimer=setTimeout(clock,1005-(Date.now()%1000));
    }
    function renderWeather() {
      if(!options)return;
      var names=options.cityNames||{};
      city.textContent=options.locationStatus==="unconfigured"?text(locale,"location.no_city"):names[locale.language]||names.en||options.city||
        text(locale,options.locationSource==="ip"?"location.ip":"location.current");
      source.textContent=text(locale,"source");
      if(options.locationSource&&options.locationSource!=="pack"){
        var hint=options.ipBased||options.locationSource==="ip"?text(locale,"location.ip"):
          options.accuracyMeters?text(locale,"location.accuracy",[Math.ceil(options.accuracyMeters)]):text(locale,"location.windows");
        source.textContent+=" · "+hint;
      }
      if(options.locationStatus&&options.locationStatus!=="ready"){
        temperature.textContent="—";sky.textContent=text(locale,"location."+options.locationStatus);
        updated.textContent="";fit([city,temperature,sky,updated,source]);return;
      }
      if(!data){
        temperature.textContent="—";
        sky.textContent=text(locale,status==="loading"?"loading":"unavailable");
        updated.textContent=status==="loading"?"":text(locale,"retry");
        fit([city,temperature,sky,updated,source]);
        return;
      }
      var old=status!=="ready"||Date.now()-data.observedAt>90*60*1000;
      temperature.textContent=Math.round(data.temperature)+"°C";
      sky.textContent=condition(data.code,data.day,locale);
      updated.textContent=text(locale,old?"stale":"updated",
        [old?data.observation.slice(5).replace("T"," "):data.observation.slice(11,16)]);
      fit([city,temperature,sky,updated,source]);
    }
    function schedule() {
      clearTimeout(weatherTimer);weatherTimer=0;
      if(active)weatherTimer=setTimeout(function(){refresh(false);},Math.max(1000,nextTry-Date.now()));
    }
    function cache() {
      var item={v:1,data:data};
      if(options.persistent===false){
        memoryCache[key()]=item;
        var keys=Object.keys(memoryCache);if(keys.length>8)delete memoryCache[keys[0]];
      }else try{localStorage.setItem(key(),JSON.stringify(item));}catch(e){}
    }
    function readCache() {
      try{
        var item=options.persistent===false?memoryCache[key()]:JSON.parse(localStorage.getItem(key())||"null"),d=item&&item.data;
        if(item&&item.v===1&&d&&Number.isFinite(d.temperature)&&Number.isInteger(d.code)&&
           typeof d.observation==="string"&&Number.isFinite(d.observedAt)&&Number.isFinite(d.receivedAt)&&
           Date.now()-d.observedAt<MAX_AGE&&d.observedAt<=Date.now()+30*60*1000){
          data=d;status=Date.now()-d.receivedAt<FRESH?"ready":"stale";
          nextTry=d.receivedAt+FRESH;
        }
      }catch(e){}
    }
    function refresh(force) {
      if(!active||!options||inFlight||options.locationStatus&&options.locationStatus!=="ready")return;
      var now=Date.now();
      if(!force&&now<nextTry){renderWeather();schedule();return;}
      var v=++version;inFlight=true;error="";
      if(!data)status="loading";renderWeather();
      controller=new AbortController();var current=controller;
      requestTimer=setTimeout(function(){current.abort();},10000);
      requests++;
      fetch(weatherUrl(options),{mode:"cors",credentials:"omit",cache:"no-store",signal:current.signal})
        .then(function(r){if(!r.ok)throw new Error("HTTP "+r.status);return r.json();})
        .then(function(raw){
          if(v!==version||!active)return;
          data=weatherData(raw,Date.now());status=Date.now()-data.observedAt>90*60*1000?"stale":"ready";
          nextTry=Date.now()+FRESH;cache();
        }).catch(function(e){
          if(v!==version||!active)return;
          status=data?"stale":"unavailable";error=e.name||"network";nextTry=Date.now()+60000;
        }).finally(function(){
          if(v!==version)return;
          clearTimeout(requestTimer);requestTimer=0;controller=null;inFlight=false;
          renderWeather();schedule();
        });
    }
    return {
      root:root,
      setLocale:function(value){
        locale=languageData(value);root.lang=locale.language;root.dataset.language=locale.language;
        renderCalendar();renderWeather();
      },
      configure:function(o){
        cancel();clearTimeout(clockTimer);clearTimeout(weatherTimer);active=false;
        options=o;data=null;status="loading";error="";nextTry=0;requests=0;
        // Intl also validates the explicit time zone before network activity.
        formats(o.timeZone,locale.language);if(!o.locationStatus||o.locationStatus==="ready")readCache();renderCalendar();renderWeather();
      },
      setActive:function(value){
        if(active===!!value)return;active=!!value;
        if(active){clock();refresh(false);}
        else{clearTimeout(clockTimer);clearTimeout(weatherTimer);cancel();}
      },
      refresh:function(){refresh(true);},
      state:function(){return {
        language:locale.language,source:source.textContent,active:active,date:date.textContent,weekday:weekday.textContent,time:time.textContent,lunar:lunar.textContent,
        city:city.textContent,temperature:temperature.textContent,condition:sky.textContent,updated:updated.textContent,
        status:status,error:error,requests:requests,inFlight:inFlight,
        observation:data?data.observation:null,receivedAt:data?data.receivedAt:null,
        timeZone:options?(options.autoTimeZone&&data&&data.timeZone||options.timeZone):null,
        locationSource:options?options.locationSource||"pack":null,
        locationStatus:options?options.locationStatus||"ready":null
      };},
      dispose:function(){active=false;cancel();clearTimeout(clockTimer);clearTimeout(weatherTimer);root.remove();}
    };
  }
  return {create:create,calendar:calendar,condition:condition,weatherData:weatherData,weatherUrl:weatherUrl,cachePrefix:PREFIX,
    clearPrivateCache:function(){memoryCache={};}};
})();
