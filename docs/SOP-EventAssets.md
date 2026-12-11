# HASHI 桌伴（HAP）· 事件素材检查与处理 SOP

> 产品名称与三语术语以[品牌规范 v1.1](BRANDING.md)为准。HAP 是 HASHI 生态中的独立运行程序；代码、API 和文件中的 AgentPresence / AP 兼容标识保留。

> 适用范围：`agent-presence` 项目新增事件视频素材（周期小动作 / 条件触发片段）。
> 目的：把 2026-10 两轮「键盘声 / 音量突变」排查的结论固化为标准流程，新素材照表执行，不再凭感觉调。
> 版本：v1.1 · 与 `manifest.json` schema `ap-events/1.0` 对齐（事件表已迁入 `packs/<pack>/events/`）。
> 制作完整角色包见 [`PACK-AUTHORING.md`](PACK-AUTHORING.md)；一键校验用 `python scripts/validate_pack.py <包目录>`。

**图片事件使用另一条素材流程**：HAP 1.9.0 的 `media_mode: image_sequence` 直接加载 PNG、`hold_ms` 与可选独立声音，事件 clip 用 `sequence` 引用，不按本文要求补 MP4/AAC 视频音轨。图片盘点、遮罩/呼吸处理、时序、事件登记及部署回退见[图片包制作、配置与部署指南](SOP-ImageSequencePacks.md)。下文的视频分辨率、固定帧率、抽帧和重封装要求只针对视频素材；声音仍需检查接缝、突变、削波及实际听感。

---

## 0. 一句话总流程

```
素材检查（抽帧 + 响度 + 键盘瞬态）→ 重命名入库 → 登记 manifest → 跑清洗脚本 → 真机验证 → 发布部署
```

任何一步不过关，素材**不能**进入 DC 系统。

---

## 1. 素材接收门槛（硬性规格）

