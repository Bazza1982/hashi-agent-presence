# HASHI FC ↔ HAP 集成契约（v1.3）

> 产品名称与三语术语以[品牌规范 v1.1](BRANDING.md)为准。HAP 是 HASHI 生态中的独立运行程序；代码、API 和文件中的 AgentPresence / AP 兼容标识保留。

> 2026-10-21：HASHI3 与 AgentPresence 两端已经按本契约实现。egress
> 镜像保持 fail-open；文字/PTT ingress 独立实行 token、实例与默认 Agent
> 的 fail-closed 边界。

> `/call` 使用 HAP 视觉素材与 VideoTTS 的设计见 [DESIGN-CALL-VIDEOTTS.md](WORKBENCH-INTEGRATION.md)。HAP 1.5.1 与 HASHI3 候选通话逻辑已完成昼夜真实新生成及 HAP 音画交接；外部 Call Window 接管和完整用户通话仍待验收。接口及证据边界见 [IMPLEMENTATION-CALL-VIDEOTTS-AP.md](WORKBENCH-INTEGRATION.md)。下文保留未协商 AV 模式时的既有接口与镜像行为。

HAP 1.6.0 起支持独立简化角色包。Lily 的状态与通话视觉上下文使用 `phase: "simple"`，`GET /v1/clips` 只提供 `scenes.simple`；客户端应透传 HAP 的阶段值。语音画面来自 `speak.simple`，VideoTTS 参考图仍由 HAP 导出，音色仍由 HASHI 选择。本轮仅验证 Lily 的 HAP 素材和接收端，不改变上文完整 `/call` 的验收边界。简化包制作见 [SOP-SimpleCharacterPacks.md](SOP-SimpleCharacterPacks.md)。

## 1. 目标

让 HASHI 把 AgentPresence（桌伴）当作一个**双向本地 Frontend Connector**：

1. **通话联动**：`/call` 使用 VideoTTS 与 HAP 视频机位；`/phone` 使用语音电话，
   桌伴离席接听（空椅保持），挂断后走回座位。
2. **语音消息镜像**：agent 的语音回复同时发给 Workbench / 手机客户端 / 桌伴，
   桌伴只做「多出来的一个播放出口」，互不影响。
3. **任何环节失败都不影响 HASHI 主业务**（fail-open）。
4. **文字/PTT 入站**：HAP 只向一个明确绑定的 HASHI 实例与默认 Agent
   发送；未绑定、实例不符、Agent 离线或 token 错误时不准入。

## 2. 前置条件（AgentPresence 已满足）

- 本地 API：`http://127.0.0.1:7740`，AP token 在 `%APPDATA%\AgentPresence\ap-token`。这不是 HASHI 的 `shared_token`；发现不要求 token，但受保护的 AP 接口和 HASHI 的 HAP 入站仍用 AP token。
- 电话语义端点：`POST /v1/phone/start`、`POST /v1/phone/end`（绑定实例与通话标识，按当前角色阶段解析事件，含 simple）；
  原 `POST /v1/call/incoming`、`POST /v1/call/ended` 保留兼容，
  `POST /v1/voice/speak`（测长 + 循环贴合 + 回执）、`GET /v1/ready`；
- 官方客户端：`clients/ap_client.py`（纯标准库，单文件），HASHI 侧可复制或
  把本仓库 `clients/` 加入 `sys.path` 后直接 import。

## 3. FC 契约

### 3.1 注册 egress 端点（`orchestrator/frontend_connector_registry.py`）

注册 `agent_presence.*` 端点族（egress 语义：state / notification / media），
并在端点配置里读 `%APPDATA%\AgentPresence\ap-token` 与 base URL。FC 现有端点是
硬编码注册表，这是唯一需要动 FC 架构的点，其余三处都是挂钩。

### 3.2 /call 与 /phone 的生命周期（2026-10-23）

HAP 1.7.0 起，连接 HAP 时固定按命令区分：

- `/call`：HASHI 选择 VideoTTS；HAP 导出当前角色参考图、播放视频机位和同步音画。
  Call Window 必须声明 `call-output/1`、让出音频播放权，并在预加载成功后显式 commit。
  VideoTTS 不可用时返回明确原因和 `fallback_route: phone`，不静默改成音频。
- `/phone`：沿用 HASHI 的实时语音电话服务与播放端；HAP 只播放离场、空椅保持和返回。
  电话开始的持久化事务成功后发出 `mode: phone` 通知；挂断或终态成功保存后通知返回。
  同一 owner 的通知按顺序投递，订阅方在开始时冻结，HAP 故障不影响电话本身。
