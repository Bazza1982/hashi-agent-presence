# 角色包制作规范（Character Package Authoring）

> 产品名称与三语术语以[品牌规范 v1.1](BRANDING.md)为准。HAP 是 HASHI 生态中的独立运行程序；代码、API 和文件中的 AgentPresence / AP 兼容标识保留。

> 本文档 = **SPEC-AgentPresence.md §3** 的实操手册：如何制作一个合法的 HASHI Agent Presence 角色包（含事件扩展包）。
> 先选择媒体制作路线：图片使用[图片包制作、配置与部署指南](SOP-ImageSequencePacks.md)，视频素材与音频标准使用[事件素材 SOP](SOP-EventAssets.md)。两者都用 `scripts\validate_pack.py` 校验。

---

## 图片驱动模式（HAP 1.9.0）

`ap-pack/2` + `media_mode: image_sequence` 原生加载 PNG 与逐帧 `hold_ms`，声音独立且可选。视觉制作只需要图片，不必制作或编码完整视频，便于逐张补充和调节节奏；动作连贯性和细腻程度通常不如完整视频包。开启模式不会自动生成呼吸或随机动作，仍须提供姿态图片并登记时序与事件。

v1 只支持独立 `kind: simple` 固定场景，要求 HAP 1.9.0 和 `image_sequences.v1`。它与 Fullscreen / Half / Pet 显示形态无关，尚不支持图片昼夜或图片视频通话 `/call`。图片制作从[完整指南](SOP-ImageSequencePacks.md)开始：素材盘点与遮罩处理 → 最小包 JSON → 动作/语音/电话 → 校验 → 安装更新与回退。实例见 [Kai P1](SOP-ImageSequencePacks.md) 和 [Ellie](SOP-ImageSequencePacks.md)。

下文 §2–6 的 `ap-pack/1` 目录、MP4 场景和 speak 视频规则用于**视频包**；图片包使用指南中的帧清单和 `sequence` 引用，不必补齐这些视频文件。文案原则共用，发布时按媒体分别检查。

## 1. 概念

| 概念 | 说明 |
|---|---|
| 完整角色包（full pack） | 一个自包含目录：身份 + 昼夜场景 + 事件 + 语音 + 文案，激活后整体替换当前角色 |
| 简化角色包（simple pack，HAP 1.6.0 起） | 独立身份与固定 `simple` 场景，没有昼夜切换；仍支持随机、触发、语音回复与通话素材。制作流程见 [简化包 SOP](SOP-SimpleCharacterPacks.md) |
| 事件扩展包（extension pack） | 只带事件表，通过 `extends` 依附某个完整角色包——给已有角色「加动作」，身份不变 |
| 槽（slot） | 播放管线只认槽 id（`scene.day` / `event.<id>` / `voice.<id>`），不认文件路径；换素材=换文件+重新解析 |

公开／私人是独立的分发属性，与 `kind`、`media_mode` 无关。根目录的 `.private` 文件标记本机私人包；仓库内还需同步 `.gitignore` 并取消已有跟踪。管理命令、公开导出和备份见[分发指南](PACK-DISTRIBUTION.md)。

**核心原则：声明式、零代码。** 包内只允许素材与 JSON；出现任何可执行文件（.exe/.dll/.bat/.ps1/.py 等）都会被拒绝安装。

---

## 2. 目录布局

```text
packs/
  <pack-id>/                    # 完整角色包
    pack.json                   # 身份与兼容声明（ap-pack/1）
    scenes/
      day.mp4     night.mp4     sunset.mp4      # 场景三件套（必需）
      day.png     night.png     sunset.png      # 静图兜底三件套（必需）
    events/
      manifest.json             # 事件表（ap-events/1.0）
      <event clip>.mp4
    voice/
      voice.json                # 固定 voice 声明（ap-voice/1）
    i18n/
      strings.json              # 角色专属文案（zh/en/ja，覆盖程序默认）
  <base-id>.events/             # 事件扩展包：只带 events + extends
    pack.json
    events/...
```

规则：