| 项目 | 标准 | 说明 |
|---|---|---|
| 存放位置 | `assets\hashiko\events\` | 所有事件片段都在这里，manifest 相对此目录解析路径 |
| 命名规范 | `hashiko_event_<动作英文小写>.mp4` | 例：`hashiko_event_drink_water.mp4`；**必须无空格 ASCII**（含空格文件名经 WebView2 虚拟主机映射后 URL 变 `%20`，事件 100% 打不开，见 §8.7）；一眼可辨、按动作可排序 |
| 视频规格 | 1280×720 · 24fps · 约 15s | 现有 12 段事件均为 15.07s；新素材尽量一致，避免上台时跳帧感 |
| 昼夜属性 | 必须能判定 `phase = day` 或 `night` | 缺失/非法的事件**加载时直接拒绝**（背景串色是硬伤） |
| 音频轨道 | 必须有音轨（AAC） | 无音轨素材先补齐再进流程 |

**判定 phase 的唯一标准**：素材的画面背景。日间场景 → `day`；夜间场景 → `night`。日落过渡期间不调度任何事件。

---

## 2. 素材检查（第一步：看 + 听，全用 ffmpeg）

### 2.1 抽帧视觉检查

```powershell
$ff = "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe\ffmpeg-9.0.2-full_build\bin\ffmpeg.exe"
& $ff -hide_banner -i "<素材路径>" -vf "select='eq(n\,72)+eq(n\,132)+eq(n\,168)+eq(n\,216)',scale=640:-1,tile=2x2" -frames:v 1 contact_sheet.jpg
# 时间点按 24fps 换算：t=3.0/5.5/7.0/9.0s → 帧 72/132/168/216
```

检查点：
- [ ] 动作内容确认（喝水 / 微笑 / 写字……）→ 决定英文文件名
- [ ] 动作区间首尾是否自然衔接待机（现有素材都是完整 15s 含自然起止，不裁剪）
- [ ] 画面背景与 phase 判断一致（白天/夜间）

### 2.2 响度测量

```powershell
& $ff -hide_banner -nostats -i "<素材路径>" -af volumedetect -f null NUL 2>&1 | Select-String "mean_volume"
```

- 基准：`mean ≈ -41 dB`（基础场景母带标准，见 §3.1）
- 偏离大不代表素材错，`audio_gain` 会补平，但**均值接近静音（<-55 dB）的素材要特别处理**（§3.3）

### 2.3 键盘瞬态检查（必查！）

键盘点击 = 6.7–13.3ms 的短促宽带瞬态（1.2kHz 高通包络上的尖峰）。判定归属：

| 素材类型 | 键盘声 | 规则 |
|---|---|---|
| 基础场景（day / night / transition） | **该有** | 她在桌前工作，打字声是房间基准声，保留 |
| 事件素材 · 画面无打字动作 | **不该有** | 一律手术式清除（§3.2） |
| 事件素材 · 画面本身是打字 | 例外 | 先停下讨论归属，不要默认处理 |

> 历史教训：12 段事件素材生成时把房间键盘声录进了音轨（每段 20–59 次瞬态）。
> 这是**素材问题，不是代码问题**——但「让用户听见」是流程责任。因此新素材必须查这一项。

---

## 3. 音频标准（编程处理方法）

### 3.1 响度基准：键盘声

- 基础场景（`assets\hashiko\normalized\day.mp4` 等）由 `scripts\normalize_audio.ps1` 母带处理：打字声均值 = **-41 dB**，峰值上限 -10 dB。
- **所有事件按此基准对齐**：`audio_gain` 把清洗后的片段补到 -41 dB 均值。
- 播放增益封顶 **+12 dB（4.0 倍）**，播放器内有安全限幅器。

### 3.2 去键盘点击（手术式，不整体降噪）

`scripts\clean_event_audio.py` 的做法：
1. 定位点击：<45ms 宽带瞬态、高于 1.2kHz 高通包络中位数 6 倍
2. 用**同片段**的安静房间底噪填补每个点击窗口（短交叉淡化）：整个供体窗口必须避开点击与受保护动作声，且能量不超过安静候选的门限；不能把“未检出点击”直接当作“底噪”
3. 原片自动备份到 `assets\hashiko\events\.originals\`（已存在不覆盖，幂等）
4. 按 -41 dB 基准重算 `audio_gain`（限幅 [0.1, 4.0]）
5. 全部事件 `duck_base = true`

### 3.3 近无声素材（均值低于 -55 dB 一类）

脚本内置特例表（`hashiko_event_smile_at_viewer`、`hashiko_event_neck_stretch`）：自己的音轨几乎无内容时，**换上「去点击后的白天房间底噪」**，保持氛围连续；不强拉增益（放大底噪没有意义）。
**新出现近无声素材时**：把它加进 `clean_event_audio.py` 的特例表，再跑脚本。

### 3.4 封装硬要求（WebView2 兼容，踩过坑）

- 输出必须 **AAC、160k、44.1kHz、立体声**（`-af pan=stereo|c0=c0|c1=c0`）
- 必须**两遍封装**：第一遍 wav→mp4，第二遍从 mp4 自身再封装一次。
  单遍输出的 AAC priming/edit 元数据会让本机 WebView2 报 `no supported source`。**不要简化成一遍。**
- 视频流 `-c:v copy`，绝不重编码画面。

### 3.5 压背景（duck）

事件上台时，基础场景音频（含打字声）150ms 淡出，事件结束淡回。
**只有她在基础场景里真的打字时，用户才听得到键盘声。** `duck_base=true` 是所有事件的默认值，无例外。

**end_hold（定格离席）**：需要「离开后画面停在最后一帧」的事件（如接听视频电话）加 `end_hold=true`。
- 定格的画面 = **视频自身最后一帧**（播放器在 `ended` 时已经停在该帧，引擎只暂停，不 seek）。选素材时请确认**末帧就是想要的定格画面**（如空椅子）。
- 末帧不满意（例如还有收尾动作）时用 `hold_at`（秒）指定定格时刻，或重新裁剪素材；**不要**依赖播放器去 seek 到末尾。
- 解除定格：API `POST /v1/events/hold/release` / 对讲机红色挂断键 / 托盘「📞 结束接听」；`hold_max_seconds`（默认 1800）为安全网，超时自动释放。
- 定格期间背景音完全让位，随机事件与设备触发不打扰（她不在）。
- **回来片段（可选但推荐）**：另准备一段「打完电话回来」素材（她进门走回座位坐下；开头最好空椅/门厅，与定格帧衔接；结尾落在座位，与基础循环衔接），按同一套标准处理（去键盘瞬态 → 响度对齐 -41 dB → 两遍封装），登记为独立的 `kind=conditional`、`condition=call.hold_released`、`phase` 与离席事件一致的事件。解除定格时引擎自动接播，无需代码改动。

---

## 4. 处理工具链

| 工具 | 命令 | 用途 |
|---|---|---|
| 清洗+对齐（主流程） | `C:\Python314\python.exe scripts\clean_event_audio.py` | 备份 → 去点击 → 响度对齐 → 自动回填 manifest 的 `audio_gain` / `duck_base` |
| 响度快测 | `powershell -File scripts\measure_event_audio.ps1` | **已废弃**（文件头标注 SUPERSEDED），仅作参考，勿再用其结果 |
| 基础场景母带 | `powershell -File scripts\normalize_audio.ps1` | 新基础场景（day/night/transition）入库时用，输出到 `assets\hashiko\normalized\` |

环境依赖（均已验证可用）：
- Python 3.14：`C:\Python314\python.exe`（numpy 2.4.2 / scipy 1.17.0）
- ffmpeg：winget Gyan 构建（脚本自动定位 9.0.2 / 8.0.0 两个版本路径）

> 注意：`clean_event_audio.py` 会重写 manifest 顶部的 `notes` 数组。**不要手改 notes**，会被覆盖。

---

## 5. manifest 登记标准（`hashiko-events/1.3`）

新事件在 `assets\hashiko\events\manifest.json` 的 `events` 数组中登记。**先加条目（audio_gain 填占位 1.0），再跑清洗脚本自动回填增益**。

必填字段：

| 字段 | 说明 |
|---|---|
| `id` | 唯一 snake_case 标识 |
| `label` / `label_en` / `label_ja` | 三语标签，预览菜单按当前语言显示 |
| `phase` | `"day"` 或 `"night"`，**缺失/非法即拒绝加载** |
| `kind` | `periodic`（周期随机）或 `conditional`（条件触发） |
| `clips[]` | 每个片段：`id`、`path`（相对 manifest 目录）、`loop=false`、`audio_gain`、`duck_base=true`、`end_hold`（可选） |

periodic 附加字段：`min_interval_seconds` / `max_interval_seconds`（抽事件间隔窗）、`cooldown_seconds`（同事件冷却）、`weight`（抽中权重）。
conditional 附加字段：`condition`（现有条件 id：`device.ptt_started`、`device.text_submitted`），并**按 phase 各配一条**（日/夜各一个片段）。
其余字段照抄现有条目：`interrupts=true`、`pauses_base=false`。

---

## 6. 真机验证（缺一不可）

```powershell
dist\Hashiko.exe --selfcheck    # 事件自检：条目合法、phase 有效、片段文件存在
```

1. [ ] `--selfcheck` 全过
2. [ ] 托盘 → 预览 → 事件片段（☀/🌙 标记正确）→ 逐个点播
3. [ ] **试听验收三项**：音量不突变（和背景一个基准）· 无键盘声 · 背景音让位干净
4. [ ] 昼夜归属抽查：白天不会出现夜间事件，反之亦然
5. [ ] 有条件触发的新事件：按对讲机 / 发文字实测触发

诊断参数（开发调试用）：`--event <id>`（指定播放）、`--event-delay <秒>`、`--audio-probe <秒[,秒…]>`（增益探针）、`--capture`（抓屏）。诊断参数**不会写脏持久设置**。

---

## 7. 部署与收尾

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1   # 发布到 dist\Hashiko.exe
```

