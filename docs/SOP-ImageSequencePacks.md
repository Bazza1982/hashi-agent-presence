# 图片驱动角色包：制作、配置与部署（Frame Pack v1）

适用版本：HAP **1.9.0**，以及继续支持能力 `image_sequences.v1` 的后续版本。本文的功能边界以 1.9.0 为准。协议为 `ap-pack/2` + `ap-frames/1`。

图片驱动角色包使用 **PNG 姿态图片、逐帧停留时间和可选的独立声音**。画面只需要图片，不必先生成完整视频，也不必转换成 MP4 或 APNG。待机、眨眼、呼吸、随机动作、问候和电话聆听都可以由图片组合表达。

它适合低成本试验和逐步补充素材，效果接近定格动画。连续动作、身体运动和细腻表情的自然程度通常不如完整视频角色包。只有母图和眨眼图时，开启本模式不会自动产生呼吸、挥手或随机动作；这些表现仍需要对应姿态、时序和事件配置。

## 1. 选择模式，确认支持范围

| 项目 | 图片驱动角色包 | 视频驱动角色包 |
|---|---|---|
| 视觉素材 | 同一画布上的 PNG 姿态，按毫秒配置停留 | 连续视频及对应静图 |
| 制作与修改 | 先做少量姿态，单独替换图片或调整节奏 | 制作、分切和编码完整片段 |
| 适合的表现 | 定格风格、轻微呼吸、眨眼、视线及分步动作 | 连续身体动作、顺畅转场和细腻表演 |
| 动作局限 | 姿态间可能跳变；溶解可能出现双眼、双手重影 | 连续性通常更好，制作成本也更高 |
| 声音 | 可完全静音，也可另配环境声或动作声 | 按原视频素材与音频规范制作 |
| 资源成本 | 与 PNG 分辨率和独立图片数量有关 | 与编码、分辨率、码率及播放方式有关 |

不要把图片模式描述成必然更小、更省内存或更省电；高分辨率 PNG 的解码成本仍需计算。

三个配置维度彼此独立：

| 维度 | 字段或入口 | 含义 |
|---|---|---|
| 场景组织 | `kind: full / simple / extension` | 昼夜场景、固定场景或事件扩展 |
| 媒体方式 | `media_mode: video / image_sequence` | 视频播放或原生 PNG 序列 |
| 显示形态 | Fullscreen / Half / Pet，`form=full/half/pet` | 全屏、半屏或小窗 |

**图片 v1 只支持独立的 `kind: simple` 固定场景**，不支持图片昼夜包、图片扩展包或继承其他角色。来源 ZIP 名称中的“Full”可能只表示素材齐全，不能据此设置 `kind: full`。图片包可以使用全屏显示，这不改变其 simple 类型。

当前能力：

- 待机循环、有限图片动作、末帧保持、随机事件和启动问候。
- 与真实录音、文字提交对应的条件反馈。
- 可见画面下播放真实回复音频；可选图片表情随音频期间循环。
- 通过既有 `ap-phone/1` 生命周期保持电话姿态并在挂断后返回，前提是包提供对应图组。
- **尚不支持图片视频通话 `/call` 协议或图片专用通话预览适配**。现有 `ap-call-video/1` 仍要求 H.264/AAC；能力 `call_video_images=false`。近景 PNG 不能直接作为该协议的视频。

旧视频包缺省为 `media_mode: video`，继续沿用 `ap-pack/1`。不需要为了新增图片包转换既有视频包。

## 2. 从素材到可运行包

### 2.1 接收与盘点

先把制作原稿、检查记录和运行输出分开。建议在原稿目录或工程 `tmp` 内保留来源 ZIP、人物卡、母图、源 PNG、音频和说明；正式角色包只装需要交付的声明与素材。

