"""Build a standalone, fixed-scene AP pack from an inspected frame recipe.

Recipes contain frame numbers with exclusive ends and immutable source hashes.
The script prepares candidates, validates media, and installs only with --apply.
Never place this executable script inside a character pack.
"""
from pathlib import Path
import argparse,hashlib,json,os,shutil,subprocess,tempfile
import numpy as np
from PIL import Image
FPS=24;SR=44100
FF=Path(os.environ.get("AP_FFMPEG",str(Path(os.environ["LOCALAPPDATA"])/
 "Microsoft/WinGet/Packages/Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe/ffmpeg-9.0.2-full_build/bin/ffmpeg.exe")))
def run(*args):
 return subprocess.check_output([str(FF),"-v","error",*map(str,args)])
def sha(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()
def dump(p,obj):
 p.parent.mkdir(parents=True,exist_ok=True);p.write_text(json.dumps(obj,ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
def probe(p):
 return json.loads(subprocess.check_output([str(FF.with_name("ffprobe.exe")),"-v","error","-show_streams","-of","json",str(p)]))
def db(x):return float(20*np.log10(max(float(x),1e-12)))
def main():
 ap=argparse.ArgumentParser(description=__doc__);ap.add_argument("recipe",type=Path)
 ap.add_argument("--pack",type=Path,required=True);ap.add_argument("--workdir",type=Path,required=True)
 ap.add_argument("--apply",action="store_true");args=ap.parse_args()
 r=json.loads(args.recipe.read_text(encoding="utf-8"));assert r["schema"]=="ap-simple-recipe/1"
 location=r.get("location")
 assert location is None or isinstance(location,str), "location must be text or null"
 location=(location or "").strip() or "PLANET_EARTH"
 pack=args.pack.resolve();work=args.workdir.resolve();work.mkdir(parents=True,exist_ok=True)
 stage=work/"prepared";stage.mkdir(exist_ok=True);reports=[];sources={}
 for item in r["sources"]:
  src=(pack/item["path"]).resolve();assert src.is_relative_to(pack) and src.is_file()
  assert sha(src)==item["sha256"],"Inspect changed input before updating recipe: "+str(src)
  backup=pack/".originals"/item["sha256"]/src.name;backup.parent.mkdir(parents=True,exist_ok=True)
  if not backup.exists():shutil.copy2(src,backup)
  assert sha(backup)==item["sha256"]
  sources[item["path"]]=src
  if src.suffix.lower()==".mp4":
   v=next(s for s in probe(src)["streams"] if s["codec_type"]=="video")
   assert (v["width"],v["height"],v["r_frame_rate"])==(1280,720,"24/1")
 def clip(relative,source,frames,blend=0,muted=True,crf=16,prepared_audio=False):
  src=sources[source];a,b=frames;n=b-a;assert 0<=a<b and 0<=blend<n/2
  assert isinstance(crf,int) and 0<=crf<=51, "CRF must be an integer from 0 to 51"
  assert b<=int(next(s for s in probe(src)["streams"] if s["codec_type"]=="video")["nb_frames"])
  out=stage/relative;out.parent.mkdir(parents=True,exist_ok=True)
  initial=f"[0:v]trim=start_frame={a}:end_frame={b},setpts=PTS-STARTPTS"
  if blend:
   graph=(initial+f",split=2[h][b];[b]trim=start_frame={blend},setpts=PTS-STARTPTS[body];"
    f"[h]trim=end_frame={blend},setpts=PTS-STARTPTS[head];"
    f"[body][head]xfade=transition=fade:duration={(blend-1)/FPS:.9f}:offset={(n-2*blend)/FPS:.9f},format=yuv420p[v]")
  else:graph=initial+",format=yuv420p[v]"
  target=n-blend
  if muted:audio=np.zeros((round(target/FPS*SR),2),dtype="<f4");gain=0
  else:
   af="anull" if prepared_audio else "highpass=f=40,acompressor=threshold=0.015:ratio=6:attack=2:release=80"
   raw=run("-i",src,"-vn","-af",af,
           "-ar",SR,"-ac","2","-f","f32le","-")
   audio=np.frombuffer(raw,"<f4").reshape(-1,2)[round(a/FPS*SR):round(b/FPS*SR)].copy()
   if blend:
    k=round(blend/FPS*SR);head=audio[:k].copy();audio=audio[k:].copy()
    fade=np.linspace(0,1,k)[:,None];audio[-k:]=audio[-k:]*(1-fade)+head*fade
   rms=np.sqrt(np.mean(audio.astype(float)**2));peak=np.max(np.abs(audio))
   gain=1 if prepared_audio else min(4,10**(-41/20)/max(rms,1e-12),10**(-22/20)/max(peak,1e-12));audio*=gain
  pcm=work/"audio.f32";audio.astype("<f4").tofile(pcm)
  run("-y","-i",src,"-f","f32le","-ar",SR,"-ac","2","-i",pcm,
      "-filter_complex",graph,"-map","[v]","-map","1:a:0","-c:v","libx264","-preset","medium","-crf",crf,
      "-profile:v","high","-pix_fmt","yuv420p","-threads","4","-g","48","-r",FPS,"-frames:v",target,
      "-c:a","aac","-b:a","160k","-movflags","+faststart",out)
  m=probe(out);v=next(s for s in m["streams"] if s["codec_type"]=="video");au=next(s for s in m["streams"] if s["codec_type"]=="audio")
  assert (int(v["nb_frames"]),v["r_frame_rate"],au["sample_rate"],au["channels"])==(target,"24/1","44100",2)
  assert abs(float(au["duration"])-target/FPS)<.08
  run("-i",out,"-f","null","-")
  decoded=np.frombuffer(run("-i",out,"-vn","-f","f32le","-ac","2","-"),"<f4")
  if muted:assert np.max(np.abs(decoded))==0
  info={"path":relative,"sha256":sha(out),"source":source,"source_sha256":sha(src),"source_frames":[a,b],
   "video_frames":target,"duration_seconds":round(target/FPS,6),"width":1280,"height":720,"fps":24,
   "processing":{"video_crf":crf,"seam_blend_frames":blend,"audio":"digital silence" if muted else "preserved prepared audio envelope" if prepared_audio else "highpass40Hz, peak compression, level gain",
    "audio_gain":float(gain),"rms_db":db(np.sqrt(np.mean(decoded.astype(float)**2))),"peak_db":db(np.max(np.abs(decoded)))}}
  reports.append(info);print(json.dumps({"prepared":relative,"frames":target}),flush=True);return info
 def poster(entry,root,reference=False):
  path=stage/entry["path"];base=path.stem
  root=stage/root;(root/"posters").mkdir(parents=True,exist_ok=True)
  first=root/"posters"/(base+"_first.png");last=root/"posters"/(base+"_last.png")
  run("-y","-i",path,"-frames:v","1",first)
  run("-y","-i",path,"-vf",f"select=eq(n\\,{entry['video_frames']-1})","-frames:v","1",last)
  entry.update(poster=str(first.relative_to(root)).replace("\\","/"),poster_sha256=sha(first),
               end_poster=str(last.relative_to(root)).replace("\\","/"),end_poster_sha256=sha(last))
  if reference:
   ref=root/"references"/(base+"_512.png");ref.parent.mkdir(exist_ok=True)
   with Image.open(first) as im:im.convert("RGB").resize((512,288),Image.Resampling.LANCZOS).save(ref)
   entry.update(videotts_reference=str(ref.relative_to(root)).replace("\\","/"),reference_sha256=sha(ref),reference_size=[512,288])
 def library(name,cuts,idle_range,root):
  source=r[name]["source"];blend=r[name]["seam_frames"]
  enter=clip(root+f"/clips/{r['id']}_{name}_enter.mp4",source,[cuts[0],cuts[1]])
  idle_spec=r[name].get("idle",{})
  idle=clip(root+f"/clips/{r['id']}_{name}_idle.mp4",idle_spec.get("source",source),
   idle_spec.get("frames",idle_range),idle_spec.get("seam_frames",blend),crf=idle_spec.get("crf",16))
  leave=clip(root+f"/clips/{r['id']}_{name}_exit.mp4",source,[cuts[-2],cuts[-1]])
  for part,e in [("enter",enter),("idle",idle),("exit",leave)]:
   poster(e,root,reference=part=="idle");e.update(id=f"call.{part}.simple",phase="simple",loop=part=="idle",muted=True)
   e["path"]=str(Path(e["path"]).relative_to(root)).replace("\\","/")
   if part!="idle":e["action"]=part
  common={"catalogue_version":1,"status":"prepared_only","runtime_binding":"pending",
    "notes":["AP-owned visual catalogue; no claim of HASHI /call deployment.","Never put call materials into random pools."]}
  dump(stage/root/"manifest.json",{**common,"purpose":"call_idle_asset_library","phases":{"simple":idle}})
  dump(stage/root/"transitions.json",{**common,"purpose":"call_transition_asset_library","phases":{"simple":{"enter":enter,"exit":leave}}})
  return enter,idle,leave
 scene=clip("scenes/simple.mp4",r["scene"]["source"],r["scene"]["frames"],r["scene"]["seam_frames"],False,r["scene"].get("crf",16))
 run("-y","-i",stage/scene["path"],"-frames:v","1",stage/"scenes/simple.png")
 events=[]
 for ev in r["periodic"]:
  e=clip(f"events/{r['id']}_{ev['id']}.mp4",ev["source"],ev["frames"],muted=False,prepared_audio=ev.get("prepared_audio",False))
  events.append({k:v for k,v in ev.items() if k in ["id","label","label_en","label_ja","weight","cooldown_seconds"]}|
   {"phase":"simple","kind":"periodic","min_interval_seconds":240,"max_interval_seconds":600,
    "interrupts":True,"pauses_base":False,"external":False,
    "clips":[{"id":"main","path":Path(e["path"]).name,"loop":False,"audio_gain":1,"duck_base":True}]})
 v=r["voice"];cuts=v["frames"]
 vi=clip(f"voice/{r['id']}_reply_intro.mp4",v["source"],cuts[:2])
 vl=clip(f"voice/{r['id']}_reply_loop.mp4",v["source"],cuts[1:3],v["seam_frames"])
 vo=clip(f"voice/{r['id']}_reply_outro.mp4",v["source"],cuts[2:])
 full=stage/f"voice/{r['id']}_reply.mp4"
 run("-y","-i",stage/vi["path"],"-i",stage/vl["path"],"-i",stage/vo["path"],
     "-f","lavfi","-i","anullsrc=r=44100:cl=stereo","-filter_complex","[0:v][1:v][2:v]concat=n=3:v=1:a=0[v]",
     "-map","[v]","-map","3:a","-c:v","libx264","-crf","16","-preset","medium","-threads","4",
     "-c:a","aac","-ar",SR,"-ac","2","-frames:v",sum(e["video_frames"] for e in [vi,vl,vo]),"-shortest","-movflags","+faststart",full)
 dump(stage/"voice/voice.json",{"schema":"ap-voice/1.1","default_voice":"hashi_managed",
  "voices":[{"id":"hashi_managed","engine":"reserved","params":{"pitch":1,"rate":1},"lines":{}}],
  "speak":{"simple":{"clip":full.name,"loop_from":vi["video_frames"]/FPS,
   "loop_to":(vi["video_frames"]+vl["video_frames"])/FPS,"max_loop_seconds":600}}})
 c=r["call"];library("call",c["frames"],c["frames"][1:3],"call")
 w=r["away"];enter,idle,leave=library("away",[w["frames"][0],w["frames"][1],w["frames"][1],w["frames"][2]],w["idle_frames"],"call/away")
 feedback_id=r.get("recording_feedback_event","smile")
 assert any(e["id"]==feedback_id for e in events), "Recording feedback must reference a prepared event"
 events.append({"id":"ptt_acknowledge","label":"开始录音 · 微笑回应","label_en":"Recording acknowledgement","label_ja":"録音開始への応答",
  "phase":"simple","kind":"conditional","condition":"device.ptt_started","cooldown_seconds":6,"external":True,
  "interrupts":True,"pauses_base":False,"clips":[{"id":"main","path":f"{r['id']}_{feedback_id}.mp4","loop":False,"audio_gain":1,"duck_base":True}]})
 for part,entry,condition in [("leave",enter,"call.video_incoming"),("return",leave,"call.hold_released")]:
  events.append({"id":"phone_"+part,"label":"离场接电话" if part=="leave" else "接完电话返回",
   "label_en":"Leave for phone call" if part=="leave" else "Return from phone call",
   "label_ja":"電話で離席" if part=="leave" else "電話から戻る",
   "phase":"simple","kind":"conditional","condition":condition,"cooldown_seconds":0,"external":True,
   "interrupts":True,"pauses_base":part=="leave",
   "clips":[{"id":"main","path":"../call/away/"+entry["path"],"loop":False,"audio_gain":0,"duck_base":True,
             **({"end_hold":True,"hold_at":enter["duration_seconds"]-.125,"hold_max_seconds":1800} if part=="leave" else {})}]})
 dump(stage/"events/manifest.json",{"schema_version":"ap-events/1.1","events":events})
 dump(stage/"pack.json",{"schema":"ap-pack/1.1","id":r["id"],"version":r["version"],"ap_version_min":r.get("ap_version_min","1.6.0"),
 "kind":"simple","extends":None,"name":r["name"],"location":location,"description":{"zh":"固定场景简化角色包；含随机事件、触发反馈、语音回复和通话画面。","en":"Standalone fixed-scene companion pack.","ja":"昼夜変化のない独立した固定シーンのキャラクターパック。"},
 "authors":r.get("authors",[]),"license":r.get("license","unspecified"),**({"boot":r["boot"]} if r.get("boot") else {})})
 for item in r.get("references",[]):
  source=item["source"];target=item["output"]
  assert source in sources and Path(target).name==target and Path(target).suffix.lower()==".png"
  d=stage/"reference"/target;d.parent.mkdir(exist_ok=True);shutil.copy2(sources[source],d)
 output_hashes={str(p.relative_to(stage)).replace("\\","/"):sha(p) for p in stage.rglob("*") if p.is_file()}
 receipt={"schema":"ap-simple-preparation/1","recipe_sha256":sha(args.recipe),"builder_sha256":sha(Path(__file__)),"recipe":r,
          "outputs":output_hashes,"media":reports,"applied":False,"subjective_audio_acceptance":False}
 json.dumps(receipt,allow_nan=False)  # validate the audit record before any installation
 if args.apply:
  # Immutable originals stay in place; these paths contain only generated assets.
  for p in stage.rglob("*"):
   if p.is_file():
    target=pack/p.relative_to(stage);target.parent.mkdir(parents=True,exist_ok=True)
    if target.exists() and sha(target)!=sha(p):
     backup=pack/".originals"/sha(target)/target.name;backup.parent.mkdir(parents=True,exist_ok=True)
     if not backup.exists():shutil.copy2(target,backup)
    shutil.copy2(p,target)
  assert all(sha(pack/p)==digest for p,digest in output_hashes.items())
  receipt["applied"]=True
 dump(work/"preparation.json",receipt)
 if args.apply:dump(pack/"preparation.json",receipt)
 print(json.dumps({"prepared_files":len(output_hashes),"applied":args.apply,"workdir":str(work)},ensure_ascii=False))
if __name__=="__main__":main()
