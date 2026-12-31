# HASHI Agent Presence（HAP）· HASHI 桌伴 · ハシトモ

**让 AI 伙伴来到你身边。**

HASHI 桌伴（HAP）是 HASHI 生态中由角色包驱动的可视化 AI 陪伴系统。通过动态角色、互动场景、语音交流与情境动作，让 AI 智能体自然地融入日常生活。它以独立 Windows 程序运行，并通过本地 HTTP + WebSocket API 连接 HASHI 或兼容客户端；没有正在进行的对话时，也能持续提供动画陪伴。

**English — Your AI companion, brought to life.** HASHI Agent Presence (HAP) brings AI agents to life through animated characters, interactive scenes, voice conversations, and contextual behaviours. Character packages range from timeless ambient companions to immersive environments with day–night transitions.

**日本語 — AIの仲間が、もっと身近に。** ハシトモ（HAP）は、キャラクターパッケージを中心とした、視覚的なAIコンパニオンシステムです。昼夜の変化を伴う本格的なシーンから、時間に依存しないシンプルな演出まで対応します。

**[v1.10.0](docs/RELEASE_NOTES_v1.10.0.md) · Windows x64 · 源码发行 / Source release**

本版新增悬浮字幕控制条。鼠标移入字幕区域即可显示控件，空闲后字幕会淡出。官方名称、三语术语与界面规则见 [品牌规范 v1.1](docs/BRANDING.md)。

## HASHI Suite

**An open-source ecosystem for human–AI collaboration.**

HASHI Suite brings together five independently maintained projects. People and
AI agents can work in a shared environment while retaining control over their
own tools, data and infrastructure.