- HAP 未连接时，保留原有通话行为。两种模式继续共享 HASHI 的前台通话互斥门禁。

新的离场电话接收接口：

```text
POST /v1/phone/start  {"call_id":"phone-example","instance_id":"HASHI3"}
POST /v1/phone/end    {"call_id":"phone-example","instance_id":"HASHI3"}
```

同标识开始和结束均幂等；其它电话的结束返回 `410 stale_call`，不会结束新电话。
开始时校验已绑定实例；与视频通话互斥。能力声明为 `phone_scoped` 和 `ap-phone/1`。
原 `/v1/call/incoming`、`/v1/call/ended` 保留为兼容动画接口；
普通 `call.started` 以及 `mode: call` 不再触发离场。

### 3.3 语音回复镜像（`orchestrator/runtime_delivery.py`，role=voice 分支）

投递语音给 Telegram 的同时，把同一份音频文件发给桌伴。FC 投递时音频已落盘
（`fc_voice_*.ogg` 派生文件），正好作为 `speak` 的 `audio_path`：

```python
# 与既有 send_voice 并列，同一份音频：
try:
    AgentPresence(timeout=2.0).speak(audio_path=voice_path)   # ogg 在支持列表内
except ApError as e:
    logger.debug("agent-presence voice mirror skipped: %s", e)
```

顺序建议：先发 Telegram（主通道），后镜像桌伴（可选通道），任何异常都被吞掉。
桌伴播放期间 Workbench/手机端不受任何影响。

### 3.4 owner 级开关

参照现有 `/telegram on|off` 的镜像开关形式，加一个
`/agentpresence on|off`（或等价配置项），**默认关闭**，验收通过后由您打开。
开关关闭时 3.1–3.3 全部短路。

### 3.5 HAP 文字 / PTT 入站与默认 Agent

- 本机发现以 loopback `/api/health` 的实例标识和 Workbench 特征为准，候选来自当前绑定、活动本机监听、HASHI 实例注册文件及常用端口。发现不需要 `shared_token` 或预设 Agent；专用 controls 探测不能确认默认 Agent 时，健康的实例仍会列出，但不标为可用 Agent。当前绑定仍能被发现时不自动替换；未绑定或找不到原实例时，扫描可按就绪状态选择候选。忙碌期间不自动切换，扫描期间的手动选择优先。
- HAP 托盘和快捷面板共用唯一的 `instance_id + base_url` 绑定；清除后 HAP
  不采集或发送。Agent 路由由 HASHI 保存；HAP 快捷面板读取并展示该实际 Agent，
  通过下述专用设置接口更新路由，普通聊天载荷仍不提交 Agent。
- 目标 HASHI 通过 `/agentpresence default agent1` 验证并保存本实例的默认
  Agent；`/agentpresence default off` 只清除 HASHI 侧的 Agent 路由。
- HAP 按下 PTT 时冻结目标并开始 16 kHz/16-bit/mono WAV 录音，松开后调用
  HASHI `/api/health` 核对实例身份，再向 `/api/chat` 写入一次。
- HASHI 仅在 `source=surface=agentpresence`、`X-AP-Token` 正确且
  `instance_id` 精确匹配时接受；调用方提供的 Agent、Session/channel 被丢弃。
- HASHI 按自己的实例配置解析默认 Agent；没有配置或 Agent 不可用时拒绝，
  不猜测在线 Agent。HAP 输入进入所选代理由 HASHI 冻结的当前主会话；
  语音走既有 STT、Safe Voice 与 PAO 路径，不在 HAP 内复制识别逻辑。
- Safe Voice 开启时，HASHI 返回待确认转写而不创建 Run；HAP 显示转写和
  明确的发送、丢弃或保留并编辑选择，再通过 token 保护的
  `/api/agentpresence/voice-decision` 完成决定。保留前，HAP 将转写保存为本机草稿；已有输入确认属于同一会话时合并，
  否则分别保留。写入失败时保留确认窗口。草稿按实例、会话及代次
  隔离，存在本机用户数据目录 `%APPDATA%\AgentPresence\voice-drafts`；可在重开后从“已保存的草稿”选择并离线查看、编辑，不需要查询 HASHI。草稿内容属于用户数据，不应打进应用包或公开分享。
  编辑后的显式发送由 HASHI 核对原会话仍是当前目标，不匹配时保留草稿并拒绝发送；
  用户也可以在 HASHI 可达时确认将文字复制到当前会话，原草稿和目标已有文字均保留，复制不会自动发送。
  同一会话内的同一 pending_id 已保留后，再次保留不会重复追加；不同 pending_id 即使转写相同也分别保留。
  HASHI 已确认发送但本机清理失败时，界面报告清理问题并在本进程中阻止再次发送同一内容。
  重启后若草稿保留了同一提交编号和对应文字，界面提示上次可能已经送达，不能把它显示为普通未发送草稿；不会自动重发。
  用户可查看会话后明确重试，重试沿用原 InteractionId；修改内容则使用新的编号。
  旧版 HASHI 不支持专用接口时提示先更新，
  不退回无会话限制的发送。HAP 不自动确认，也不能决定 Workbench
  的待确认转写。