1. 记录原始文件名、相对路径、SHA256、尺寸和来源；有附带校验清单时逐项核对。解压前检查路径，避免嵌套根目录、重名覆盖或逃逸目标目录。
2. 完整解码每张 PNG，检查尺寸、透明通道和是否为单帧图片。文件扩展名正确或能看到缩略图不等于完整解码通过。
3. 制作带文件名的联系表，逐张确认实际姿态；文件名、动作规划和人物卡都不能代替已交付的动作图片。
4. 列出“已有素材 / 已接入 / 待制作”。例如有电话近景并不等于已实现图片视频通话。
5. 保留原文件不动，把调整后的图片写到新目录。来源 HTML 预览只作参考，不作为运行入口；来源自定义 JSON 必须转换成下述正式协议。

交接时至少提供：一张中性母图、若干同场景姿态图、每个动作的图片顺序与停留毫秒数、结束姿态、动作用途，以及可选声音的来源和音量说明。只有图片、没有时序时，应先制作短原型确认节奏，再批量接入。

### 2.2 制作视觉素材

所有运行 PNG 使用同一画布尺寸、机位、人物比例、光照和背景。母图是本角色的 `anchor`：待机起点、动作衔接参考以及失败兜底，不是其他角色的默认图。

| 用途 | 建议准备的姿态 | 时序与衔接 |
|---|---|---|
| 待机 | 中性母图、吸气、呼气，可附半闭眼与闭眼 | 小幅变化形成一轮呼吸；眨眼插在自然停顿处 |
| 视线小动作 | 看下方、看上方或看窗外 | 母图进入，短暂停留，再回母图 |
| 喝水、阅读、伸展等 | 动作进入、关键姿态、动作结束 | 手、杯子、书及背景保持空间连续 |
| 问候 | 抬手或挥手姿态及返回 | 有限动作，结束回待机 |
| 回复表情（可选） | 同机位的聆听或说话表情 | 真实音频控制结束，不代表音素口型同步 |
| 电话（可选） | 接起、聆听保持、放下或返回 | 保持到真实挂断；返回起点与保持末帧一致 |

节奏从视觉小样调整，不要求凑足十张。**逻辑槽位数不等于独立 PNG 数量**：同一母图可以反复引用同一路径，返回姿态也可以复用。不要为每个槽复制一份相同 PNG，否则会增加独立解码路径。

可作为试验起点的节奏：一轮呼吸约 4–6 秒，眨眼合计约 80–240 毫秒，视线停留约 0.5–2 秒。它们是制作建议，不是协议要求；不要让所有动作机械地同周期发生。

素材处理可选择：

- **直接使用姿态图**：优先保留通过检查的原 PNG，主要调整顺序和停留时间。
- **局部合成**：把候选图中需要的眼睛、脸部或姿态区域通过遮罩合成到母图，减少无关背景、肤色和纹理漂动。遮罩要覆盖旧位置和新位置，避免残留第二只手或第二个杯子。
- **局部二维变形**：可给肩胸制作少量呼吸姿态，保持镜头与背景稳定。全图缩放会变成镜头推拉；二维变形也不能凭空制作可信的挥手、翻书或转身。
- **补充新姿态**：大幅动作需要单独制作对应图片，再检查人物身份、四肢、道具、遮挡和新露出背景。生成候选图之后仍要进行这些检查。

需要柔和过渡时，可离线制作少量中间 PNG，或使用协议允许的短 crossfade。普通像素混合不会补出真实运动，容易造成双轮廓；默认直接切换更适合定格风格。不要只凭格式校验通过就认定视觉自然。

### 2.3 分阶段接入

先做可循环的 P0，再扩充行为，避免一开始就把全部规划注册成可用动作：

1. **P0**：母图与眨眼或呼吸小样，检查待机循环和原生显示。
2. **P1**：调整呼吸、视线与停顿，确认背景稳定，再加入少量随机小动作。
3. **P2**：补齐大幅动作与启动问候，每组单独验证进入、完成和待机恢复。
4. **P3**：增加回复表情、真实输入反馈和电话保持。视频通话图片机位目前只能作为后续素材保存。

## 3. 最小可加载配置

以下示例使用 **自制的三张同尺寸 PNG**：母图、吸气、闭眼。将文件和 JSON 放到同一候选包目录即可校验，不依赖 Kai 或 Ellie 的人物素材。示例仅演示定格呼吸和眨眼，不含随机动作。