- 包 id：`[a-z0-9][a-z0-9-]{1,63}`（如 `hashiko`、`hashiko-cafe`，id 不含点或下划线）；扩展包目录建议 `<base-id>.events`
- 安装位置（二选一）：
  - `%APPDATA%\AgentPresence\packs\`（用户安装，同 id 覆盖内置包）
  - 程序目录 `packs\`（内置包）
- 激活已发现的包：托盘「🧸 角色包」菜单，或 `POST /v1/agent/activate {"pack_id": "..."}`；切换不重启播放引擎
- 新增包、更新 pack.json 或帧清单后，正常退出并重开 HAP 以重新扫描；热切换不重新读取磁盘上的新定义。同 id 用户包优先，排查更新无效时应检查是否存在旧覆盖包。

---

## 3. pack.json（schema: ap-pack/1）

```json
{
  "schema": "ap-pack/1",
  "id": "hashiko",
  "location": "SYD_HARBOUR_01",
  "version": "1.0.0",
  "ap_version_min": "1.0",
  "kind": "full",
  "video_tts_supported": true,
  "extends": null,
  "name": { "zh": "小能", "en": "Hashiko", "ja": "ハシコ" },
  "description": { "zh": "…", "en": "…", "ja": "…" },
  "authors": ["you"],
  "license": "cc-by-4.0"
}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `schema` | ✅ | 固定 `ap-pack/1`；未知主版本 → 拒绝安装 |
| `id` | ✅ | 包唯一 id |
| `version` | ✅ | 语义化版本 |
| `ap_version_min` | ✅ | 要求的最低程序版本（能力协商） |
| `kind` | ✅ | `full` \| `simple` \| `extension`；`simple` 不使用 `extends` |
| `video_tts_supported` | 否 | 默认 `true`。没有可供人脸 VideoTTS 使用的角色（如猫或无脸机器人）必须填 `false`；HAP 将向 `/call` 声明该角色只使用普通 TTS，不建立视频生成上下文，也不对外提供参考图。扩展包沿用基础角色声明 |
| `extends` | 条件 | 扩展包必填：依附的完整包 id |
| `name` | ✅ | `{zh, en, ja}` 三语名；缺语言逐级回退（zh→en→ja→包 id） |
| `location` | 新包应填 | 稳定地点标识，如 `LILY_STUDY`。HAP 1.6.2 起，旧包缺失、null、空白回落 `PLANET_EARTH`；事件扩展包继承基础角色地点 |
| `description` / `authors` / `license` | 否 | 展示与审计 |

---

## 4. 场景素材

简化包仅声明自己的 `scenes/simple.mp4` 与 `scenes/simple.png`，`ap_version_min` 至少为 `1.6.0`。事件使用 `phase: "simple"`，语音画面使用 `speak.simple`；缺少必需场景、静图或事件清单时拒绝加载，不借用 Hashiko 的人物画面。完整目录和实测分切示例见 [简化包 SOP](SOP-SimpleCharacterPacks.md)。

完整包继续使用以下昼夜规则：

- 文件名固定：`day.mp4` / `night.mp4` / `sunset.mp4` + 同名 `.png` 静图兜底，六件缺一不可（完整包）。
- `sunset` 是**一次性过渡**：播完自动进入 night。
- 规格（与 SOP 一致）：1280×720、24fps、H.264 + AAC 44.1kHz 立体声。
- 静图兜底保证任何时刻「有画面」：场景视频缺失时逐级回退（当前包 → extends 基础包 → 内置默认包 → 静图），永不黑屏。

---

## 5. 事件表（schema: ap-events/1.0）

```json
{
  "schema_version": "ap-events/1.0",
  "events": [
    {
      "id": "drink_water",
      "label": "喝口水",
      "label_en": "Sip of water",
      "label_ja": "水を一口",
      "phase": "day",
      "kind": "periodic",
      "min_interval_seconds": 240,
      "max_interval_seconds": 600,
      "cooldown_seconds": 900,
      "weight": 2,
      "interrupts": true,
      "pauses_base": false,
      "external": false,
      "clips": [
        { "id": "main", "path": "hashiko_event_drink_water.mp4",
          "loop": false, "audio_gain": 1.84, "duck_base": true }
      ]
    }
  ]
}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` | ✅ | 事件唯一 id（`[a-z0-9_]+`）= `event.<id>` 槽 id |
| `label` / `label_en` / `label_ja` | ✅ | 三语标签，缺语言逐级回退 |
| `phase` | ✅ | 完整包使用 `day` 或 `night`；简化包使用 `simple`。缺失、非法或与包模式不符时拒绝 |
| `kind` | ✅ | `periodic`（周期随机）\| `conditional`（条件触发） |
| `condition` | 条件 | conditional 必填：`device.ptt_started` / `device.text_submitted` |
| `min/max_interval_seconds` | 条件 | periodic 的调度边界（内部与 60 秒机会窗语义换算） |
| `cooldown_seconds` | 否 | 同一事件两次出现的最小间隔 |
| `weight` | 否 | 周期抽取权重（默认 1） |
| `interrupts` | 否 | 能否打断正在播放的事件（默认 true） |
| `pauses_base` | 否 | 事件期间基础循环是否暂停（默认 false） |
| `external` | 否 | 允许外部 API 触发（`POST /v1/events/{id}/trigger`）；**默认 conditional=true，periodic=false** |
| `clips` | ✅ | 片段列表：`id` / `path`（相对 manifest 目录）/ `loop` / `audio_gain` / `duck_base` |

**强制规则（SOP §1/§3）**：