- 对讲机平时保持不激活；用户展开文字输入框时临时取得键盘焦点，关闭或
  发送后恢复不抢焦点。HASHI 拒绝时 HAP 保留稳定错误码，不再只显示通用失败。
- 健康检查失败可安全重试下一次用户操作；消息写入超时属于结果不明，HAP
  不自动重试，避免重复消息。
- 可用 HASHI 检出及其 Python 环境运行
  `python tests/HashiIngressTests/cross_stack.py --hashi-root <HASHI检出目录> --dotnet <dotnet程序>`
  验证本机 HTTP 跨仓库契约：保留不提交、换会话拒绝、回原会话后明确发送。
  测试使用合成转写和代理，不等同真实麦克风或线上验收。

### 3.6 快捷设置与独立画面隐藏（HAP 1.8.0）

HAP 的 `HashiControlClient` 调用 HASHI `GET/POST /api/agentpresence/controls`。该 Functions 适配仅接受既有 AP token、精确实例 ID、字面 loopback 和受支持的个人配置；不能用此 token 调用通用命令管理接口。

读取返回实例登记册投影、HASHI 拥有的 AP 路由 revision、真实 Agent 及其有效 backend_catalogue、实际配置和忙碌状态。Agent 切换调用既有 agent_presence_settings 所有者；Backend / Provider / Model / Effort 调用目标 Agent 的既有命令、BackendManager 和严格保存确认。角色包独立，不随 Agent 自动切换。

写入固定 Agent、路由 revision、configuration_version 与 request_id；失败或响应丢失后只读回查，不重放未知写入。服务端仅在内存实际值和既有状态所有者的严格持久化读取均确认后报告成功。上级变更后重新读取下级能力；不复制模型和 Effort 列表。配置范围、命令限制、忙碌或会话要求继续由 HASHI 决定。

HAP 的实例和画面可见性与右键菜单共用入口，面板打开时轮询实际状态并避免重建正在选择的下拉框。右键菜单没有的 Backend / Model 控件没有为此再复制一套菜单。

`PUT /v1/presence {"companion_visible": false}` 独立隐藏画面，保留通讯器和声音；隐藏期间的语音、离场与返回不等待不可见的视频帧。恢复不重播入场。暂停仍有原有停止播放语义，但按新要求也保留置顶通讯器。

源码实现不等于运行采用。旧 HASHI 未采用接口时，面板明确禁用 Agent / Backend / Model / Effort。本次采用结果和原生验收见 [快捷控制验收记录](WORKBENCH-INTEGRATION.md)。

### 3.6 已接收用户消息的即时反馈（HAP 1.9.1）

Telegram 或兼容前端发送消息后，在 PAO 成功准入时通知 HAP，时间点早于模型执行和语音回复生成。此前 `3.4 的 `device.text_submitted` 仅由 HAP 自己的输入框发出，安装素材或点播预览不会自动接通 Telegram 入口。

HASHI 的 Agent Worker 从本次冻结的 owner 分发路线判断是否包含 `agentpresence`，并验证原始准入回执。只通知新的 `human_or_client` 消息；幂等重放、内部 Agent 消息以及 HAP 自己已反馈的输入不回送。通知为保留至结束的异步可选任务，沿用两秒传输超时，同时最多保留八个可选任务；不可用不阻塞消息入队和模型执行。不另建消息状态库，不发送正文、附件、Agent 选择或 Session 选择。

```http
POST /v1/hashi/message-received
X-AP-Token: <local-token>
Content-Type: application/json

