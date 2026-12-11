"""Audit ap-pack/2 image assets. Runtime validation remains authoritative."""
from pathlib import Path, PurePosixPath
import json, math, re
from PIL import Image

MAX_BYTES=96*1024*1024
def validate_frames(pack_dir,pack,line):
 root=Path(pack_dir).resolve()
 def own(rel,extensions):
  value=PurePosixPath(str(rel).replace('\\','/'))
  if not rel or value.is_absolute() or ':' in str(rel) or any(p in ('.','..') for p in value.parts):
   raise ValueError('非法包内路径: '+str(rel))
  p=root/str(value)
  if not p.is_file() or p.resolve()!=p or p.suffix.lower() not in extensions:
   raise ValueError('缺失或不支持的素材: '+str(rel))
  # Junctions and symlinks must not escape the declarative asset tree.
  for item in [p,*p.parents]:
   if item==root.parent: break
   if item.is_symlink() or item.is_junction(): raise ValueError('不允许重解析点: '+str(rel))
  return p
 def read(path):
  if path.stat().st_size>1024*1024: raise ValueError('清单超过1MiB')
  return json.loads(path.read_text(encoding='utf-8-sig'))
 try:
  if pack.get('kind')!='simple' or pack.get('extends'): raise ValueError('image_sequences.v1 仅支持独立 simple')
  capabilities=pack.get('required_capabilities',[])
  if capabilities!=['image_sequences.v1']: raise ValueError('必须声明且仅使用 image_sequences.v1')
  version=tuple(map(int,str(pack.get('ap_version_min','')).split('.')))
  if not (1,9,0)<=version<=(1,9,0,0): raise ValueError('ap_version_min 不在当前支持版本1.9.0范围')
  manifest=own(pack.get('presentation_manifest'),{'.json'})
  decl=read(manifest)
  unknown=set(decl)-{'schema','width','height','anchor','scene','speech','sequences'}
  if unknown or decl.get('schema')!='ap-frames/1': raise ValueError('未知帧清单schema或字段: '+str(unknown))
  width,height=decl.get('width'),decl.get('height')
  if any(type(n)!=int or n<1 or n>4096 for n in [width,height]) or width*height>8388608:
   raise ValueError('尺寸超过4096边长 / 8 megapixels')
  anchor=own(decl.get('anchor'),{'.png'})
  decoded=set()
  def image(path):
   if path in decoded: return
   if path.stat().st_size>32*1024*1024: raise ValueError('PNG超过32MiB')
   with Image.open(path) as im:
    im.load()
    if im.format!='PNG' or im.size!=(width,height) or getattr(im,'n_frames',1)!=1:
     raise ValueError('PNG尺寸或类型不匹配: '+str(path))
   decoded.add(path)
  image(anchor)
  sequences=decl.get('sequences')
  if not isinstance(sequences,dict) or not 1<=len(sequences)<=64: raise ValueError('需要1..64序列')
  accepted={}
  for sid,s in sequences.items():
   try:
    if not isinstance(s,dict) or set(s)-{'playback','frames','transition','audio'}: raise ValueError('未知序列字段')
    playback=s.get('playback','once')
    if playback not in ('once','loop','hold'): raise ValueError('playback必须once/loop/hold')
    frames=s.get('frames',[])
    if not 1<=len(frames)<=128: raise ValueError('需要1..128帧')
    paths=[];holds=[]
    for f in frames:
     if set(f)-{'file','hold_ms'} or type(f.get('hold_ms'))!=int or not 20<=f['hold_ms']<=60000:
      raise ValueError('hold_ms必须为20..60000整数')
     path=own(f.get('file'),{'.png'});image(path);paths.append(path);holds.append(f['hold_ms'])
    if sum(holds)>300000: raise ValueError('序列超过5分钟')
    if len(set(paths+[anchor]))*width*height*4>MAX_BYTES: raise ValueError('序列解码像素超过96MiB')
    t=s.get('transition') or {'type':'cut','duration_ms':0}
    kind=t.get('type','cut');duration=t.get('duration_ms',0)
    if set(t)-{'type','duration_ms'} or type(duration)!=int or kind not in ('cut','crossfade') or (
     kind=='cut' and duration!=0 or kind=='crossfade' and not 1<=duration<=min(200,min(holds)//2)):
     raise ValueError('不合法的cut/crossfade')
    if s.get('audio'):
     audio=s['audio'];gain=audio.get('gain',1)
     if set(audio)-{'file','gain'} or not isinstance(gain,(int,float)) or not math.isfinite(gain) or not 0<=gain<=4:
      raise ValueError('音效gain必须0..4')
     try: own(audio.get('file'),{'.wav','.mp3','.m4a','.ogg'})
     except ValueError as e: line('WARN',f'{sid} 可选音效不可用: {e}')
    accepted[sid]=s
    line('INFO',f'图片序列 {sid}: {playback}, {len(paths)}槽/{len(set(paths))}独立路径, {sum(holds)}ms')
   except (ValueError,TypeError,KeyError,OSError) as e:
    line('FAIL' if sid==decl.get('scene') else 'WARN',f'{sid} 不可用: {e}')
  scene=accepted.get(decl.get('scene'))
  if not scene or scene.get('playback')!='loop' or own(scene['frames'][0]['file'],{'.png'})!=anchor:
   raise ValueError('scene必须引用以自身锚点开头的有效loop')
  if decl.get('speech'):
   speech=accepted.get(decl['speech'])
   if not speech or speech.get('playback')!='loop' or speech.get('audio'): line('WARN','speech不可用，真实语音仍可使用锚点')
  events=read(own('events/manifest.json',{'.json'}))
  if not str(events.get('schema_version','')).startswith('ap-events/1'): raise ValueError('事件清单schema不支持')
  seen=set()
  for e in events.get('events',[]):
   sid=e.get('id','')
   if not re.fullmatch('[a-z0-9_]+',sid) or sid in seen or e.get('phase')!='simple' or e.get('kind','periodic') not in ('periodic','conditional'):
    line('FAIL','事件身份/phase/kind不合法: '+sid);continue
   seen.add(sid)
   if e.get('kind')=='conditional' and not e.get('condition'): line('FAIL','条件事件缺少condition: '+sid)
   if not e.get('clips'): line('FAIL','事件缺少clips: '+sid)
   for c in e.get('clips',[]):
    if c.get('sequence') not in accepted: line('WARN','事件序列不可用: '+sid)
    if c.get('path'): line('FAIL','图片事件请使用sequence，不能使用视频path: '+sid)
  for key,eid in (pack.get('boot') or {}).items():
   e=next((e for e in events.get('events',[]) if e.get('id')==eid),None)
   c=e.get('clips',[]) if e else []
   if key!='greeting_simple' or not e or e.get('kind','periodic')!='periodic' or len(c)!=1 or accepted.get(c[0].get('sequence'),{}).get('playback')!='once':
    line('FAIL','启动问候必须为simple单一有限图片事件: '+str(eid))
  line('INFO',f'原生PNG完整解码: {len(decoded)}张, {width}×{height}; 独立语音无需speak视频')
 except (ValueError,TypeError,KeyError,OSError,AttributeError) as e:
  line('FAIL','图片包: '+str(e))