1. 日间事件只在 day 调度、夜间事件只在 night 调度；日落过渡不抽事件；昼夜切换先停掉跨时段事件。
2. 画面没有打字动作时，事件音轨不得含键盘敲击声。按基础场景可听环境声校准增益；低底噪素材以峰值和自然听感为先，不强行放大到 -41 dB。简化包的声音处理例外与记录要求见 SOP。
3. 全部事件 `duck_base=true`：事件期间基础音轨淡出让位。
4. 封装必须两遍：AAC 160k、44.1kHz、立体声（WebView2 兼容形态）。
5. **文件名禁空格**（WebView2 虚拟主机会把空格变 %20 打不开）；用 `hashiko_event_<动作>.mp4` 这类 ASCII 下划线命名。

---

## 6. voice.json（schema: ap-voice/1.1）

```json
{
  "schema": "ap-voice/1",
  "default_voice": "hashiko_default",
  "voices": [
    {
      "id": "hashiko_default",
      "engine": "reserved",
      "params": { "pitch": 1.0, "rate": 1.0 },
      "lines": {
        "greeting": { "zh": ["早上好～"], "en": ["Good morning~"], "ja": ["おはよう～"] },
        "event.smile_at_viewer": { "zh": ["怎么啦？"] },
        "device.ptt_started": { "zh": ["我在听。"] },
        "device.text_submitted": { "zh": ["记下来了。"] },
        "phase.changed.night": { "zh": ["天黑了呀。"] }
      }
    }
  ]
}
```

- 台词 key = 上下文 id：`greeting` / `event.<eventId>` / `device.ptt_started` / `device.text_submitted` / `phase.changed.<day|night>`。
- 语音回复已落地：`POST /v1/voice/speak` 播放外部系统送来的音频；speak 段（ap-voice/1.1）声明 `speak.<day|night>.clip / loop_from / loop_to / max_loop_seconds`，剪辑切分与关键帧对齐由 `scripts/prepare_voice_clips.py` 完成（intro/loop/outro 三件套，零 seek 播放）。`loop_from` 必须落在手机完全遮住嘴的首个说话帧；音频会提前解码，但只在该帧实际呈现时开始播放。台词缺省时事件只播画面，不影响任何行为。

---

## 7. 角色专属 i18n

`i18n/strings.json` 与程序内置表同构（zh/en/ja 三表），键冲突时**角色包覆盖程序默认**。至少提供 `name`（对讲机屏幕显示的角色名）；其余键可选。

```json
{
  "zh": { "name": "小能" },
  "en": { "name": "Hashiko" },
  "ja": { "name": "ハシコ" }
}
```

---

## 8. 校验与发布流程

```powershell
python scripts\validate_pack.py packs\my-pack          # 一键校验（见下）
```

校验清单（全部通过才算合法包）：

- [ ] `pack.json` schema 合法、id 唯一、扩展包的 `extends` 目标存在
- [ ] 按 kind 与媒体检查必需资源：视频场景/静图，或图片 anchor/scene/帧清单及事件清单；所有事件引用存在，路径不逃逸包目录
- [ ] 每个事件 `phase` / `kind` / `clips` 合法
- [ ] 包内无任何可执行文件/脚本
- [ ] 视频：ffprobe 抽查可解码、H.264，分辨率/帧率/音频规格偏差记 WARN；瞬态声音提示结合实际试听判断
- [ ] 图片：PNG 完整解码、同尺寸、hold_ms/transition、once/loop/hold、事件与可选 speech 引用合法；检查场景加动作/语音的共享解码预算；有独立声音时检查接缝、突变和听感

公开发布前运行 `python -B scripts\pack_distribution.py check`，通过分发工具的 `export` 命令准备公开资源，避免直接复制本机整个 packs 目录。私人包更新须保留 `.private`；详见[公开与私人角色包](PACK-DISTRIBUTION.md)。

安装或更新前先校验候选、备份整个旧包；正常退出 HAP 后复制完整目录，再正常打开以重新扫描。安装位置、用户包覆盖、详细更新和回退步骤见[图片包指南的部署章节](SOP-ImageSequencePacks.md#8-部署更新与回退)，视频包也适用相同目录管理原则。

装好后用 `GET /v1/agent/packs`（valid=true）与 `GET /v1/clips` 复核；托盘「🧸 角色包」激活后 `GET /v1/agent` 应显示新包 id。逐项观察原生动作与完成回执；格式通过不能代替视觉、听感或真实通话链路验收。

---

## 9. 常见坑（血泪史）

1. WPF MediaElement 在部分副屏每开新视频空转 10 秒 → 本产品已换 WebView2 渲染，与包无关。
2. **事件音轨自带键盘声** → 用 SOP 工具链手术式去点击，别靠播放器压。
3. **按整段均值对齐响度会放大稀疏音频** → 以键盘声基准算 `audio_gain`。
4. **单遍封装的事件 mp4 打不开** → 必须两遍封装（AAC 44.1kHz 立体声）。
5. **文件名空格** → URL %20 → media error。
6. **phase 缺失/写错** → 事件直接拒绝加载，日志会写明原因。
7. 事件缺失 `duck_base` 时默认 true——如果不想要压背景，显式写 `false`。