```text
.\tmp\frame-demo\
  pack.json
  manifests\frame-sequences.json
  events\manifest.json
  frames\master.png
  frames\inhale.png
  frames\closed.png
```

### 3.1 包身份：pack.json

JSON 使用 UTF-8（不带 BOM），不写注释或尾随逗号。以下三个完整文件与示例中的三张 PNG 一起构成最小包；后续扩展片段需合并到指定对象，不能直接覆盖整份清单。

```json
{
  "schema": "ap-pack/2",
  "id": "frame-demo",
  "version": "1.0.0",
  "ap_version_min": "1.9.0",
  "kind": "simple",
  "media_mode": "image_sequence",
  "required_capabilities": ["image_sequences.v1"],
  "presentation_manifest": "manifests/frame-sequences.json",
  "name": {"zh": "图片示例", "en": "Frame Demo", "ja": "フレームサンプル"},
  "location": "PLANET_EARTH"
}
```

包 id 使用 `[a-z0-9][a-z0-9-]{1,63}`：2–64 个小写字母、数字或连字符，首位不能为连字符。包 id 不使用下划线或点；事件 id 可使用下划线。名称按 zh / en / ja 分别填写；地点是稳定标识，不是需要翻译的界面文案。

只改 `media_mode` 而保留 `ap-pack/1` 不合法。旧程序会拒绝新主版本；最低版本及能力声明不能省略，也不能填写高于实际运行程序的最低版本来绕过检查。

### 3.2 图片时序：manifests\frame-sequences.json

```json
{
  "schema": "ap-frames/1",
  "width": 1672,
  "height": 941,
  "anchor": "frames/master.png",
  "scene": "idle",
  "sequences": {
    "idle": {
      "playback": "loop",
      "transition": {"type": "cut", "duration_ms": 0},
      "frames": [
        {"file": "frames/master.png", "hold_ms": 1600},
        {"file": "frames/inhale.png", "hold_ms": 1800},
        {"file": "frames/master.png", "hold_ms": 1400},
        {"file": "frames/closed.png", "hold_ms": 100},
        {"file": "frames/master.png", "hold_ms": 800}
      ]
    }
  }
}
```

一轮为 **5700 ms，5 个槽位、3 个独立 PNG**。把 width / height 改成自己全部图片的实际尺寸。原图高度 941 合法，不必为了图片播放补成偶数。图片以 contain 方式适配三种显示形态，不必裁剪或拉伸原稿。

帧清单和其中的图片、声音路径均相对 **角色包根目录**，不是相对 `manifests` 目录；JSON 中建议使用正斜线。只允许包内相对文件，不能使用盘符、远程 URL、`..`、符号链接或目录联接。视频事件旧字段 `path` 的相对目录规则不同，不能套到图片上。

### 3.3 事件清单：events\manifest.json

即使没有事件，也必须放置这份空清单：

```json
{
  "schema_version": "ap-events/1.0",
  "events": []
}
```

图片包不需要 `scenes\simple.mp4`、视频兜底三件套或伪装成视频的图片。

## 4. 帧序列字段与资源限制

| 项目 | 正式规则 |
|---|---|
| 帧清单根字段 | `schema / width / height / anchor / scene / speech / sequences`；speech 可选 |
| 序列字段 | `playback / frames / transition / audio`；默认 playback=once、transition=cut |
| 单帧字段 | `file / hold_ms`；hold_ms 为 20–60000 的整数 |
| 数量与时长 | 每包 1–64 个序列，序列 id 非空且不超过 64 字符；每序列 1–128 个槽位，槽位时间合计不超过 300000 ms |
| 画布 | 每边 1–4096 像素，像素总数不超过 8,388,608；所有 PNG 与声明尺寸完全一致 |
| 文件 | 单帧 PNG，不使用 APNG；每张最多 32 MiB；帧清单最多 1 MiB |
| 直接切换 | `{"type":"cut","duration_ms":0}` |
| 短溶解 | `{"type":"crossfade","duration_ms":40}`；1–200 ms，且不大于该序列**每个槽位** hold_ms 的一半 |
| 预解码 | 当前动作的 PNG 先全部加载；单张加载上限 8 秒 |
| 解码预算 | 每序列含 anchor、以及运行时活动轨道共享缓存均受 96 MiB RGBA 像素预算约束 |

