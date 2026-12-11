"""Audit an installed simple pack against its preparation receipt and loop seams."""
from pathlib import Path
import argparse,hashlib,json,os,subprocess,io
import numpy as np
from PIL import Image
FF=Path(os.environ.get("AP_FFMPEG",str(Path(os.environ["LOCALAPPDATA"])/
 "Microsoft/WinGet/Packages/Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe/ffmpeg-9.0.2-full_build/bin/ffmpeg.exe")))
def run(*args):return subprocess.check_output([str(FF),"-v","error",*map(str,args)])
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def main():
 ap=argparse.ArgumentParser();ap.add_argument("pack",type=Path);ap.add_argument("--output",type=Path,required=True)
 ap.add_argument("--source-pack",type=Path,help="Original inputs and backups when auditing a staged candidate")
 ap.add_argument("--receipt",type=Path,help="Preparation receipt; defaults to pack/preparation.json");a=ap.parse_args()
 root=a.pack.resolve();sources=(a.source_pack or root).resolve()
 r=json.loads((a.receipt or root/"preparation.json").read_text(encoding="utf-8"));checks=0
 pack_id=r["recipe"]["id"]
 assert json.loads((root/"pack.json").read_text(encoding="utf-8"))["id"]==pack_id;checks+=1
 for rel,digest in r["outputs"].items():
  assert sha(root/rel)==digest,rel;checks+=1
 for item in r["recipe"]["sources"]:
  assert sha(sources/item["path"])==item["sha256"]
  assert sha(sources/".originals"/item["sha256"]/Path(item["path"]).name)==item["sha256"];checks+=2
 media=[]
 for rel in r["outputs"]:
  if not rel.endswith(".mp4"):continue
  p=root/rel;meta=json.loads(subprocess.check_output([str(FF.with_name("ffprobe.exe")),"-v","error","-show_streams","-of","json",str(p)]))
  v=next(s for s in meta["streams"] if s["codec_type"]=="video");au=next(s for s in meta["streams"] if s["codec_type"]=="audio")
  assert (v["codec_name"],v["width"],v["height"],v["r_frame_rate"],au["codec_name"],au["sample_rate"],au["channels"])==("h264",1280,720,"24/1","aac","44100",2)
  assert abs(float(au["duration"])-float(v["duration"]))<.08
  pcm=np.frombuffer(run("-i",p,"-vn","-ac","2","-f","f32le","-"),"<f4")
  muted=rel.startswith(("voice/","call/"))
  if muted:assert len(pcm) and np.max(np.abs(pcm))==0,rel
  run("-i",p,"-f","null","-");checks+=3
  media.append({"path":rel,"frames":int(v["nb_frames"]),"duration":float(v["duration"]),"muted":muted})
 loops=[]
 for rel in ["scenes/simple.mp4",f"voice/{pack_id}_reply_loop.mp4",f"call/clips/{pack_id}_call_idle.mp4",f"call/away/clips/{pack_id}_away_idle.mp4"]:
  p=root/rel
  frames=np.frombuffer(run("-i",p,"-vf","scale=320:180","-pix_fmt","rgb24","-f","rawvideo","-"),np.uint8).reshape(-1,180,320,3).astype(float)
  adjacent=np.mean(np.abs(np.diff(frames,axis=0)),axis=(1,2,3))
  seam=float(np.mean(np.abs(frames[0]-frames[-1])))
  ratio=seam/max(float(np.percentile(adjacent,95)),1e-9)
  assert ratio<1.6,(rel,ratio)
  run("-stream_loop","1","-i",p,"-f","null","-")
  loops.append({"path":rel,"frames":len(frames),"seam_mae":seam,"seam_over_motion_p95":ratio});checks+=2
 for sub in ["call","call/away"]:
  base=root/sub;e=json.loads((base/"manifest.json").read_text())["phases"]["simple"]
  with Image.open(base/e["poster"]) as im:
   target=np.array(im.convert("RGB").resize((512,288),Image.Resampling.LANCZOS))
  with Image.open(base/e["videotts_reference"]) as im:assert np.array_equal(target,np.array(im.convert("RGB")))
  checks+=1
 result={"passed":True,"assertions":checks,"source_and_backup_hashes":True,"output_hashes":True,
         "media":media,"loops":loops,"subjective_audio_acceptance":False}
 a.output.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf-8")
 print(json.dumps({"passed":True,"assertions":checks,"media":len(media),"loops":loops},ensure_ascii=False))
if __name__=="__main__":main()