{"instance_id":"HASHI_EXAMPLE","request_id":"req-example"}
```

能力为 `features.hashi_message_received`；实例须匹配 HAP 的绑定。未授权返回 401，实例不符返回 409 `instance_mismatch`，请求编号缺失、超长或包含控制字符返回 400。成功响应包含 `instance_id`、`request_id`、`action` 和 `event_id`；WS 同步发布 `hashi.message_received`。

| `action` | 含义 |
|---|---|
| `started` | 当前阶段的收到消息素材立即上台，可替换待机或普通随机动作 |
| `duplicate` | 相同实例与请求编号已处理，不重播 |
| `coalesced` | 收到消息动画正在播放，新输入合并到本次动作 |
| `busy` | 通话、离场保持或语音回复拥有画面，不排队延迟播放 |
| `paused` / `unavailable` / `phase_mismatch` | 暂停、隐藏、素材或渲染不可用、场景过渡；本次跳过 |

角色优先声明 `condition: "hashi.message_received"` 的 conditional 事件；未提供时复用同阶段的 `device.text_submitted` 素材。此语义入口不要求 `external=true`，不开放任意事件触发。新消息不受旧的时间冷却阻挡；进程内按实例与请求编号保留最近 512 条回执，重启后不承诺持久化去重，HASHI 自身的准入幂等仍是唯一持久化来源。

HAP 更新与 HASHI Worker 采用是两个步骤：HAP 发布新能力后，HASHI 的 Function 源码还须通过资格检查，并通过目标 Agent 的热 `/reboot min` 采用。只替换 HAP 或只修改磁盘源码，都不能证明正式 Telegram 路线已经更新。不得为此冷重启 Core 或扩大到其它 Agent。收到反馈与语音回复是独立事件，收到消息不自动生成语音；真正回复音频到达时仍按现有 speak 生命周期播放。

## 4. 行为约定（两端共同遵守）

| 场景 | AgentPresence 行为 | HASHI 行为 |
|---|---|---|
| 通话开始 | 立即开始离席；离席片段一旦开始必须完整播完 | 通知 `call/incoming`，不回读结果 |
| 离席途中挂断 | 记为待返回；抵达空椅帧后立即接播回来片段 | 通知 `call/ended`（返回 `action=deferred`，但 HASHI 无需分支处理） |
| 完整离席后挂断 | 无缝播「回来」片段 → 回基础循环 | 通知 `call/ended`（幂等） |
| 回来途中再来电 | 立即结束回来片段并重新完整离席 | 正常通知新的 `call/incoming` |
| 回来途中语音回复到达 | 立即结束回来片段，语音回复视觉上台 | 镜像 `speak(audio_path)`，忽略回执 |
| 离席中或通话中再来电 | 409 `call_in_progress` | 忽略 409 |
| 语音回复到达 | 测长 Z → intro + k×loop + outro，时长 = Z + 收尾 | 镜像 `speak(audio_path)`，忽略回执 |
| 桌伴未运行 | — | 所有调用 `ApUnavailable`，静默跳过 |
| 日落过渡期 | 409 `phase_mismatch` | 忽略 |

## 5. 验收清单（FC 实施后逐项勾选）

- [ ] 桌伴运行中：Workbench 发起通话 → 角色离席、空椅定格；挂断 → 走回坐下
- [ ] 桌伴运行中：语音回复到达 → 桌伴同步播放，Workbench/手机不受影响
- [ ] **杀掉桌伴**：通话与语音消息完全正常（fail-open 铁证）
- [ ] token 错误 / 端口占用：同上，仅日志里出现 skip 记录
- [ ] 开关关闭：桌伴零动作；开关打开：立即生效（无需重启组件）
- [ ] WS 订阅（可选）：`voice.ended` / `event.ended` 可用于后续「她说完再回复」的编排
- [ ] HAP 托盘绑定 HASHI3，HASHI3 执行 `/agentpresence default agent1`；任一侧清除后文字/PTT 均拒绝
- [ ] HAP 文字到达 `agent1` 的独立 `agentpresence/default` Session
- [ ] PTT 松开后 WAV 进入现有 STT；token 错误、实例错误、Agent 离线均无 Run
- [ ] Safe Voice 开启：HAP 显示转写；确认后才创建 Run，丢弃后无 Run
- [ ] 展开「打字」后可输入并发送；关闭后 HAP 恢复不抢焦点

## 6. 相关文档

- 产品规范：`docs/SPEC-AgentPresence.md`（§4 API、§4.6/§4.7 语义通话与来电闭环）
- 客户端：`clients/ap_client.py` + `clients/README.md`
- 冒烟测试：`scripts/client_smoke_test.py`（basic / hold / finish / early / reentry 真机验收）
