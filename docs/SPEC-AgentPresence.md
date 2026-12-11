# HASHI 桌伴（HAP）产品与技术规范（SPEC）

> 产品名称与三语术语以[品牌规范 v1.1](BRANDING.md)为准。HAP 是 HASHI 生态中的独立运行程序；代码、API 和文件中的 AgentPresence / AP 兼容标识保留。

> 文档：`docs/SPEC-AgentPresence.md` · 版本 **v1.9.0** · 状态：**持续演进（2026-10-25）**
>
> 本文档是 **HASHI Agent Presence（桌伴）的产品级规范**：定义产品边界、Character Package（角色包）格式、
> 本地 API（HTTP + WebSocket）、随机事件频率语义与固定 Voice 定义。
> 实现以本文档为准；修订需更新版本号并记录于 §9 变更记录。
>
> 关联文档：`docs/SOP-EventAssets.md`（素材检查与音频处理 SOP）、`README.md`（使用与构建说明）。

---

## 0. 术语

| 术语 | 含义 |
|---|---|
| HASHI Agent Presence / HAP / HASHI 桌伴 / ハシトモ | 本产品：由角色包驱动的可视化 AI 陪伴系统，独立运行于 Windows |
| 桌伴 / DC | 同义，UI 层称呼 |
| Character Package（角色包） | 一个自包含目录：身份、场景视频、事件表、语音声明、文案，全部**声明式**（零代码） |
| 扩展包 | 只携带事件、通过 `extends` 依附于某个完整角色包的包 |
| 槽（Slot） | 播放管线的可替换挂载点：`scene.*` / `event.*` / `voice.*` |
| AgentContext | 运行时当前激活包及其解析结果（身份、槽表、事件池、语音、文案） |
| 兼容客户端 | 遵循本规范 API 的 agentic 系统（HASHI 或其他任何实现） |

---

## 1. 产品定义

### 1.1 定位

- **产品关系**：HAP 属于 HASHI 生态，以独立 Windows 程序运行。程序自带托盘、形态切换、对讲机装置、播放引擎、事件调度与 i18n；对外只暴露本地 API。
- **关系模型**：兼容客户端 →（HTTP REST，控制面）→ HAP →（WebSocket，信号面）→ 兼容客户端。双向皆有回执。
- **当前平台**：Windows（WPF + WebView2 渲染）。Linux/macOS 不在 v1 范围，但 Pack 与 API 格式保持平台无关。
- **命名与兼容**：产品使用 HASHI Agent Presence / HASHI 桌伴 / ハシトモ，技术缩写 HAP。可执行文件保留 `AgentPresence.exe`；Hashiko 是默认内置角色包，与第三方包平级。

### 1.2 非目标（v1 明确不做）

- 替换 Windows 的系统壁纸管理器；Full / Half 通过桌面宿主置于系统壁纸上、图标下，不能使用遮挡图标的普通窗口回退。
- TTS / ASR 引擎接入：语音回复的**播放**已落地（`POST /v1/voice/speak`，音频由 agentic 系统产出后送入 DC 播放，见 §6）；TTS / ASR 本身（文字→语音、语音→文字）仍由外部系统负责，本产品不内置。
- 云同步、多实例共存、远程控制、Linux/macOS 构建。

---

## 2. 核心模型

### 2.1 槽模型（拔插更换的机制）

**API 与代码只引用槽 id，绝不引用文件路径。** 槽的解析只发生在「加载 / 激活 / 热替换」三个时刻。

| 槽类型 | 槽 id | 内容 |
|---|---|---|
| 场景槽 | 完整包：`scene.day` / `scene.night` / `scene.sunset` / `scene.sunrise`；简化包：`scene.simple` | 基础循环视频、过渡及同场景静图兜底 |
| 事件槽 | `event.<eventId>` | 随机小动作 / 条件触发片段 |
| 声音槽 | `voice.<voiceId>` | 角色语音声明 |

### 2.2 回退链

完整包缺槽时沿用：**当前包 → `extends` 基础包 → 内置默认包 → 场景静图**。独立简化包只解析本角色资产，必须自带 simple 视频、静图及事件清单，不向默认 Hashiko 借用视觉素材。
任何时刻保证：有画面（静图兜底，绝不黑屏）、有声音定义、有文案（zh/en/ja 逐级回退）。

### 2.3 热替换

换包、换文件、API 换片段统一走「重新解析槽」一条路，复用现有 URL 时间戳防缓存机制；**播放引擎不重启**。

---

## 3. Character Package 规范（pack v1）

### 3.1 目录布局

```text
packs/
  <pack-id>/                    # 完整角色包
    pack.json                   # 身份与兼容声明（ap-pack/1）
    scenes/
      day.mp4   night.mp4   sunset.mp4
      day.png   night.png   sunset.png     # 静图兜底（必需）
    events/
      manifest.json             # 事件表（ap-events/1.0）
      <event clip>.mp4          # 事件片段（SOP §1 规格）
    voice/
      voice.json                # 固定 voice 定义（ap-voice/1）
    i18n/
      strings.json              # 角色专属文案（zh/en/ja）
  <ext-id>.events/              # 事件扩展包：只带 events，extends 指向完整包
    pack.json
    events/...
```

规则：

- 包 id：`[a-z0-9][a-z0-9-]{1,63}`（如 `hashiko`、`hashiko.cafe`）。
- 扩展包目录建议 `<base-id>.events`，且**必须**带 `extends`。
- 包内**只允许素材与 JSON，禁止任何可执行文件 / 脚本**；安装校验发现即拒绝（§3.8）。

### 3.2 pack.json（schema：`ap-pack/1`）

角色包地点使用顶层 `location` 字符串。新人物卡与包配方应填写地点标识；HAP 1.6.2 起，缺失、null 或空白统一回落 `PLANET_EARTH`，事件扩展包继承基础角色地点。启动终端节点和 `GET /v1/agent` 的 `location` 都使用同一解析结果。

```json
{
  "schema": "ap-pack/1",
  "id": "hashiko",
  "version": "1.0.0",
  "ap_version_min": "1.0",
  "kind": "full",
  "extends": null,
  "name": { "zh": "小能", "en": "Hashiko", "ja": "ハシコ" },
  "description": {
    "zh": "HASHI 桌伴默认角色：在窗边书桌前工作的她。",
    "en": "Default HASHI Agent Presence character working at her desk by the window.",
    "ja": "ハシトモのデフォルトキャラクター。窓際の机で働く彼女。"
  },
  "authors": ["thene"],
  "license": "proprietary",
  "boot": {
    "greeting_day": "smile_at_viewer",
    "greeting_night": "smile_at_viewer_night"
  },
  "location": "SYD_HARBOUR_01"
}
```

| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `schema` | string | ✅ | 固定 `ap-pack/1`；未知主版本 → 拒绝安装 |
| `id` | string | ✅ | 包唯一 id |
| `version` | string | ✅ | 语义化版本，展示与审计用途 |
| `ap_version_min` | string | ✅ | 该包要求的最低 HAP 程序版本（能力协商） |
| `kind` | enum | ✅ | `full` \| `simple` \| `extension`；simple 为独立固定场景，要求 HAP 1.6.0 起 |
| `extends` | string \| null | 条件 | 扩展包必填：依附的完整包 id |
| `name` / `description` | object | name ✅ | `{zh, en, ja}` 三语；缺失语言逐级回退（zh → en → ja → 包 id） |
| `authors` | string[] | 否 | |
| `license` | string | 否 | 许可标识，展示用途 |
| `boot` | object | 否 | 可选 `greeting_day` / `greeting_night` 为对应 phase 的现有单片 periodic 事件 id：启动动画后播放一次，再交还循环；引用其文件及 audio_gain，禁止 loop/end_hold。启动过程固定静音，不支持角色包开场音乐。 |