- 桌面快捷方式按安装语言固定为「HASHI 桌伴 / HASHI Agent Presence / ハシトモ」；双击保留打开或重启行为。
- git 提交到 `feat/dc-companion-shell`，工作区保持干净
- 汇报时说明：哪些素材入库、phase 归属、manifest 变化、验证证据

---

## 8. 已知陷阱（血泪史，勿重蹈）

1. **WPF MediaElement 在 125% 副屏上每开新视频先黑 ~10s**（冻 7s + 黑 3s）。渲染层已换 WebView2/Chromium。**任何情况下不要退回 MediaElement。**
2. **本机 WebView2 媒体栈有周期性「坏窗口」**：几分钟内新剪辑打开失败后自愈。已内置 3 次退避重试（0.6/2/5s）+ 剪辑 URL 时间戳防缓存。若事件持续打不开：清除 WebView2 媒体缓存，仍不行则注销/重启一次重置媒体栈。
3. **单遍封装打不开**：见 §3.4，必须两遍封装。
4. **整段均值对齐会错误放大稀疏音频**：别用「片段整体平均」算增益；对齐目标是键盘声基准 -41 dB。
5. **事件素材自带键盘声是常态**：生成素材时房间环境音混入。每次入库必查（§2.3），别等用户听出来。
6. **phase 混播毁背景**：白天动作出现在夜景上（或反之）是不可接受的，phase 规则是硬性门槛不是建议。
7. **文件名空格 → 事件集体 media error**：带空格文件名在 WebView2 虚拟主机映射（`ui.local` + 缓存 query）下 URL 被编码成 `%20`，文件打不开，所有事件 100% 失败且重试无用（2026-10-20 真机实锤：2 小时 11 次触发全败；同一文件改名无空格后立即播放成功）。**事件文件名一律无空格 ASCII**；基础场景 `day.mp4` 等无空格，所以此前只有事件踩雷。
8. **manifest.json 被按 ANSI 重写 → 事件名乱码**：用 PowerShell 5.1 的 `Get-Content` / `Out-File`（或任何按 cp1252 读写的工具）改写 manifest，会把 UTF-8 的中日文标签变成 `å¾®ç¬‘` 并顺手加上 BOM。症状极有辨识度：**只有事件名乱码，其它菜单文字正常**。修复用 `python scripts/fix_manifest_encoding.py`（先 `--check` 试算）；程序运行时也会自动兜底修复并记 `double-encoded` WARN 日志。**manifest 只允许用显式 UTF-8 的工具修改**（`clean_event_audio.py` 已经是）。