| Project | Role | Licence |
| --- | --- | --- |
| [HASHI](https://github.com/Bazza1982/HASHI) | Local-first Agent runtime, engine integration and event-driven orchestration | MIT |
| [HASHI Workbench](https://github.com/Bazza1982/hashi-workbench) | Desktop and web workspace for interacting with and managing HASHI Agents | AGPL-3.0-only or optional commercial licence |
| [HASHI Whiteboard](https://github.com/Bazza1982/Hashi_whiteboard) | Shared task ownership, coordination and handoffs for people and AI agents | MIT |
| [HASHI Agent Presence](https://github.com/Bazza1982/hashi-agent-presence) | Optional local Windows desktop companion and character-based experience | MIT for original software. Separate character asset terms |
| [HASHI Sidecar](https://github.com/Bazza1982/Hashi-Sidecar) | Optional standalone Windows System Service (Session 0) bridge for coordinating authorized user-account and elevated administrator tasks | UNLICENSED (public source) |

Start with HASHI for Agent execution or Whiteboard for standalone team
coordination. Workbench is an independently maintained client; Agent Presence
and Sidecar are optional (Sidecar is for Windows System Service deployments that
need explicit Session 0 to user/administrator task routing). Each project has its
own installation instructions, release
status, licence and third-party notices. Source availability follows each
repository's current publication status.

The Suite does not include separately distributed companion services or
products, including Hub, SOK and Compute. Those products have their own terms.
They are not part of this open-source commitment.

Contributions, reproducible bug reports and documentation improvements are
welcome through the relevant project's GitHub Issues and pull requests.
See [Contributing](CONTRIBUTING.md) for project-specific guidance.

## Code and media licensing / 代码与素材授权

The original software is available under the [MIT License](LICENSE). Barry Li grants public redistribution permission for his original assets in the six showcase packs below. See [asset licences](ASSET_LICENSES.md) for attribution, third-party terms and custom packs, and [third-party notices](THIRD_PARTY_NOTICES.md) for software dependencies.

## Showcase packs

| Pack | What it demonstrates |
| --- | --- |
| **Hashiko** | The full showcase, including day/night scenes and transitions. |
| **Lily** | A full animation showcase in a fixed scene, without a day/night cycle. |
| **Apty** | A simplified video showcase with a fixed scene. |
| **Pudding** | A simplified video showcase featuring an orange and white cat. |
| **Kai** | A simplified showcase driven by PNG frame sequences. |
| **Ellie** | A simplified showcase driven by PNG frame sequences. |

Install Git LFS before cloning. The Windows build embeds an icon stored in Git LFS, even when you run without character packs. A full checkout downloads about 407 MiB of LFS objects. Private packs are excluded. See the [Windows quick start](docs/RELEASE_NOTES_v1.10.0.md#windows-quick-start).

### Design your own pack

1. Choose a unique pack ID and design a character using media you have permission to use. Start with a single fixed scene and one idle loop.
2. Create `pack.json` following the [pack authoring guide](docs/PACK-AUTHORING.md). Describe the scene and choose video or an image sequence. Add animation events, timing, optional audio or day/night scenes as your design calls for them.
3. Run `python -B scripts/validate_pack.py packs/my-companion` for a project-local example. Reopen Agent Presence to discover the pack and preview the animations. Record the asset sources and your sharing terms before distributing it.

The format supports simple companions and richer animation setups. Start small with the [fixed-scene video guide](docs/SOP-SimpleCharacterPacks.md) or the [image-sequence guide](docs/SOP-ImageSequencePacks.md).

## 两种运行模式

| 模式 | 内容 |
|---|---|
| Full Mode / 完整版 / フルモード | 随时间变化的白天与夜间场景、自动或手动日夜选择、过渡动画、基础循环、随机事件及角色专属互动 |
| Simple Mode / 简化版 / シンプルモード | 不依赖时间的场景、基础循环、随机事件与交互动画，配置与播放要求较少 |

两种模式属于同一 HAP 产品；可用功能由所选角色包和运行时能力决定。角色包是身份、外观、环境、动画与行为的主要单位。衣着变化属于角色素材，不是独立的产品级服装系统。

## 媒体模式

`kind` 决定场景组织，`media_mode` 决定播放方式。既有包缺省为 `video`；图片驱动角色包（Frame Pack）使用 `image_sequence`，直接呈现 PNG、逐帧停留与可选独立音效，无需制作完整视频或转换成 MP4。图片便于制作、替换和调整节奏，适合定格风格；连续动作和细腻表情通常不如完整视频角色包，资源占用仍取决于分辨率和独立图片数量。

从零开始请看 [图片包制作、配置与部署指南](docs/SOP-ImageSequencePacks.md)：包含素材盘点、局部合成与呼吸处理、最小可加载 JSON、随机动作、音频、电话、校验、安装更新和回退。HAP 1.9.0 的图片 v1 限独立 `kind: simple` 固定场景，可使用全屏、半屏或小窗显示；完整昼夜视频包继续保留。

首版支持独立 simple 固定场景、图片事件、问候及可见画面时的独立回复音频。Kai（凯 / カイ）1.1.0 增加局部肩胸呼吸、视线变化、四项随机小动作和室内底噪；暂无通讯图组。

Ellie（艾莉 / エリー）使用同一图片模式，提供呼吸眨眼待机、八组随机动作、启动挥手、随真实音频播放的语音表情、电话聆听保持与输入反馈。素材中的视频通话近景保留作参考，当前图片视频通话协议尚未接入。

## 公开与私人角色包

角色包可在本机使用。分发前确认许可并检查私有标记、Git 忽略规则与索引。公开发行不能沿用原私有仓库历史。见[角色包分发指南](docs/PACK-DISTRIBUTION.md)。

## 三种显示形态

| 形态 | 表现 |
|---|---|
| 全屏 Fullscreen（form=full） | 铺满目标屏工作区，让出任务栏；画面位于桌面图标下方，可配合悬浮对讲机 |
| 半屏 Half（form=half） | 占右侧一半，左侧保留桌面，可配合悬浮对讲机 |
| 小窗 Pet（form=pet） | 可拖动、置顶的悬浮小窗；独立通讯器继续常驻 |

显示形态与“完整版 / 简化版”是不同概念。显示器、DPI、分辨率或任务栏变化后会重新定位；桌面宿主不可用时隐藏并重试，不回退成遮挡图标的普通全屏窗口。

## 构建、安装与启动

源码构建需要 Windows x64、Git、Git LFS 和 .NET 10 SDK。运行时需要 WebView2 Runtime。程序图标也由 Git LFS 管理，即使只用通讯器也要下载图标。完整媒体与图标约 407 MiB。

首次使用时，在 PowerShell 中运行以下命令。已有仓库可直接进入项目根目录，从 `git lfs pull` 开始。构建脚本会在项目工具目录和 PATH 中查找 .NET 10 SDK，也可以通过 `-Dotnet` 指定便携版 `dotnet.exe`。

~~~powershell
git lfs install
git clone https://github.com/Bazza1982/hashi-agent-presence.git
cd hashi-agent-presence
git lfs pull
git lfs fsck
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
powershell -ExecutionPolicy Bypass -File scripts\Install-Branding.ps1 -Language zh
dist\AgentPresence.exe
~~~

安装语言可选 zh / en / ja。安装脚本为已有发布目录注册统一图标和 Windows 应用身份，并生成桌面与开始菜单快捷方式；不会启动、停止程序或改动角色与播放设置。对应快捷方式名称为 **HASHI 桌伴 / HASHI Agent Presence / ハシトモ**。桌面快捷方式保留现有“打开或重启”行为；开始菜单直接打开正式程序。

安装语言写入 dist\hap-installation.json：快捷方式及 Windows 通知来源名称固定为该语言。以后运行安装脚本而不传 -Language 会保留原选择；显式指定另一语言才更新。程序内菜单、托盘提示及启动动画标题独立跟随界面语言，运行时切换语言不会重命名快捷方式。

启动通知显示“启动中…”，随后完成启动动画、固定入场动画，再进入正常循环。EXE、窗口、托盘、快捷方式及通知来源共用同一个多尺寸图标。API、程序文件名和数据路径保留既有 AgentPresence 标识，以兼容已有客户端。

如只需通讯器、不加载角色包，可使用 `dist\AgentPresence.exe --base-only`。本机应用包安装、更新与回退见 [独立运行时](docs/WORKBENCH-INTEGRATION.md#captions-desktop-lifetime-and-standalone-runtime-2026-11-05)。

## 角色包与播放

- 本次公开源码计划包含六个示范包。Hashiko 是带昼夜交替的完整示范包，Lily 是不带昼夜交替的完整动画包。Apty、Pudding、Kai、Ellie 是简化示范包。包格式支持自定义角色、场景与动画配置，见[角色包创作指南](docs/PACK-AUTHORING.md)。
- 包放在 packs\ 或 %APPDATA%\AgentPresence\packs\；同 id 的用户包可覆盖内置包。角色包只含声明和素材，不执行代码。
- 已发现的角色可通过托盘“角色包”或 POST /v1/agent/activate 热切换，播放引擎不重启。新增包或修改包清单后，需正常退出并重开 HAP，重新扫描与加载；具体安装、同 id 覆盖及回退见图片包指南。简化版只解析本角色的素材，不借用默认角色的视觉资产。
- 启动入场由包内 boot.greeting_day、greeting_night 或 greeting_simple 配置。启动或切换到带入场动画的角色时先播放一次。
- 预览按能力提供普通循环、随机事件、语音回复、输入反馈、视频通话 /call 和离场电话 /phone；没有素材的空分类不显示。普通循环单次预览后恢复自动播放。
- 完整版的事件按昼夜区分；简化版使用 simple 阶段，不随日程切换。随机事件每 60 秒按概率抽取并受权重、冷却限制；条件事件不参加随机池。
- 布丁是橘白猫，提供睡觉场景、打招呼随机动作和走近镜头的视频通话画面；打招呼也作为首次入场问候。暂不含 phone 离场或独立回复动画。HAP 1.8.1 显示画面时的回复语音需要专用 speak 素材，布丁目前缺省；隐藏画面时沿用音频直放。
- /call 使用当前角色机位与 VideoTTS；/phone 播放离场、空位保持或包声明的循环、挂断返回。两种模式互斥。离场已开始时完整播完，提前挂断登记后延迟到空位再返回。
- 语音、通话及电话预览只播放本地画面，不启动真实通话、麦克风或生成服务。

## 交互、菜单与音频

- 对讲机按住圆键录音（PTT）；松开后送往唯一绑定的 HASHI 实例。Safe Voice 开启时先显示转写，确认前不会提交任务。可发送、丢弃或保留为草稿；“已保存的草稿”重开后也能离线查看与编辑。发送仍需连上该本机 HASHI 实例，并验证原会话是当前目标；不自动转投另一会话或重发不确定的提交。
- 点击键盘图标，从机身侧面滑出独立文字输入栏；Enter 或“发送”投递，草稿在收起后保留。只有明确输入时才取得键盘焦点，机身位置和高度保持稳定。Agent 由目标 HASHI 实例选择。
- 语音回复播放时，键盘图标旁显示“停止播报”；点击立即停止本条声音与回复动作，恢复待机，不等待收尾动画。正常结束、失败或停止后自动收起，不增加通讯器尺寸；隐藏桌伴时仍可停止音频。
- 新通讯器在普通文字／紧凑设置下默认 84×159 DIP，宽高为原机身的一半。右键“对讲机尺寸”提供50%–200%滑块，100%为这版紧凑基准，调整即时生效并保存；系统文字放大和触控密度继续独立生效。绿色麦克风键右侧排列蓝色电话／紫色视频小圆键，按钮仅用图标，名称保留在提示及辅助功能中；通话入口按真实 Workbench 桥接能力启用。始终位于普通桌面的置顶窗口层；Full、Half、Pet、暂停或隐藏桌伴均保留通讯器。Windows 安全桌面等系统层不在普通应用的置顶范围。
- 错误与状态在相邻的可换行、可滚动面板完整显示，不再压入单行机身标签；错误保持至关闭或被新消息替换，普通进度／成功提示自动收起，鼠标阅读期间暂停自动收起。
- 右键菜单的“打开 Workbench”是本机入口。选定 Workbench 的 `.exe` 或 `.lnk` 后，绑定的 HASHI 离线时也可启动桌面程序；有同实例的上次导航目标可尝试返回，但不代表当前主会话已经核实。通话仍需实时验证 HASHI 目标并获得 Workbench 回执；存在多个同实例桌面连接时不会自动选择。
- HAP 启动时扫描本机 HASHI 实例，也可在齿轮面板主动扫描并切换。探测只走本机 loopback，不要求 `shared_token`；能发现实例不等于已配置默认 Agent 或可以发送。已发现的当前绑定不会被扫描替换，手动选择优先。完整边界见 [HASHI 集成](docs/INTEGRATION-HASHI.md#35-hap-文字--ptt-入站与默认-agent)。
- 齿轮打开独立的 300 DIP 深色快捷面板，显示真实 Instance、HASHI Agent、Backend / Provider、Model、Effort；再次点击齿轮或点击外部关闭。它复用 HASHI 的路由、有效能力目录与设置命令，不管理第二份配置。HASHI 端必须采用对应 Functions 接口；未提供时明确提示且禁用相关设置。
- “隐藏桌伴”仅隐藏画面并暂停闲置视频渲染，保留通讯器、连接和声音；“显示桌伴”恢复。它与暂停、黑屏和退出不同，托盘同名入口使用同一状态。
- 托盘、对讲机、小窗共用一份上下文菜单，提供播放、显示形态、屏幕、角色包、场景、预览、随机频率、应用音量、音频输出、语言和 HASHI 实例控制。
- 语言支持自动（跟随 Windows UI 语言）、中文、English、日本語。角色包可以扩展角色文案，产品名称始终使用官方三语名称。
- 应用音量为 0–400%（新配置默认 300%，带限幅器），与 Windows 端点音量独立。支持自动跟随显示器音箱或系统默认设备。
- 本机自动路由通过切换系统默认音频端点实现；暂停、退出或离开对应显示器时恢复先前默认设备。菜单读取系统音量，不代替系统音量设置。
- 随机频率：低 5%（平均约20分钟）、中 15%（约6–7分钟）、高 30%（约3分钟），也支持自定义概率或平均间隔。

随机事件保留适当动作音效并在播放时淡出基础音轨；语音回复及通话视觉素材使用数字静音以避免与客户端音频叠播。制作与听感验收要求见素材 SOP。

## 本地 API 与兼容性

默认监听 127.0.0.1:7740。首次运行生成 %APPDATA%\AgentPresence\ap-token；请求使用 X-AP-Token 头，WebSocket 使用 token 查询参数。不要将 token 放入日志、截图或公开文档。

| 分组 | 主要端点 |
|---|---|
| 能力与状态 | GET /v1/capabilities · GET /v1/status · GET /v1/ready · GET /v1/clips |
| 角色包 | GET /v1/agent · GET /v1/agent/packs · POST /v1/agent/activate |
| HASHI 绑定 | GET/PUT /v1/hashi |
| 呈现与日程 | GET/PUT /v1/presence · GET/PUT /v1/presence/schedule |
| 事件 | GET /v1/events · GET/PUT /v1/events/frequency · POST /v1/events/{id}/trigger · POST /v1/events/preview |
| 语音回复 | GET/PUT /v1/voice · POST /v1/voice/speak |
| 视频通话 | POST /v1/call/incoming · POST /v1/call/ended |
| 离场电话 | POST /v1/phone/start · POST /v1/phone/end |
| 推送 | WS /v1/ws，支持事件过滤与心跳 |

使用官方 [Python 客户端](clients/README.md) 可自动读取本机凭据并处理 API / WebSocket 语义。所有路径、AgentPresence 类名、product 字段、ap-pack/1 等 schema、配置与兼容标识继续保留，品牌缩写统一写 HAP。

设置文件为 %APPDATA%\AgentPresence\settings.json；日志为 %APPDATA%\AgentPresence\logs\agentpresence.log。旧 %APPDATA%\Hashiko 设置仍按现有逻辑迁移。

## 检查与诊断

~~~powershell
dist\AgentPresence.exe --selfcheck
dist\AgentPresence.exe --lang-test
dist\AgentPresence.exe --menu-dump --lang zh
dist\AgentPresence.exe --wallcheck
python scripts\validate_pack.py packs\hashiko
python -B scripts\pack_distribution.py check
~~~

自检的素材瞬态声音 WARN 需要结合实际试听判断；不能为消除启发式提示破坏动作音效。

## 文档与开发入口

桌面整合的当前检查点、验证范围及剩余事项见 [Workbench 整合](docs/WORKBENCH-INTEGRATION.md)。

| 文档 | 内容 |
|---|---|
| [品牌与命名规范](docs/BRANDING.md) | 官方名称、标语、模式、三语术语、安装语言与图标 |
| [产品与技术规范](docs/SPEC-AgentPresence.md) | 角色包、API、播放生命周期、兼容契约 |
| [角色包制作规范](docs/PACK-AUTHORING.md) | 包结构、字段、校验与常见问题 |
| [公开与私人角色包](docs/PACK-DISTRIBUTION.md) | 本机标记、Git 隔离、公开导出与历史范围 |
| [图片包制作、配置与部署](docs/SOP-ImageSequencePacks.md) | PNG 素材处理、时序与事件 JSON、独立声音、能力边界、安装及回退 |
| [简化视频角色包 SOP](docs/SOP-SimpleCharacterPacks.md) | 固定视频场景、随机动作、回复及通话素材制作 |
| [事件素材 SOP](docs/SOP-EventAssets.md) | 抽帧、音频处理、清单登记与原生验证 |
| [HASHI 集成](docs/INTEGRATION-HASHI.md) | 实例绑定、交互、通话与语音联动 |
| [Python 客户端](clients/README.md) | API 参考客户端与使用示例 |

src\Hashiko\ 保留兼容工程命名；Pipeline 负责播放，Presence 负责窗口、交互与调度，Packs 负责角色包，Api 负责本地接口，Branding 负责产品和 Windows 应用身份。

桌面组件包括小蕾背景电视及小能左窗的日期、时间、农历与天气组件，以及右键“画中画”的开关、内容选择和“位置与天气…”入口。显示语言跟随现有中／英／日设置，农历只在中文界面显示，英文和日文隐藏；Windows 定位与可选 IP 大致定位均由用户主动选择并经过系统授权，按返回坐标和当地时区查询天气，标注实际报告精度或近似来源。坐标、IP 和当前位置天气缓存保留在内存。电视保留原片玻璃和反光，左窗投影自动匹配日夜基础镜头，其他镜头中隐藏。“系统资源”内容显示整机 CPU、RAM、GPU、VRAM、磁盘活动／读写和 Wi-Fi／以太网吞吐，复用同一位置并与时间天气互斥；仅在可见时采样，多设备轮换，未知或过期数据明确留空。

没有定制图层的角色包自动使用通用画中画，复用相同组件和数据，支持实底／透明背景、顶部把手拖动、位置记忆及重置；小能和小蕾继续优先使用定制图层。通用画中画位于桌面图标和应用窗口下方，不抢焦点；通用角色未设置天气位置时显示本机时间与待设置提示。