### 3.2.1 分发属性（公开／私人）

分发属性不改变媒体协议：包根目录存在普通文件 `.private` 时为 private，缺省为 public。标记独立于 pack.json 和生成的素材清单，供本机加载器与公开导出工具读取；私人包仍正常参与本机菜单、场景、事件与语音。仓库内须同时配置受管 Git 忽略条目并取消已有索引跟踪。用户安装目录不参加默认仓库导出。

本次源码起，`GET /v1/agent` 与 `GET /v1/agent/packs` 增加 `visibility: public|private`，包扫描时读取。分发工具检查标记、忽略规则和索引一致，并阻止公开扩展包依赖私人基础包。完整规则与历史范围见[公开与私人角色包](PACK-DISTRIBUTION.md)；这不是素材访问权限或加密机制。

### 3.3 场景槽

- 文件名固定：`day.mp4` / `night.mp4` / `sunset.mp4`；同名 `.png` 为静图兜底，**四件套必需**。
- `sunset` 为一次性过渡片段：播完进入 night。
- 可选 `sunrise.mp4` 用于 night → day，完整播放一次后进入 day；未提供或播放失败时回落到 day。白天启动不播放日出。预览 → 白天 → 日出过渡，完成后停留在白天预览，选择自动恢复当前日程。过渡期间不调度随机事件，通话对场景的保护保持有效。
- 规格（与 SOP §1 一致）：1280×720、24fps、H.264 + AAC。

### 3.4 事件表（schema：`ap-events/1.0`）

由现有 `hashiko-events/1.3` 升级而来，字段完全兼容（§8 迁移）。

**顶层**：`schema_version: "ap-events/1.0"`、`events: [...]`。

**事件字段**：

| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `id` | string | ✅ | 事件唯一 id（`[a-z0-9_]+`），即 `event.<id>` 槽 id |
| `label` / `label_en` / `label_ja` | string | ✅ | 三语标签；缺失逐级回退 |
| `phase` | enum | ✅ | 完整包：`day` \| `night`；简化包：`simple`。缺失、非法或与包模式不符时拒绝 |
| `kind` | enum | ✅ | `periodic`（周期随机）\| `conditional`（条件触发） |
| `condition` | string | 条件 | conditional 必须有非空触发标识；缺失/空白在加载时拒绝。可以是设备、语音、通话或后续声明的其它信号，不受语音类型限制；条件动作不参加随机抽取。 |
| `min_interval_seconds` / `max_interval_seconds` | number | 条件 | periodic：出现间隔随机区间 |
| `cooldown_seconds` | number | 否 | 冷却：同一事件两次出现的最小间隔 |
| `weight` | number | 否 | 周期抽取权重（默认 1） |
| `interrupts` | bool | 否 | 是否可打断正在播放的事件（默认 true） |
| `pauses_base` | bool | 否 | 事件期间基础循环是否暂停（默认 false） |
| `external` | bool | 否 | 是否允许被外部 API 触发（默认：conditional=true，periodic=false） |
| `clips` | array | ✅ | 片段列表（见下） |

**clip 字段**：`id`、`path`（相对 manifest 目录）、`loop`、`audio_gain`、`duck_base`、`end_hold`（可选，默认 false）、`hold_at`（可选，秒，默认 0）、`hold_max_seconds`（可选，默认 1800）。

- `end_hold=true`：片段播完后**冻结最后一帧在台上**（如「接听视频电话」她离席后画面停在空椅子），背景音完全让位。
  - 定格取的是**片段自身解码出的最后一帧**：播放在 `ended` 时播放器已经停在那帧上，引擎只暂停、不做任何 seek。（v1.2 以前的实现会在 `ended` 时 seek 到 `duration-1ms`，在本机 WebView2 上会被回卷到第 0 帧，所以定格成了「还有人的画面」——已修正。）
  - `hold_at`（秒）：需要更早/更精确的定格画面时使用（例如片段末尾带收尾动作）；0 = 用自然末帧。
  - 解除定格：`POST /v1/events/hold/release`、对讲机装置上的红色「挂断」键、托盘「📞 结束接听」，或任何新片段上台。
  - **回来片段（return clip）**：包可以为当前时段声明一个 `kind=conditional`、`condition=call.hold_released` 的事件（如「打完电话回来」）。任何解除定格的入口（API / 挂断键 / 托盘 / 超时安全网）都会**无缝接播**该片段——新片段上台瞬间自动释放冻结帧，中间不会闪回基础循环——播完再回到基础循环。通话生命周期直接触发回来片段，不受普通事件的 `min_interval_seconds` / `cooldown_seconds` 限制；未声明或播放失败时必须释放定格并清空通话状态。
  - `hold_max_seconds`（默认 1800，0 表示用产品默认）：**安全网**——调用方若始终没有发「通话结束」，定格到时限后自动释放（同样会走回来片段），避免桌面永久冻结。
  - 定格期间不抽随机事件、设备触发（对讲机/打字）不召唤她回来，但对讲机的圆形键变成**挂断键**，按下即解除。

**强制规则**（SOP §1/§3）：

- 日间事件只在 day 场景调度，夜间事件只在 night 场景调度；日落过渡期间不抽事件；白天→夜晚切换时先停掉正在播的白天事件。
- 事件音轨**不得包含键盘敲击声**（无打字动作的画面）；`audio_gain` 以基础场景键盘声为基准（-41 dB 均值）；全部事件 `duck_base=true`。
- 封装必须两遍：AAC 160k、44.1kHz、立体声（WebView2 兼容形态，见 SOP §3.4）。