---

## 8.5 语音回复片段（speak clips，v1.2 起）

语音回复片段与事件片段**不同**，处理与登记规则如下：

- **用途**：`POST /v1/voice/speak` 的视觉（拾起手机 → 说话循环 → 放下手机），真实语音由调用方提供。
- **入库位置**：`packs/<id>/voice/clips/hashiko_speak_<day|night>.mp4`（无空格 ASCII）。
- **音轨处理**：片段音轨播放时会被**静音**，因此直接用**静音音轨**（`anullsrc` + `-shortest` 截齐视频长度）替换原音轨，再做**两遍封装**（AAC 160k / 44.1kHz / 立体声，与事件相同）。不做响度对齐（无意义，声音来自外部语音）。
- **循环点**：`voice.json`（ap-voice/1.1）的 `speak.<phase>` 声明 `loop_from / loop_to`。选点要求：两帧在「手持手机、嘴被手机挡住」的静止段内，且首尾帧相似（PSNR > 30 dB，脚本 `scripts/prepare_voice_clips.py` 会自动校验）；循环段越长越省循环次数。
- **素材规格**：与事件相同（1280×720 / 24fps，时长按内容，约 15s）。
- **原片备份**：`packs/<id>/voice/.originals/`（已被 git 忽略）。

## 9. 快速检查表（新素材入库）

- [ ] 文件名规范：事件用 `hashiko_event_<动作>.mp4`（无空格 ASCII），入 `packs\hashiko\events\`；语音回复用 `hashiko_speak_<day|night>.mp4`，入 `packs\hashiko\voice\clips\`
- [ ] 抽帧确认动作与动作区间，判定 phase（day / night）
- [ ] volumedetect 响度记录在案
- [ ] 键盘瞬态检查：无打字画面 → 必须去点击；有打字画面 → 停下讨论
- [ ] manifest 先登记条目（三语 label、phase、kind、间隔/冷却/权重 或 condition）
- [ ] manifest 编码自检：`python scripts/fix_manifest_encoding.py --check` 输出 `clean`
- [ ] 先跑 `clean_event_audio.py` 做只读复核；确认后跑 `clean_event_audio.py --apply`（备份进 `.originals`、gain/duck 自动回填）
- [ ] `--selfcheck` 通过
- [ ] 预览逐个试听：音量一致、无键盘声、背景让位
- [ ] `build.ps1` 发布 → 双击桌面快捷方式重启 → 提交 git