`scene` 必须指向有效 loop，且第一张就是自己的 anchor。建议待机尾部和普通动作末尾也回到 anchor；电话返回则应先接住电话保持姿态，再回 anchor。

- `once`：播放一轮，完成后交回待机或当前拥有者。
- `loop`：循环，用于待机和可选 speech。
- `hold`：先走完有限图片序列，再保持最后一张，等待真实释放或既有看门狗。300000 ms 上限限制图片进入段，不把真实通话保持时间计入其中。

序列 id 建议使用简短的英文小写及下划线，与事件引用逐字一致。

图片播放按单调时间定位，不使用固定 fps，也没有自动补帧、骨骼或逐帧 easing 字段。transition 属于整个序列；含 60 ms 眨眼槽的序列，crossfade 最长只能是 30 ms。帧协议严格检查字段，不能把来源配方里的自定义字段直接塞进去。

内存估算使用活动轨道中不同图片路径的并集：

```text
解码字节数 ≈ width × height × 4 × 同时需要的独立图片数
1672 × 941 × 4 × 12 = 75,520,896 bytes，约 72.0 MiB
```

不能只看一个动作单独通过 96 MiB：场景、动作和语音可能同时持有图片，组合后的并集也必须留在预算内。重复引用同一路径能共享缓存；把相同图片另存十个文件不能获得这种路径复用。该预算不包含 WebView、GPU 或进程其他内存。

必需 anchor 或 scene 无效会使包不可用。可选序列无效会被移出可用集合并报告警告；可选声音失败不应锁住图片播放。发布者仍需处理警告，不能把“包可加载”当成“所有声明的动作都可用”。

## 5. 随机动作、启动问候和输入反馈

### 5.1 先定义图组，再注册事件

准备一张通过检查的挥手姿态 `frames\greet.png`，在现有帧清单的 `sequences` 对象中增加以下成员；不要覆盖原 idle：

```json
{
  "greet": {
    "playback": "once",
    "frames": [
      {"file": "frames/master.png", "hold_ms": 350},
      {"file": "frames/greet.png", "hold_ms": 1300},
      {"file": "frames/master.png", "hold_ms": 350}
    ]
  }
}
```

再把空事件清单替换为：

```json
{
  "schema_version": "ap-events/1.0",
  "events": [
    {
      "id": "greet",
      "label": "挥手问候",
      "label_en": "Greeting",
      "label_ja": "ごあいさつ",
      "phase": "simple",
      "kind": "periodic",
      "weight": 1,
      "cooldown_seconds": 300,
      "min_interval_seconds": 300,
      "clips": [{"id": "main", "sequence": "greet", "duck_base": false}]
    }
  ]
}
```

事件 clip 的 `sequence` 必须引用已定义且有效的序列 id，不写视频 `path`。普通随机动作使用 once，开始和结束与待机衔接。喝水、阅读、伸展等依次增加自己的图组和事件；只放图片不登记事件，不会被自动随机播放。

### 5.2 频率与冷却不是同一件事

图片和视频共用原调度器：每 60 秒提供一次机会，按全局概率抽取，再按权重在可用 periodic 事件中选择。忙碌、冷却等条件会继续限制播放；conditional 不进随机池。不要为图片包另开“每隔几秒强制动作”的计时器。

**显式填写 `min_interval_seconds`。** 当前同一事件两次触发的有效冷却为：

```text
max(0, cooldown_seconds, min_interval_seconds)
```

min_interval_seconds 缺省为 **600 秒**。只填 cooldown_seconds=180，不代表事件能在 180 秒后再次进入可选池；可把两者设为相同的目标值，或明确把 min_interval_seconds 设为 0。max_interval_seconds 不能理解成当前全局机会调度下必定发生动作的期限。全局高频 30% 也不保证每分钟都会播放。