### 3.5 Voice 定义（schema：`ap-voice/1.1`）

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
        "event.smile_at_viewer": { "zh": ["怎么啦，爸爸～"], "en": ["Yes?~"], "ja": ["なあに？"] },
        "device.ptt_started": { "zh": ["我在听。"] },
        "device.text_submitted": { "zh": ["记下来了。"] },
        "phase.changed.night": { "zh": ["天黑了呀。"] }
      }
    }
  ]
}
```

| 字段 | 说明 |
|---|---|
| `id` | voice id（= `voice.<id>` 槽 id） |
| `engine` | 固定 `reserved`（引擎接入前占位） |
| `params` | `{pitch, rate}` 声明值，引擎接入后生效 |
| `lines` | 台词表：key = 上下文 id（`greeting` / `event.<eventId>` / `device.ptt_started` / `device.text_submitted` / `phase.changed.<day|night>`），值 = 三语字符串数组 |

| `speak` | `{day, night}` 语音回复视觉片段（ap-voice/1.1）。`clip` 相对 voice.json 所在目录；`loop_from`/`loop_to` 为「手持手机说话」段的循环起止秒（嘴被手机挡住，循环缝不可见）；`audio_lead_seconds` 为相对 intro 结束的音频提前量（可选，默认 0）；`max_loop_seconds` 为循环上限（默认 600） |

规则：台词缺省时事件只播画面，绝不影响现有行为；事件播完后若存在 `event.<id>` 台词且语音已启用，才自动念读（未来功能）。speak 片段只用于 `/v1/voice/speak` 的语音回复（§6）：片段自带音轨播放时**静音**，真实语音来自调用方；未声明 `speak` 的包调用 speak 时返回 `409 unavailable`。

### 3.6 角色专属 i18n

`i18n/strings.json` 与程序内置表同构（zh/en/ja 三表），角色文案键冲突时由角色包覆盖程序默认，缺失回退程序默认文案。产品身份键 app.*、mode.*、device.title、already.title、already.msg、balloon.ready 保留为程序级品牌文案，不由角色包覆盖；角色名继续来自包的 name 声明。

### 3.7 素材标准

引用 `docs/SOP-EventAssets.md`：1280×720 / 24fps / 约 15s / phase 必判 / 键盘声基准 / 两遍封装。该 SOP 即「角色包制作规范」的素材章。

### 3.8 包校验与安全

安装（放入 `packs/` 或 API 激活）时执行校验，任一失败即拒绝并出具报告：

- [ ] `pack.json` schema 合法、`id` 唯一、`extends` 目标存在（扩展包）
- [ ] 场景四件套齐全、事件片段文件存在、路径不逃逸包目录
- [ ] 事件全部声明合法 `phase`；音频规格抽查（ffprobe）
- [ ] 包内无任何可执行文件 / 脚本
- [ ] 键盘瞬态检查（调用 SOP 工具链）

P3 交付 `scripts/validate_pack.py` 把以上清单自动化。

---

### 3.9 独立简化包（HAP 1.6.0）

- `kind: "simple"`、`extends: null`，自带 `scenes/simple.mp4`、`scenes/simple.png`、`events/manifest.json`；不建立日夜、日出或日落槽。
- 有效阶段和 API 状态为 `simple`，忽略昼夜时间与覆盖设置；场景菜单为自动（简化）/ 简化场景。GET `/v1/clips` 对简化包只返回 `scenes.simple`。客户端应将 phase 视为声明的阶段值，不能假设仅有 day/night。
- 随机事件仍为 periodic，输入与通话事件仍为 conditional，都使用 `phase: "simple"`；不把触发事件、语音回复或通话待命混入随机池。
- `voice.json` 使用 `speak.simple`，标准 `_intro/_loop/_outro` 三段画面配合外部音频；音色与生成服务由兼容客户端决定。
- `call` 目录提供视频通话进入、待命、退出与参考图；`call/away` 提供离场、空椅与返回。HAP 的 ap-call-video/1 接收接口和本地预览均支持 simple 阶段；参考图始终由当前 HAP 角色导出。
- 预览根据真实素材显示普通循环、随机事件、语音回复、输入反馈、视频通话与离场接电话；缺少素材时隐藏整个空分类。普通循环只播一遍并恢复原模式，不设置持续场景预览；场景菜单负责持续锁定背景。通话预览采用独立本地上下文，待命只播一遍。真正的离场保持由既有 call 接口与 hold/return 状态机控制。
- HAP 1.7.2 起，固定场景包可声明 `boot.greeting_simple`，引用同包同阶段的单次随机动作作为固定入场；完整包保留 `greeting_day` / `greeting_night`。入场为启动界面交接后的第一段运动画面，结束后恢复循环，不因普通场景切换而重播。
- 角色热切换会清除旧事件、视觉上下文、开场问候与文案覆盖，重载新角色的场景和素材。通话、离场保持或预览占用期间禁止换包。
- Lily 1.0.0 为实现实例：两个随机动作、三个条件事件、手机回复三段及两类通话素材。制作与验收方法见 [简化角色包 SOP](SOP-SimpleCharacterPacks.md)。

---

### 3.10 原生图片序列（HAP 1.9.0）

- 场景 `kind` 与媒体 `media_mode` 分离。旧 ap-pack/1 缺省 video；新 ap-pack/2 必须声明 image_sequence、image_sequences.v1、ap_version_min>=1.9.0 和 presentation_manifest。实际加载器执行版本与能力检查。
- v1 限独立 simple；原生 PNG 序列使用 ap-frames/1，按 hold_ms 呈现 once/loop/hold，支持 cut 和受限 crossfade；无 MP4 占位。自身 anchor 兜底，所有帧完整解码与尺寸校验。
- 图片事件复用原调度器、权重、冷却、条件入口和问候声明；可见图片无需 speak 视频即可播放真实回复音频，可选 speech 静音序列随音频完成。
- 图片、环境音、事件音与真实语音分离；沿用原总音量、输出设备和忙碌拥有者。隐藏不保留 loop 逐帧计时，暂停冻结逻辑时钟，换包释放缓存并隔离旧回调。
- 96 MiB 共享解码像素预算；当前实际进程内存另行测量。v1 不新增图片 /call 协议；既有视频 /call 要求保持，Kai 无相关图组，能力接口明确 call_video_images=false。
- GET /v1/capabilities 增加 pack_schemas、media_modes、image_sequence_contract 和 image_sequences.v1。agent / packs / clips 增加媒体信息；旧字段继续保留。
- 完整字段、路径、时序、资源限制与素材边界见 [图片包制作规范](SOP-ImageSequencePacks.md)。旧 §3.9 的 scenes/simple.mp4 及 speak 视频规则适用于 video 模式。

## 4. 本地 API v1

### 4.1 传输与安全

| 项 | 值 |
|---|---|
| 监听 | `127.0.0.1` only；默认端口 `7740`（设置文件可改） |
| 协议 | HTTP/1.1 JSON REST + WebSocket |
| 认证 | 首次运行生成 token 写入 `%APPDATA%\AgentPresence\ap-token`；所有请求带 `X-AP-Token: <token>` |
| 编码 | UTF-8 |

### 4.2 通用约定

- 路径前缀 `/v1`；能力协商 `GET /v1/capabilities`。
- 错误模型：`{"error": {"code": "not_found", "message": "..."}}`；状态码 400（非法参数）/ 401（token 错误）/ 404 / 409（冲突，如事件不存在或 phase 不匹配）/ 501（未实现）。
- 时间戳一律 ISO-8601 本地时区（如 `2026-10-20T08:23:43+11:00`）；钟点时刻用 `HH:mm`。

### 4.3 端点总表

| 分组 | 方法与路径 | 用途 |
|---|---|---|
| 能力 | `GET /v1/capabilities` | 版本、API 版本、支持的特性清单 |
| Agent | `GET /v1/agent` | 当前角色：包 id、名称（当前语言）、版本、语言设置 |
| Agent | `GET /v1/agent/packs` | 已安装包清单（含激活态、校验状态与 visibility 分发属性） |
| Agent | `POST /v1/agent/activate` | 切换激活角色包（`{"pack_id": "..."}`） |
| HASHI | `GET /v1/hashi` | 读取 HAP 唯一的 HASHI 实例 / Backend API 绑定 |
| HASHI | `PUT /v1/hashi` | 原子设置实例绑定；两个字段均为空表示清除 |
| Presence | `GET /v1/presence` | 当前形态 / 目标屏 / 暂停态 / 音量 / companion_visible |
| Presence | `PUT /v1/presence` | 改形态、目标屏、暂停、音量、音频输出模式、独立画面可见性 |
| Presence | `GET /v1/presence/schedule` | 昼夜切换时刻与日落过渡时长 |
| Presence | `PUT /v1/presence/schedule` | 改昼夜时刻 / 过渡时长 |
| 事件 | `GET /v1/events` | 当前包事件清单（含 phase / 标签 / 冷却状态） |
| 事件 | `GET /v1/events/frequency` | 随机频率当前档位与参数 |
| 事件 | `PUT /v1/events/frequency` | 设频率档（§5） |
| 事件 | `POST /v1/events/{id}/trigger` | 外部触发指定事件（如「用户来电」） |
| 事件 | `POST /v1/events/hold/release` | 解除 end-hold 定格（挂断视频通话） |
| 事件 | `POST /v1/events/preview` | 预览事件片段（允许跨时段，同托盘行为） |
| 通话 | `POST /v1/call/incoming` | 语义化来电：按当前昼夜自动解析并触发「接听」事件（v1.3） |
| 通话 | `POST /v1/call/ended` | 语义化挂断：幂等；解除定格并接播「回来」事件（v1.3） |
| 通话视频 | `/v1/call/video/*` | HAP 1.5.0 参考图、完整音视频预加载／明确起播、轮次取消及结束；[接口与采用状态](WORKBENCH-INTEGRATION.md)，HASHI 端尚未联调 |
| 状态 | `GET /v1/ready` | 轻量健康探测（v1.3） |
| 语音 | `GET /v1/voice` | 激活的 voice 及其声明 |
| 语音 | `PUT /v1/voice` | 切换 voice / 开关语音播放（`{"enabled": true|false}`） |
| 语音 | `POST /v1/voice/speak` | 播放语音回复：角色拾起手机，说话画面随语音长度循环贴合，说完放下手机 |
| 状态 | `GET /v1/status` | 心跳：phase / 形态 / 当前片段 / 引擎健康 / 运行时长 |
| 状态 | `GET /v1/clips` | 槽清单：`scene.*` / `event.*` / `voice.*` 当前解析结果 |
| 推送 | `WS /v1/ws` | HAP → 客户端的实时信号 |

### 4.4 关键请求 / 响应示例

**HASHI 实例绑定（v1.2）**

```http
PUT /v1/hashi
X-AP-Token: <token>
{"instance_id":"HASHI3","base_url":"http://127.0.0.1:18804"}
→ 200 {"configured":true,"instance_id":"HASHI3","base_url":"http://127.0.0.1:18804",
       "agent_routing_owner":"hashi"}

PUT /v1/hashi
{"instance_id":"","base_url":""}
→ 200 {"configured":false,"agent_routing_owner":"hashi"}
```

- 设置只接受完整的两字段组合、HTTP loopback origin 和合法实例标识符；不接受远端 URL、路径或部分绑定。
- HAP 托盘提供配置与清除入口，只保存一个实例绑定，不保存或猜测 Agent。未绑定时文字/PTT 明确失败。
- PTT 按下时冻结实例绑定并开始录制 16 kHz/16-bit/mono WAV；松开后检查 HASHI `/api/health` 的实例身份，再向 `/api/chat` 投递一次，载荷不含 Agent。
- HASHI 端再次校验 HAP token 与实例 ID，并从本实例的 `/agentpresence default <agent>` 配置选择 Agent；没有配置或 Agent 不可用时拒绝。它使用该代理由 HASHI 冻结的当前主会话与代次；语音复用既有 STT / Safe Voice / PAO 路径。Safe Voice 开启时先返回转写，HAP 提供发送、丢弃和保留并编辑，调用 `/api/agentpresence/voice-decision`；确认前无 Run，跨前端或跨会话的决定被拒绝。保留前先将文本保存为本机私有草稿；已有输入确认属于同一会话时合并，否则分别保留。重新启动可按原实例、会话及代次恢复，后续编辑发送时 HASHI 核对原会话仍为当前目标。保存失败时确认窗口保留转写，结果不明的写入不会自动重试。
- 对讲机平时使用 `WS_EX_NOACTIVATE`；用户明确打开文字框时临时解除并取得键盘焦点，关闭/发送后恢复。后台显示本身不得抢走当前应用的输入。

**形态与音量**

```http
PUT /v1/presence
X-AP-Token: <token>
{"form": "full", "display": "auto", "paused": false, "volume": 300}
→ 200 {"form": "full", "display": "\\\\.\\DISPLAY3", "paused": false, "volume": 300,
        "audio_output": {"mode": "auto", "device_id": "{0.0.0.00000000}.{40d972a0-...}",
                        "device_name": "3 - ASUS XG17A", "fallback": false}}
```

**快捷设置与画面可见性（v1.8.0）**

通讯器始终作为独立置顶工具窗口保留，包括 Pet、暂停及隐藏画面。当前普通文字／紧凑设置的默认尺寸为84×159 DIP，等于168×318设计坐标的一半；右键“对讲机尺寸”使用50%–200%滑块，100%为这版紧凑基准。AppSettings.DeviceSizePercent是唯一持久化偏好，旧配置缺省100，越界值限制到50–200；显示器DPI、系统文字大小与现有触控密度独立合成，不回写尺寸偏好。齿轮仍打开相邻300 DIP深色快捷面板。

麦克风待机不显示“按住说话”，键盘入口不显示“打字”；两者保留辅助功能名称与提示。电话／视频的圆形背景、悬停描边、按下和禁用状态均使用圆形模板，不绘制矩形底板。

键盘按钮打开独立侧向滑出输入栏，屏幕右侧空间不足时改向左侧；打开、关闭和提交不改变机身物理边界，缩放或拖动后侧栏跟随机身重新定位。输入栏保持可读文字大小，不随紧凑机身缩成难读的小字。原有草稿、确认投递、显式重试身份及Enter发送语义保留。错误与状态在同一侧栏完整换行并可滚动选择；已知失败不自动消失，普通进度／成功提示在8秒后收起，阅读期间暂停计时。只有用户明确展开输入才取得键盘焦点；被动状态显示不激活窗口。

面板以 HASHI 的 AP 专用控制投影为源，显示 Instance → HASHI Agent → Backend / Provider → Model → Effort。Agent 仍由 HASHI 路由所有者保存，与 HAP 角色包无关；HAP 不保存模型目录或另一套 Agent 配置。写入必须通过实际命令及持久化确认；接口不可用、忙碌、版本冲突、失败或结果不明均不得显示成功。接口与采用限制见 [集成契约](INTEGRATION-HASHI.md)。

`GET/PUT /v1/presence` 和 `presence.changed` 提供布尔字段 `companion_visible`，缺省保持兼容。隐藏仅停止画面展示及闲置视频，通讯器、网络、文字/PTT 和音频继续工作；隐藏语音使用无画面帧等待的音频路径，恢复不重播启动或入场。暂停与此字段独立；活动 AV 的音轨仍需解码，不承诺隐藏后所有 GPU 活动归零。可见性为本次进程状态，启动时默认显示。

**音频输出**

```http
PUT /v1/presence
{"audio_output_mode": "auto"}    # auto = 跟随 DC 所在屏的音箱（无音箱回落）；default = 保持系统默认
```

**昼夜时刻**

```http
PUT /v1/presence/schedule
{"day_start": "06:00", "night_start": "18:00", "sunset_duration_seconds": 120}
→ 200 {"day_start": "06:00", "night_start": "18:00", "sunset_duration_seconds": 120}
```

**外部触发（通用）**

```http
POST /v1/events/{id}/trigger
{"reason": "phone.call.incoming"}
→ 202 {"accepted": true, "event_id": "video_call_answer", "starts_in_ms": 150}
```

若事件不存在、未声明 `external` 或当前 phase 不匹配 → `409`。
打断规则：正在播事件时，按目标事件的 `interrupts` 决定立即上台或排队至播完。

**语义化通话控制（v1.4，推荐给接入方）**

接入方不必知道包的事件 id 与昼夜映射，直接表达「来电 / 挂断」：

```http
POST /v1/phone/start              # /phone：绑定 call_id、instance_id 的离场电话
POST /v1/phone/end                # /phone：只结束相同标识的电话并返回
POST /v1/call/incoming            # 兼容接口：按当前阶段触发离场接听动画
→ 202 {"accepted": true, "event_id": "video_call_answer_night", "phase": "night"}

POST /v1/call/ended              # 挂断：幂等，永远 200
→ 200 {"call_ended": true, "action": "released"}   # released | deferred | none
```

- `call/incoming`：日常或回来动画中可接受；回来动画中来电会立即结束回来动画并开始新的完整离场。离场中或已离席定格 → `409 call_in_progress`；日落过渡 → `409 phase_mismatch`；包未声明该时段接听事件 → `409 unavailable`；暂停中 → `409 paused`。
- `call/ended`：定格中 → 立即接播「回来」事件（`action=released`）；她还在离席路上 → 只登记待返回，离场动画继续完整播放，到达空椅末帧后自动接播回来动画（`action=deferred`）；无事可做 → `action=none`（幂等）。
- 离场动画一旦开始，不可被挂断、普通事件、昼夜切换或语音回复打断；回来动画可被新的 Call 或有效的 Voice Message 回复立即打断。
- 通用 `POST /v1/events/{id}/trigger` 仍保留，语义端点内部走同一触发管线。

**轻量健康探测（v1.3）**

```http
GET /v1/ready
→ 200 {"ready": true, "product": "AgentPresence", "version": "...", "phase": "night"}
```

**语音回复（v1.2）**

```http
POST /v1/voice/speak
X-AP-Token: <token>
{"audio_path": "C:\\agent\\tts\\reply_5s.mp3"}
→ 202 {"speak_id": "speak#7", "clip": "night", "duration_seconds": 5.02,
        "loop_from": 3.75, "loop_to": 9.0, "loop_count": 1, "playing": true}
```

- 也支持**原始音频上传**：请求体直接是音频字节、Content-Type 为 `audio/*`（mp3 / wav / m4a / ogg / webm / flac），落盘到本地 inbox 后播放。
- 到达即测长：`duration_seconds` 为实测音频长度；音频先完成解码；`audio_lead_seconds > 0` 时，在 intro 结束前相应秒数的实际呈帧起播，否则等说话循环首帧。`loop_count` 按扣除 intro 已播语音后的剩余时长计算，是首个说话段之后需要追加的循环圈数（能在首圈内说完即为 `0`）。
- 错误：`409 voice_disabled`（未启用）/ `409 hold_active`（她正在通话中）/ `409 phase_mismatch`（日落过渡期间）/ `409 unavailable`（当前包未声明该时段的 speak 片段）/ `404 audio_not_found` / `400 unsupported_audio`。
- 打断规则：新的 speak 立即替换在播的；事件（如来电）优先于语音，上台前先停止在播语音；有效的 Voice Message 回复可立即替换通话回来动画，但离场中或已离席时返回 `409 hold_active`；对讲机 / 打字不打断语音。v1.9.3 在通讯器增加仅播放期间显示的“停止播报”：立即停止当前声音和回复画面，恢复基础循环，不等待 outro；发出一次 `voice.ended`，`reason=interrupted`。该按钮只停止 HAP 本条播放，不取消 HASHI Run。

### 4.5 随机事件频率（接口形状）

```http
PUT /v1/events/frequency
{"preset": "low"}                       # 档位方式
{"preset": "custom", "probability": 0.08}         # 概率方式
{"preset": "custom", "mean_interval_minutes": 8}  # 平均间隔方式
```

语义见 §5。`probability` 与 `mean_interval_minutes` 是同一参数的两个表达，只接受其一。

### 4.7 音频输出路由（v1.1.1）

`audio_output_mode` 控制桌伴背景声从哪块屏出来：

| 模式 | 行为 |
|---|---|
| `auto` | 跟随 DC 当前所在显示器：该屏带音箱（Windows 有对应的数字音频端点）→ 声音切到该屏音箱；该屏无音箱 / 无匹配端点 → 回落用户原默认设备 |
| `default` | 始终使用系统默认设备，不做任何切换 |

实现说明（Windows 11 26H2 现状）：该版本已移除按应用音频路由接口（IAudioPolicyConfigFactory 未注册、IPolicyConfig10 不存在），且 WebView2/Chromium 不向页面暴露非默认输出设备，因此 `auto` 的落地机制是**系统默认端点切换 + 恢复**：启动时保存用户原默认设备，DC 位于带音箱屏时把系统默认切到该屏端点；DC 离开该屏 / 暂停 / 切换为 `default` / 退出时恢复原默认。切换只在路由变化时发生一次，不与用户的临时手动切换打架。显示器 ↔ 端点的匹配由 `Hashiko.Presence.AudioRouter`（MMDevices 注册表 + EDID 型号 token 匹配）完成；切换由 `Hashiko.Pipeline.AudioPolicy`（IPolicyConfig::SetDefaultEndpoint）执行。若未来系统恢复每应用路由能力，仅需替换引擎层 ApplySystemDefault 的落点。

### 4.6 WebSocket 推送事件目录

连接：`ws://127.0.0.1:7740/v1/ws`，可选过滤 `?events=event.*,device.*`（逗号分隔 glob）。服务端 30s 心跳 ping，客户端 60s 无 pong 即断开。

| 事件 | 载荷 | 含义 |
|---|---|---|
| `event.started` | `{event_id, kind, phase}` | 事件上台 |
| `event.ended` | `{event_id, reason: "completed"\|"interrupted"\|"hold"\|"failed"}` | 事件下台（agent 可接话的时机） |
| `event.hold_started` | `{event_id}` | end-hold 定格开始（她离席中，画面停在最后一帧） |
| `event.hold_released` | `{event_id}` | end-hold 定格解除（有回来片段则接播回来片段，否则回到基础循环） |
| `call.started` | `{event_id, phase}` | 语义化来电被接受、接听事件上台（v1.3） |
| `call.ended` | `{action: "released"\|"deferred"\|"none"}` | 语义化挂断已处理；`deferred` 表示等完整离场后自动回来（v1.4） |
| `phase.changed` | `{from, to}` | 昼夜切换（含日落过渡开始/结束） |
| `device.ptt_started` | `{interaction_id, target}` | 用户按住对讲机，目标已冻结并开始录音 |
| `device.ptt_stopped` | `{interaction_id, duration_ms}` | 用户松开对讲机，录音停止 |
| `device.recording_ready` | `{interaction_id, content_type, duration_ms, target}` | WAV 已封装，准备投递 HASHI |
| `device.text_submitted` | `{interaction_id, text, character_count, target}` | 用户文字已进入投递流程（保留 v1 的正文载荷） |
| `device.message_sent` | `{kind, interaction_id, request_id, session_id, run_id, target}` | HASHI 已接受文字或语音 |
| `device.message_confirmation_required` | `{kind, interaction_id, instance_id, pending_id}` | HASHI 已完成转写；HAP 正在显示明确的 Safe Voice 确认/丢弃选择，确认前无 Run |
| `device.message_discarded` | `{kind, interaction_id, instance_id, pending_id}` | 用户明确丢弃转写，没有准入 Run |
| `device.message_draft_kept` | `{kind, interaction_id, instance_id, session_id}` | HASHI 已确认保留，本机存在可编辑草稿，没有准入 Run |
| `device.message_failed` | `{kind, interaction_id?, error_code, outcome_unknown?, target?}` | 捕获、绑定、鉴权、路由或投递失败 |
| `hashi.binding_changed` | `{configured, instance_id, base_url}` | HAP 的唯一 HASHI 实例绑定已改变；Agent 仍由 HASHI 选择 |
| `agent.changed` | `{pack_id}` | 角色包切换完成 |
| `voice.started` | `{speak_id, clip, duration_seconds, loop_from, loop_to, loop_count}` | 语音回复上台（测量已完成） |
| `voice.ended` | `{speak_id, reason: "completed"\|"interrupted"\|"failed"}` | 语音回复下台（agent 可接话的时机） |
| `voice.changed` | `{enabled}` | 语音播放开关变化 |
| `presence.changed` | `{form, display}` | 形态 / 目标屏变化 |
| `audio.route_changed` | `{mode, display, device_id, device_name, fallback}` | 音频输出路由变化（跟随屏音箱 / 回落默认） |
| `schedule.changed` / `frequency.changed` / `volume.changed` | 对应新值 | 设置变化 |
| `health.degraded` | `{detail}` | 媒体栈/窗口异常降级（韧性层触发） |

### 4.7 「用户来电」完整闭环示例

```text
兼容客户端获知来电
   │  POST /v1/call/incoming
   │  WS → call.started {event_id, phase}
   ▼
AP 播放「接听」事件（背景音 150ms 淡出让位）
   │  WS → event.started {event_id:"video_call_answer_night"}
   ▼
片段播完冻结最后一帧（end_hold=true，画面停在空椅子）
   │  WS → event.ended {reason:"hold"} → event.hold_started
   ▼
通话结束，兼容客户端挂断
   │  POST /v1/call/ended
   │  WS → call.ended {action:"released"} → event.hold_released
   ▼
AP 接播「回来」事件（若包声明了 condition=call.hold_released 的片段）
   │  WS → event.started {event_id:"video_call_return_day"} → event.ended
   ▼
画面回到基础循环
   ▼
兼容客户端决定下一步（说话 / 提醒 / 什么都不做）
```

若挂断发生在接听片段尚未结束时，`call.ended {action:"deferred"}` 立即返回，但接听片段继续；只有 `event.hold_started` 证明完整离场后，回来片段才上台。回来片段播放途中，新的 `call/incoming` 或有效的 `/v1/voice/speak` 可以立即替换它。

两端都有回执，客户端无需轮询。

---

### 4.8 HASHI 用户消息反馈（1.9.1）

新增 `POST /v1/hashi/message-received` 和 `hashi.message_received` WS 回执，能力为 `hashi_message_received`。请求仅含绑定的 `instance_id` 和准入的 `request_id`；沿用本地 token，拒绝跨实例调用。优先按当前阶段解析 `hashi.message_received` 条件，缺省兼容 `device.text_submitted`，无需将素材声明为通用外部事件。此入口立即反馈新消息，绕开普通冷却，合并仍在播放的收到消息动作；通话、播报、暂停等状态返回明确的跳过结果，不延迟排队。进程内保留最近 512 条编号回执，持久化准入和重放由 HASHI 负责。完整状态、配置和采用边界见[集成契约 `3.6](INTEGRATION-HASHI.md#36-已接收用户消息的即时反馈hap-191)。

## 5. 随机事件频率语义

- **机会窗**：每 **60 秒**一次抽取，中签概率 `p`。
- 中签后：按当前时段的周期性事件池**权重**抽取具体事件，受各自 `cooldown_seconds` 约束；冷却未过的事件本轮跳过。
- 档位（预设旋钮，给普通用户）：

| 档位 | p / 机会窗 | 平均节奏（约） |
|---|---|---|
| `low` 低 | 5% | 20 分钟一次 |
| `medium` 中 | 15% | 6–7 分钟一次 |
| `high` 高 | 30% | 3 分钟一次 |
| `custom` 自定义 | 0.5%–100%（或平均间隔分钟数） | 完全自由（给 agent / 高级用户） |

- 规则约束：
  - 日落过渡期间**不抽**事件；
  - 条件触发（对讲机 / API）优先级高于周期抽取；`interrupts` 决定打断行为；
  - 事件上台期间背景音频让位（`duck_base=true` 全量生效），结束淡回。
- **兼容过渡**：当前引擎按 `min/max_interval_seconds` 随机 + 权重 + 冷却调度；P2 统一为概率窗语义后，`min/max_interval_seconds` 保留为单事件的调度边界字段，两种表达内部换算，旧包无需改动。

---

## 6. Voice 定义与语音回复（speak）

**声明与引擎分离（ap-voice/1.1）**：`voice.json` 定 `id / engine / params / lines`，不内置任何 TTS 引擎；语音由外部 agentic 系统（如 HASHI）产出。

**语音回复播放（v1.2 已落地）**：`POST /v1/voice/speak` 让 DC 成为语音消息的**一个播放接口**——同一段回复可以同时发给 Workbench、用户手机客户端和 DC，DC 只是多一个出口，互不影响（由调用方决定是否启用）。

- 视觉：当前时段的 `speak` 片段（§3.5）——0→`loop_from` 拾起手机；根据该片段的可选 `audio_lead_seconds`（默认 0）放行已解码语音；正数在 intro 结束前对应秒数的实际呈帧起播，0 则保持说话循环首帧门控；随后在 `loop_from`↔`loop_to` 循环说话，语音播完后接放下手机的收尾段；短语音在 intro 内结束时，先完成拿手机动作再收尾。
- 叙事约定（v1.3）：不设独立的「收到消息」入站视觉。语音到达 → 她拾起手机，叙事上就是「她在电脑屏幕上看见了消息，然后拿起手机回复」，`speak` 的 intro 段天然覆盖；第三方包无需为此准备额外素材。
- 声音：片段自带音轨**静音**；语音经 Web Audio 主增益链播放（用户音量与限幅生效），说话期间基础场景音（键盘声）完全让位（150ms 淡出/淡回）。
- 贴合算法：语音到达**立刻测长并解码 Z**（ffprobe，播放器内解码兜底），播放器以 `requestVideoFrameCallback` 和实际媒体时间触发起播，旧版 WebView2 回退到 `timeupdate` / `playing`。缺失、不合法提前量保持原说话首帧门控，有效提前量限制在 intro 内。额外循环圈数按剩余语音 R 计算：`max(0, ⌈R/(loop_to−loop_from)⌉−1)`。短语音保留完整抬手机动作；其余在语音结束时收尾。Hashiko 白天声明提前 3s，夜间保持 0（夜间拿手机动作更短，实拍证明提前 3s 会早于拿手机）。超过 `max_loop_seconds`（默认 600s）截断收尾。
- 中断：来电等事件上台前先停止在播语音（电话优先）；新语音替换在播的；PTT / 打字不打断。“停止播报”按钮与“打字”共用现有行，仅在本条语音回复或语音画面预览占用播放器时显示；点击同时停止音频和回复动作，正常结束、失败、切包等清理时自动收起。视频、图片与隐藏画面音频共用同一播放状态；真实通话仍使用原挂断入口。
- WS：`voice.started`（含实测时长与循环圈数）→ `voice.ended`。
- 开关：`PUT /v1/voice {"enabled": false}` 关闭播放（GET 回读），默认开启。
- 预览：托盘 / 对讲机 / 小窗按白天、夜间、语音回复（仅画面）、输入反馈、通话（仅画面）分类。周期动作仅归入前两类；日出归白天、日落归夜间。语音回复按昼夜提供完整画面演示，与真实 speak 共用管线。输入反馈只列出已接入的录音开始、文字发送；条件事件始终不参加随机调度，未来/未知 condition 不自动显示为用户菜单。
- 通话预览读取角色包现有 call 清单，按昼夜提供接听戴耳机、待命一遍、挂断回工作及完整流程（enter → idle 一遍 → exit）。本地预览独立于真实通话会话，不改变设备通话标志，不开麦、不调用生成服务、不接受生成回复；预览期间禁用其它预览，保留“停止预览”。结束/取消恢复原场景，暂停清理画面，真实通话可接管，迟到回调隔离。旧版离席来电接口保留，移出预览菜单。
- 诊断参数保留 `--speak-preview <day|night>`、`--speak-audio <path>`；新增 `--call-preview <day|night> [full|enter|idle|exit]`、`--call-preview-stop-after <seconds>`。菜单路径截图可用 `--device-menu-preview x,y --preview-menu-path "preview-call>preview-call:day"`，展开的仍是正式菜单对象。
- 未来接入点：TTS 产出后按上述形状调用即可；事件台词自动念读仍待接入（`lines` 已预留）。

## 7. 第三方兼容契约

1. **声明式、零代码**：包内只允许素材 + JSON；逻辑只能靠清单声明表达，天然无代码执行风险。
2. **schema 版本化**：所有 JSON 带 `schema` / `schema_version`；主版本不兼容 → 拒绝，次版本增量 → 兼容。未知字段忽略并记日志；必填缺失或非法 → 拒绝并给出原因。
3. **回退链兜底**：缺槽逐级回退（§2.2），第三方包可以「只做一部分」（如只换场景、复用基础包事件）。
4. **素材标准公开**：`docs/SOP-EventAssets.md` + 本规范 §3 = 完整的「角色包制作规范」；P3 交付 `scripts/validate_pack.py` 一键校验。
5. **扩展包**：`extends` 机制允许第三方「只给 Hashiko 加动作」，不动角色身份。
6. **能力协商**：`ap_version_min` + `GET /v1/capabilities` 让客户端和包声明各自能力，实现前向兼容。
7. **参考客户端**：`clients/ap_client.py`（纯标准库单文件）是接入方的可执行参考实现——token 解析、错误语义（fail-open）、WS 保活（自动回 pong）均已封装；HASHI FC 集成契约见 `docs/INTEGRATION-HASHI.md`；真机冒烟 `scripts/client_smoke_test.py`。

---

## 8. 现状 → 目标：迁移与路线图

### 8.1 现状映射

| 现状（feat/dc-companion-shell） | 目标落点 |
|---|---|
| `Hashiko.exe` | P1 更名 `AgentPresence.exe`，Hashiko 成为默认内置包 |
| `assets/hashiko/*.mp4` + `normalized/` | P1 迁移至 `packs/hashiko/scenes/` |
| `assets/hashiko/events/manifest.json`（`hashiko-events/1.3`） | P1 迁移为 `packs/hashiko/events/manifest.json`（`ap-events/1.0`，字段兼容，补 `external`） |
| `%APPDATA%\Hashiko\settings.json` | P1 迁移 `%APPDATA%\AgentPresence\settings.json`（自动搬运，旧目录保留只读） |
| 托盘 / 对讲机 / 小窗三处同一菜单 | v1.4.6 重排：场景预览单选组（当前项勾选）、随机事件按当前/其它时段分流、条件流程进「调试」子菜单、语音回复合并单行、新增「🎲 事件频率」子菜单（与 PUT /v1/events/frequency 同源）、「结束接听」覆盖整个通话生命周期、暂停/通话中禁用预览区 |
| EventScheduler（interval 随机 + 权重 + 冷却） | P2 统一为 §5 概率窗语义 |
| i18n `strings.json`、语音占位 | 并入 AgentContext（角色包可覆盖） |

### 8.2 路线图

| 阶段 | 内容 | 验收标准 |
|---|---|---|
| **P0（本次）** | 规范定稿：本 SPEC + README | 规范覆盖 pack / API / 频率 / voice / 兼容契约 |
| **P1 角色包化 ✅** | AgentContext 抽取、Hashiko 迁移为首个 pack、manifest 迁移为 ap-events/1.0、exe 更名 AgentPresence.exe、设置迁移 | 包目录可拔插；切换包不重启引擎；旧设置无感迁移 |
| **P2 API 服务端 ✅** | HTTP + WS 上线（18 端点 + 推送目录 + token 认证 + 概率窗频率） | 来电闭环示例全链路可脚本验证（scripts/api_smoke.ps1 + ws_test.ps1 全绿） |
| **P3 生态件 ✅** | `scripts/validate_pack.py` 校验器 + `docs/PACK-AUTHORING.md` 角色包制作文档 | 第三方包零文档也能做出合法包 |

### 8.3 变更记录

> v1.4.16 (2026-10-24) 启动和热切换角色包时，WebView 在 Matrix 第一帧真正绘制前保持隐藏，开场层先以不透明黑底封住旧合成帧；角色只在既定开场末段显现。移除角色包启动音乐声明与运行时播放入口，所有角色统一静音开场。

> v1.4.15 (2026-10-23) Hashiko 1.0.6 在启动动画后先播放对应昼夜的“微笑看镜头”，结束后进入正常循环。可选 `boot.greeting_day` / `boot.greeting_night` 引用同 phase 的单片 periodic 事件，复用文件与增益，禁止 loop/end_hold。问候只消费一次，不改变随机池；通话、语音、手动切换或停止可接管，旧回调不得恢复问候。缺失/非法声明或播放失败回落到循环。正常结束时保持微笑末帧，直到背景循环呈现真实首帧。开场音乐选曲与淡出节奏不变。验证见 启动微笑记录。

> v1.4.14 (2026-10-23) Hashiko 1.0.5 增加四个夜间 periodic 事件（害羞了、微笑看镜头、抛媚眼、照镜子），白天、夜间随机池各8项，条件动作单独保留。应用原生图标与系统托盘统一使用用户提供的耳机头像和同一多尺寸 ICO；去掉外侧留白，保留圆框与内底。素材视频编码保持不变；音频仅按保护区清理并封装。验证与运行版证据见 新增素材及图标记录。

> v1.4.13 (2026-10-23) 预览菜单固定为白天、夜间、条件动作三个同级类别，日落过渡归入夜间，移除“高级”。昼夜语音画面、通话演示和其它声明式条件动作集中分类；条件不限于语音，缺失触发条件的 conditional 声明拒绝加载，且不进入随机调度。三语菜单分类/交互、非语音条件扩展与随机排除的红绿验证，以及运行版验收见 菜单分类记录。

> v1.4.12 (2026-10-23) Full / Half 恢复真正壁纸层：只发送创建抬升层的 (0xD,1)，不再撤销；抬升桌面使用 Progman 下的 layered 宿主，明确位于图标下方。宿主不可用时隐藏并重试，移除带顶回退；wallcheck 检查实际层级、几何与恢复。新增 boot.music_night，Hashiko 夜间选取 The Late Shift 开头 19s，16.2–19s 淡出；白天保留 25s 方案。HASHI 放大、聚合放慢、完整驻留约 1.48s，视频约 8.65s 接管，缩短静态等待。源码、实拍、图标拖放及输出音频证据见 验收记录。

> v1.4.11 (2026-10-23) 恢复首次开场的 HASHI 字标：粒子模型在 fit() 前初始化，避免生成后清空。字标由有间距的字符组成，从代码雨聚拢；约 5.77–6.65s 完整停留，随后散开，6.60s 起衔接轮廓。使用较稳定的薄荷绿亮度，字标阶段减弱背景雨；字标日志包含粒子数量。首次启动、横竖屏 resize 与实际窗口画面验证见 字标修复记录。

> v1.4.10 (2026-10-23) 开场主题在 22.5–25s 淡出，落在约 24.99s 的自然弱点，避开后续新乐句；Hashiko 白天语音按片段声明提前 3s，夜间实拍不适合统一提前，保留原门控。起播依媒体呈帧，不使用墙钟延时；短语音、取消、替换和循环次数均适配。见 时序修复记录。

> v1.4.9 (2026-10-23) 场景选择与当前时段动作预览分开，当前项禁用；语音演示、其它时段素材、日落过渡和模拟来电移入高级，重复对讲机/打字演示移除。音频输出显示实际端点与 Windows 音量，应用音量独立标注；修复回落名称及默认设备变化后的菜单刷新。日夜音轨按去直流后的可听能量校准（40 Hz 高通，约 -41 dBFS），视频包哈希和片长保持一致。normalize_scene_audio.py 默认检查，显式 --apply 才备份并验证后替换。菜单及音轨均记录修复前失败、修复后通过；运行采用与物理听感另列证据。 通话入口立即刷新菜单，托盘/对讲机统一走 EndCall，提前挂断保留完整离席和返回，返回期间继续禁用预览；验证与限制见 修复记录。
>
> v1.4.8 (2026-10-22) 启动音乐淡出窗口调整：由「结尾 10 秒线性淡出」改为「固定 28 秒触发、固定 3 秒淡出」（总长约 31 秒）；波形分析显示 39–49s 为全曲最强段落，旧方案在高潮中被硬淡出，新方案在 B 段收尾自然退场；音频文件不动，仅 player.html 播放逻辑调整。
> v1.4.7 (2026-10-21) 音频回落加固：用户原始默认端点持久化到 settings.json（AudioOriginalDefaultId/Name），启动优先采用持久化值并校验端点仍在线（被强杀会话不再污染下次捕获）；回落到默认时若系统默认既不是本程序切走的目标、也不是保存的原始值，判定为用户手动改选——采用为新原始值并持久化，绝不与用户操作打架；AudioRouter 增加 IsActiveEndpoint、PlaybackEngine 公开 SystemDefaultSwitched/AudioEndpointId；修正「系统默认永不被改动」的过时注释（26H2 下跟随=切换系统默认，回落/暂停/退出恢复）。
> v1.4.6 (2026-10-21) 托盘菜单重排：清理无效/重复项——场景预览改单选组（当前项勾选，「恢复自动」独立项删除）；事件预览只列 periodic 随机事件并按当前/其它时段分流，条件流程（对讲机/文字/来电）移入「调试」子菜单（call.hold_released 回来片段不再单独预览，即「结束接听」）；语音回复预览合并为单行按当前时段选片；新增「🎲 事件频率」子菜单（低 5%/中 15%/高 30%/自定义 0.5–100% 滑块，与 PUT /v1/events/frequency 同一设置源实时互相同步）；对讲机项改动作标签（隐藏/显示），小窗形态显示「对讲机（小窗内置）」并禁用；「📞 结束接听」覆盖整个通话生命周期（离席/定格/返回）；暂停或通话中禁用整个预览区；标题行加「通话中」标记；HASHI 实例菜单下移至语言之后。
> v1.4.4 (2026-10-21) 启动体验落地：player.html 内建「拨号接入 Matrix」开场（0-2s 终端 / 2-5.5s 代码雨 / 5.5-7s 母图轮廓 / 7-8.5s 色注入 / 8.5s+ 零闪烁视频接管，rVFC 首帧确认后才隐去母图）；母图=循环视频首帧（scenes/*.png 按此重新生成），接管实测 MAD≈4.3 / PSNR≈27 dB（1/4 采样）。§4 无缝昼夜溶解未实施：实测 day/night 母图不共姿态（PSNR≈9 dB），与 18:00 sunset 过渡视频共存判断不成立，保留现有 sunset 机制。

> v1.4.5 (2026-10-21) 启动音乐与开场视觉 v2：pack.json 可选 `boot.music`（随开场动画起播、零闪烁接管后仍持续、结尾 10 秒线性淡出、走主音量增益链）；开场视觉同步 bootlab v2（终端字号随屏缩放并延长驻留、代码雨短拖尾留白、HASHI 高分辨率粒子字标、boot 层透明 + scrim、母图 7.7–8.85s 渐显、高光扫过、徽标 `AGENT HASHIKO`）；基础循环在开场结束前保持隐藏，仅在 handover（首帧呈现确认）后起播，避免与开场冲突。

| 版本 | 日期 | 说明 |
|---|---|---|
| v1.4.3 | 2026-10-21 | 对讲机圆键交互加固：圆面与图标统一为一个命中区域，首次按下即触发 PTT；移入时立即以亮色描边、填充与光晕提示可点击，通话中的挂断态同样适用 |
| v1.4.2 | 2026-10-21 | Windows 输入法兼容：发布包启用完整 globalization 数据，中文等非英语键盘布局聚焦文字框时不再因 `CultureNotFoundException` 终止进程；`--selfcheck` 增加中文输入文化验证 |
| v1.4.1 | 2026-10-21 | AP 入站加固：文字框仅在用户展开时临时取得焦点；PTT Safe Voice 返回转写并在 AP 明确确认/丢弃，同 Session 决定后才准入；HASHI 错误码不再被通用失败隐藏 |
| v1.4 | 2026-10-21 | 通话动画四态生命周期：离场一旦开始必须完整播放；提前挂断返回 `deferred` 并在空椅末帧后自动回来；回来不受普通事件冷却限制，可被新 Call 或 Voice Message 回复抢占；返回失败与中断均清理状态；新增 `early`、`reentry` 真机回归与纯状态机测试 |
| v1.3.2 | 2026-10-21 | 语音回复同步校正：音频提前解码但不抢播，以说话循环首帧（手机完全遮住嘴）作为放音门；优先使用合成器呈帧回调，兼容旧 WebView2 的 `playing` 回退 |
| v1.3.1 | 2026-10-20 | 官方 Python 参考客户端 `clients/ap_client.py`（零依赖）+ `clients/README.md`；HASHI FC 集成文档 `docs/INTEGRATION-HASHI.md`（端点注册 / 来电通知 / 语音镜像 / owner 开关，fail-open 契约与验收清单）；真机冒烟测试 `scripts/client_smoke_test.py`（basic / hold / finish） |
| v1.3 | 2026-10-20 | 语义化通话控制：`POST /v1/call/incoming`（按昼夜自动解析接听事件）、`POST /v1/call/ended`（幂等挂断：定格→回来事件 / 接听中→取消 / 无事→none）；`GET /v1/ready` 轻量健康探测；WS `call.started` / `call.ended`；capabilities `call_control`；speak 叙事约定（拾起手机=看见消息，不设独立入站视觉） |
| v1.2.1 | 2026-10-20 | 语音回复视觉预览：托盘「预览」菜单新增白天/夜晚「语音回复演示」（无语音，intro→loop 一圈→outro，与 speak 同管线），诊断参数 `--speak-preview` |
| v1.1.1 | 2026-10-20 | 音频输出路由：`audio_output_mode`（auto/default）、`audio_output` 状态对象、WS `audio.route_changed`；AudioRouter（MMDevices 注册表 + EDID 匹配）+ AudioPolicy（系统默认切换与恢复）落地 |
| v1.1 | 2026-10-20 | P1/P2/P3 落地：Agent Pack（packs/，ap-pack/1）、API v1（127.0.0.1:7740，HTTP+WS，token）、60s 概率窗频率、`validate_pack.py`、`PACK-AUTHORING.md`；exe 更名 `AgentPresence.exe`、设置迁移 `%APPDATA%\AgentPresence` |
| v1.0 | 2026-10-20 | 初版定稿：产品定位、pack v1、API v1、频率语义、voice、兼容契约、迁移路线 |

## 9. 变更记录

- 2026-10-25 · 1.9.0：新增原生 image_sequence 媒体模式、ap-pack/2 与 ap-frames/1、PNG 时序与图片事件、独立声音、可见图片语音、缓存预算、兼容性校验及 Kai 四槽位 P0。
- 2026-10-25 · 1.8.1：修复开场/入场期间隐藏后基础视频仍不可见；恢复时重新应用当前场景的显示和播放状态。读取失败提示与设置写入失败分离：成功读取自动清除旧连接错误，失败写入仍需明确确认；补充真实 WebView 画面帧和原生面板故障恢复验收。
- 2026-10-25 · 1.8.0：增加按需展开的快捷控制面板，复用 HASHI 路由、动态能力目录和既有设置命令；独立 companion_visible 画面开关；通讯器在所有形态、暂停和隐藏时继续置顶。HASHI Functions 运行采用与原生验收单独记录。
- 2026-10-25 · 1.7.3：按品牌规范 v1.1 统一本地化产品名称、模式与文档；启动提示改为启动中；程序、窗口、托盘、快捷方式与通知使用同一图标。安装语言固定 Windows 应用身份与快捷方式，运行时界面语言独立；现有 API、配置及播放行为不变。

- 2026-10-23 · 1.6.2：角色包新增 location；启动节点按当前身份更新，缺省回落 PLANET_EARTH；角色信息 API 提供 location，制作配方及 SOP 同步地点声明。

- 2026-10-23 · 1.6.1：启动动画改为读取当前角色的本地化名称；换包与实时语言切换同步更新铭牌，菜单和角色信息使用同一 name.zh / name.en / name.ja。

- 2026-10-23 · 1.6.0：增加独立 simple 角色包、Lily 素材、简化模式菜单、跨模式热切换隔离与制作 SOP；完整 Hashiko 包保留昼夜模式。