### 5.3 启动问候

在 pack.json 中合并以下字段：

```json
{"boot": {"greeting_simple": "greet"}}
```

这里引用的是**事件 id**。目标必须是同阶段、单 clip、有限 once 的 periodic 事件，不能引用 loop 或 hold。启动或切换角色后的入场先播放一次，普通换场景不重复。没有问候素材就省略 boot；隐藏启动会消费并跳过问候，不在再次显示时补播。

### 5.4 输入反馈

先在 sequences 内定义有限 `text_feedback` 图组，再向 events 数组追加下面的事件对象：

```json
{
  "id": "text_feedback",
  "label": "文字提交反馈",
  "label_en": "Text submission",
  "label_ja": "テキスト送信",
  "phase": "simple",
  "kind": "conditional",
  "condition": "device.text_submitted",
  "interrupts": false,
  "external": false,
  "cooldown_seconds": 2,
  "min_interval_seconds": 2,
  "clips": [{"id": "main", "sequence": "text_feedback", "duck_base": false}]
}
```

录音反馈对应 `device.ptt_started`，使用自己定义的 ptt_feedback 图组与事件 id。用户提交文字不等于收到外部消息；来源文档里的 PLACEHOLDER 条件不会自动变成真实入口。external=false 表示不开放这个事件给通用外部触发，原生输入入口仍按现有逻辑处理。

## 6. 声音、语音与电话

### 6.1 环境声和动作声可选

把以下字段合并进需要声音的序列，例如 idle：

```json
{"audio": {"file": "audio/room.wav", "gain": 0.15}}
```

支持包内 WAV / MP3 / M4A / OGG，单文件最多 32 MiB，gain 是 0–4 的有限数。没有声音时省略 audio，允许整个包保持静音，不必加一条“静音视频音轨”。

环境声独立循环，不随换图片或完成一轮待机重启；事件音效随动作拥有者结束。使用有来源的动作声或低声室内底噪，检查接缝、峰值、削波、突变及实际听感。RMS 数值通过不等于物理扬声器试听通过。

总音量、限幅、输出设备及真实语音/录音的环境声压低规则沿用 HAP 音频链。无动作声的图片事件可像上例设置 `duck_base: false`，避免无意义地切断底噪；不要为角色包建立第二套系统音量设置。隐藏画面不等于静音。

### 6.2 回复语音与可选 speech

可见图片模式下，`POST /v1/voice/speak` **无需 speak 视频**即可播放客户端提供的真实音频。未提供 speech 图组时显示本角色 anchor，音频结束后恢复待机。

如需表情，在帧清单顶层增加 speech 引用，并向原有 sequences 合并对应的**静音 loop**。以下为合并片段，额外两张 PNG 需要先准备好：

```json
{
  "speech": "reply_speech",
  "sequences": {
    "reply_speech": {
      "playback": "loop",
      "frames": [
        {"file": "frames/speech_01.png", "hold_ms": 600},
        {"file": "frames/speech_02.png", "hold_ms": 450},
        {"file": "frames/speech_01.png", "hold_ms": 650}
      ]
    }
  }
}
```

真正的音频时长决定语音生命周期，不按图组轮数定时结束。此方法只是表情循环，不提供音素级口型同步，也不生成 TTS。暂停、语音禁用、通话占用等原有拒绝条件仍有效。接口正常与菜单有无独立语音预览分类是两回事，图片专用通讯预览尚未全部适配。

### 6.3 电话：保持到真实挂断

电话使用已有 `ap-phone/1`，不是图片视频通话。需要同时制作：

| 帧序列 | playback | 姿态要求 | 事件 condition |
|---|---|---|---|
| phone_listen | hold | 从待机进入聆听，最后一张适合持续保持 | call.video_incoming |
| phone_return | once | 从聆听末帧开始，结束回 anchor | call.hold_released |

历史条件名虽然含 video，**它在这里接的是电话生命周期，不代表启用 `/call` 视频协议**。

在 sequences 内加入自己的这两个图组，再向 events 数组追加以下两个对象（代码块是数组片段，不能替换整个事件清单）：

```json
[
  {
    "id": "phone_listen",
    "label": "电话聆听",
    "label_en": "Phone listening",
    "label_ja": "通話を聞く",
    "phase": "simple",
    "kind": "conditional",
    "condition": "call.video_incoming",
    "interrupts": true,
    "pauses_base": true,
    "external": false,
    "cooldown_seconds": 0,
    "min_interval_seconds": 0,
    "clips": [{"id": "main", "sequence": "phone_listen", "duck_base": true, "hold_max_seconds": 1800}]
  },
  {
    "id": "phone_return",
    "label": "通话结束返回",
    "label_en": "End phone call",
    "label_ja": "通話から戻る",
    "phase": "simple",
    "kind": "conditional",
    "condition": "call.hold_released",
    "interrupts": true,
    "pauses_base": true,
    "external": false,
    "cooldown_seconds": 0,
    "min_interval_seconds": 0,
    "clips": [{"id": "main", "sequence": "phone_return", "duck_base": true}]
  }
]
```

电话由客户端的 `POST /v1/phone/start` 与 `POST /v1/phone/end` 管理，沿用 call_id / instance_id 所有权、提前挂断和重复结束处理。进入动作未完成就挂断时，状态机登记结束并在合适边界返回。图片只负责呈现，不建立真实电话连接；电话声音仍归 call_client 所有。

不要让图片片段播五秒就自行“挂断”。hold_max_seconds 是异常情况下的释放看门狗，0 使用产品默认 1800 秒，不是正常通话时长。没有成对素材就不注册电话事件。完整图组可参考 Ellie 的实际帧清单和事件表。

## 7. 检查与验收

在候选目录完成素材处理和配置，先校验再部署。下面命令在工程根目录执行，需要能导入 Pillow 的 Python；PNG 包校验不需要先编码视频：

```powershell
Set-Location '<your Agent Presence checkout>'
python -X utf8 scripts\validate_pack.py '.\tmp\frame-demo'
```

Pillow 未安装时在自己的 Python 环境安装 Pillow，再重跑。当前离线图片校验器按 1.9.0 检查最低版本，运行时加载器是最终依据；未来升级协议时应同步校验工具。不要仅为消除 WARN 删除有效动作声或放宽协议声明。

发布检查应分三层记录，不能合成一句“全部通过”：

1. **格式与资源**：JSON、能力、路径、PNG 完整解码、事件引用、时序、声音和组合解码预算；记录所有 FAIL / WARN 及处理结果。源文件哈希保持可追溯。
2. **原生呈现与生命周期**：在真正 HAP 中观察至少两轮待机、逐项点播动作和结束返回，检查脸、手、道具与背景；语音按真实音频结束，电话测试正常/提前/重复挂断。按包的能力检查三种显示形态、隐藏恢复、暂停及与视频包互切。核对 started / completed 等回执，只有 health=ok 或一张静图不能证明动作完整播放。
3. **主观和外部链路**：自然度、物理扬声器听感，以及确实做过的麦克风、STT、Provider/Model 端到端测试。没有做就明确标为未验，不由本地测试音频代替。

运行时会预加载动作、隔离旧加载回调，并在换包时释放相应缓存。隐藏时 loop 不保留逐帧定时器；有限动作保留完成期限，真实声音和逻辑连接继续。再次显示不补播已完成问候。暂停与隐藏不同，暂停会冻结图片时钟。

MP4 / APNG 可以作为**离线观看预览**，不进入运行时配置。预览编码可能把毫秒取整到帧率；H.264 导出需要偶数尺寸时只调整预览副本，不改原始 PNG。预览中缩短电话保持、没有真实配音或跳过闲置时间，必须注明，不能当成原生通话或连续录屏验收。

## 8. 部署、更新与回退

### 8.1 发布内容和位置

图片包与视频包共用[公开／私人分发规则](PACK-DISTRIBUTION.md)：没有 `.private` 的旧包默认公开，私人包仍可本机加载。仓库私人目录须同步 Git 忽略规则并取消已有跟踪；公开资源使用 `scripts\pack_distribution.py export` 导出。更新或恢复私人包时保留 `.private`，避免替换整个目录时遗失本机标记。

发布的是可加载的目录，不是制作原稿 ZIP。至少含 pack.json、帧清单、事件清单和所有引用 PNG；声明了声音就连同音频交付。可附 README、来源与校验记录，不包含制作脚本、可执行程序、来源 HTML 或开发缓存。HAP 会拒绝包内可执行内容。

候选包建议先放在 `.\tmp\frame-demo`，校验后再安装。两种安装位置选择一种：

| 位置 | 用法 |
|---|---|
| `%APPDATA%\AgentPresence\packs\frame-demo\pack.json` | 推荐用户安装；同 id 用户包优先于内置包 |
| `.\packs\frame-demo\pack.json` | 本工程发布角色；此工作区的正式程序会找到该 packs 根目录 |

其他安装环境应以程序实际发现的 packs 根目录为准，不要假定任意 EXE 旁新建空 packs 就能替代完整内置根目录。用户目录不依赖该内置根目录查找方式。

在资源管理器地址栏输入 `%APPDATA%\AgentPresence\packs` 可定位用户目录。解压后应直接形成一个角色子目录及其 pack.json，避免 `packs\frame-demo\frame-demo\pack.json` 的双层目录。多个有效包应使用不同 id；同 id 覆盖只用于有意更新同一角色。

只有新增或更新图片角色包时，不需要重新编译 HAP、替换 EXE/DLL，或修改 HASHI 实例、Agent、模型与随机频率设置。程序低于 1.9.0 时先按应用发布流程升级；不要伪造兼容版本。

### 8.2 正常安装或更新

1. 检查当前程序版本及 `image_sequences.v1` 能力。把完整候选目录校验通过，记录版本和输出哈希。
2. 若更新已有角色，先把**整个旧角色目录**备份到 packs 根目录之外；保留原稿。不要把另一个同 id 备份目录放在扫描目录里。
3. 等待语音或通话结束，从托盘正常“退出”。在程序关闭期间复制完整角色目录；不要只覆盖一半 PNG 后继续使用旧清单。更新时用完整候选替换旧目标，避免留下废弃动作。
4. 正常打开正式程序。本工作区入口是 `.\dist\AgentPresence.exe`，或开始菜单中的 HAP 快捷方式。
5. 从托盘“角色包”选择角色；也可由已有授权客户端调用 `POST /v1/agent/activate`，请求体为 `{"pack_id":"frame-demo"}`。
6. 通过 `GET /v1/agent/packs` 确认 valid=true、media_mode 和版本正确，通过 `GET /v1/agent` 确认当前 id；实际加载目录从日志核对。观察入场、待机和动作，再核对实际回执。

**首次发现新包、修改 pack.json 或帧清单后，需要正常退出并重开一次。** 当前加载器在进程内缓存扫描和帧定义；切到别的角色再切回来不是重新扫描。已有、已发现的角色之间可以热切换，不重启播放引擎。

API 身份验证与客户端用法沿用 [Python 客户端说明](../clients/README.md) 和 [集成说明](INTEGRATION-HASHI.md)，不要在制作指南或交付 ZIP 中携带本机凭据。

### 8.3 回退或卸载

正常退出 HAP，把目标角色整个目录移走，恢复之前备份的完整目录，再正常重开并确认旧版本。用户覆盖包回退到内置版本时，应移除同 id 用户目录，否则它仍会优先加载。

卸载前先切到另一个有效角色，再正常退出并移走目标包。只处理自己的角色目录，保留原稿、备份和校验记录，不手改全局 settings.json 或其他角色素材。

## 9. 常见问题

| 现象 | 先检查什么 |
|---|---|
| 只眨眼，没有呼吸或随机动作 | 包里是否真的有呼吸姿态？scene 是否引用？动作是否注册为 periodic？制作规划或未引用 PNG 不会自动播放 |
| 已放入新图，效果没变化 | 是否同时更新时序、完整替换包并重开？是否仍由同 id 用户包覆盖？ |
| 菜单中看不到新角色 | 版本、目录层级、合法 id、必需事件清单、解码错误及日志；新包需要重开扫描 |
| 点播动作成功，随机迟迟不出现 | 全局概率、忙碌/通话状态、phase、kind、weight 与有效冷却；特别检查缺省 600 秒的 min_interval_seconds |
| 眼睛、手或杯子重影 | 先改为 cut；检查候选图对齐、局部遮罩及不合适的 crossfade，增加真正的中间姿态 |
| 背景跟着呼吸或镜头晃 | 检查是否用了全图缩放、未冻结背景，或直接切入了背景有漂动的候选整图 |
| 单动作校验通过，运行时图片加载失败 | 检查场景加动作/语音的图片并集预算、完整解码和加载时间 |
| 环境声一轮一断或无声 | 环境声应在 scene.audio，检查路径、可选音频警告、事件 duck_base 和原音频路由 |
| 有声但不动嘴 | 未提供 speech 时使用 anchor 属于正常行为；speech 只做表情循环，不是口型引擎 |
| 电话自动很快回到待机 | 检查是否错用了 once、离线预览缩短保持、错误的客户端结束或看门狗设置 |
| 有视频通话近景图但 /call 不可用 | 图片视频通话协议尚未接入，不能靠添加参考 PNG 或重命名 MP4 启用 |

日志位置是 `%APPDATA%\AgentPresence\logs\agentpresence.log`。把格式校验、原生回执和实际视觉/听感问题分别记录，便于判断是素材、配置还是外部通话链路的问题。

## 10. 已有实例与处理脚本

| 实例 | 已接入内容 | 制作记录 |
|---|---|---|
| Kai 1.1.0 | 40 槽待机、6 张独立图，局部肩胸呼吸、眨眼、视线和四项随机小动作、独立室内底噪；未提供完整通讯图组 | Kai P1 |
| Ellie 1.0.0 | 呼吸眨眼、八组随机动作、挥手问候、speech 表情、输入反馈、电话 hold/return；视频通话近景保留作参考 | Ellie 接入 |

Kai P0 的三张图、四槽 6.14 秒眨眼循环是历史原型，不代表当前协议只能眨眼。Kai P1 的二维变形也不等同于新制作的完整身体表演。Ellie 展示了素材较全时同一协议可承载的更多行为，仍不支持图片视频通话。

工程提供 [Kai 处理配方](../scripts/prepare_kai_lifelike.py) 与 [Ellie 处理配方](../scripts/prepare_ellie_pack.py)。它们是**特定角色的可复现脚本，不是接收任意图片 ZIP 的通用导入器**：

- Kai 脚本依赖当时的 P0 备份、候选来源路径和角色遮罩；二维变形参数不能直接套用到另一人物。
- Ellie 脚本依赖已解压的来源树、inspection.json 与 source_checksums.json，不负责从任意原始 ZIP 自动完成前置盘点。
- 两者的 build 制作候选，verify 检查候选，apply 写入对应角色包，preview 导出离线观看视频。只有准备了相应来源和备份后，才按各制作记录顺序复现；修改新人物应先建立自己的配方、输出目录和遮罩。
- apply 是部署操作；不要把重跑历史配方当成无副作用的检查，也不要用早期 Kai P0 脚本“刷新”当前 P1 包。

协议实现依据：[FramePresentation](../src/Hashiko/Packs/FramePresentation.cs)、[PackLoader](../src/Hashiko/Packs/PackLoader.cs)、[事件调度器](../src/Hashiko/Presence/EventScheduler.cs)；离线检查入口为 [validate_pack](../scripts/validate_pack.py) 及其 [图片校验模块](../scripts/validate_frame_pack.py)。开发实现与历史验收见 [图片模式实现记录](PACK-AUTHORING.md)；本页用于当前制作和部署。
