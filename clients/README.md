# HASHI 桌伴（HAP）官方 Python 客户端（ap_client.py）

> 产品名称与三语术语以[品牌规范 v1.1](../docs/BRANDING.md)为准。HAP 是 HASHI 生态中的独立运行程序；代码、API 和文件中的 AgentPresence / AP 兼容标识保留。

HASHI Agent Presence 的**参考实现客户端**，供 HASHI FC 或任何兼容的 agentic system 直接使用。
零第三方依赖（纯标准库），Python 3.8+，单文件即可复制到任何项目。

## 一句话定位

把「接入 AgentPresence 的正确姿势」固化成三个函数名：来电、挂断、语音回复。
不用重读 SPEC 里的 HTTP 细节，也不用自己处理 token / 错误码 / 保活。

## 快速开始

```python
from ap_client import AgentPresence, ApError, ApUnavailable, ApAuthError

ap = AgentPresence()                    # 自动读取 %APPDATA%\AgentPresence\ap-token
ap.ready()                              # {'ready': True, 'phase': 'night', ...}

# —— 视频通话闭环（她离席接听 → 空椅定格 → 挂断回来）——
ap.call_incoming()                      # {'accepted': True, 'event_id': 'video_call_answer_night', 'phase': 'night'}
ap.call_ended()                         # {'call_ended': True, 'action': 'released'}
# 若离场片段尚未播完，action='deferred'；片段仍会完整离场，再自动回来。

# —— 语音回复（画面按语音长度循环贴合，嘴被手机挡住所以循环无缝）——
receipt = ap.speak(audio_path=r"C:\agent\tts\reply.mp3")
# {'speak_id': ..., 'duration_seconds': 12.4, 'loop_count': 1, 'playing': True}
```

## 信号面（WebSocket）

```python
with ap.websocket(events=['event.*', 'call.*', 'voice.*']) as ws:   # glob 过滤，可省略=全量
    hello = ws.wait_for('hello', timeout=10)             # 连接即收到
    ap.call_incoming()
    ev = ws.wait_for('event.started', timeout=20)        # 先查此连接已收到的消息，再等新帧
    # ws.seen 保留所有已收消息，可事后回查
```

服务器每 30 秒发一次 `{"type":"ping"}`，客户端**自动回 `pong`**（服务器 60 秒收不到就断开），
集成方无需关心保活。

## 错误语义（fail-open 的关键）

| 异常 | 含义 | 集成方该怎么做 |
|---|---|---|
| `ApUnavailable` | 未运行 / 端口不通 / token 文件不存在 / 连接中断 | **静默跳过**，绝不影响主业务（如通话） |
| `ApAuthError` | token 错误（HTTP 401） | 记日志，跳过 |
| `ApError` | 业务拒绝（409 冲突、400 参数、404 等），带 `status`/`code`/`message` | 按 `code` 决定重试或忽略 |

```python
def notify_ap():
    try:
        ap.call_incoming()
    except ApUnavailable:
        pass          # 桌伴没开，通话照常进行
    except ApError as e:
        log.warning("ap call_incoming rejected: %s %s", e.status, e.code)
```

## 方法清单

| 方法 | 对应端点 | 说明 |
|---|---|---|
| `ready()` / `status()` / `capabilities()` | GET `/v1/ready` `/v1/status` `/v1/capabilities` | 健康/状态/能力协商 |
| `agent()` / `packs()` / `activate_pack(id)` | `/v1/agent*` | 角色包 |
| `hashi_instance_binding()` / `set_hashi_instance_binding(...)` / `clear_hashi_instance_binding()` | `GET/PUT /v1/hashi` | HAP 唯一 HASHI 实例绑定；Agent 由 HASHI 选择 |
| `presence()` / `update_presence(...)` | `/v1/presence` | 形态/屏幕/暂停/音量/音频输出/独立画面可见性 |
| `schedule()` / `update_schedule(...)` | `/v1/presence/schedule` | 日夜时间与日落时长 |
| `events()` | GET `/v1/events` | 事件清单（含 phase/external 等） |
| `frequency()` / `update_frequency(...)` | `/v1/events/frequency` | 随机事件频率（低5/中15/高30/自定义） |
| `trigger_event(id)` / `preview_event(id)` / `release_hold()` | `/v1/events/*` | 外部触发 / 预览 / 解除定格 |
| `call_incoming()` / `call_ended()` | `/v1/call/*` | **语义化通话控制**（按昼夜自动解析事件） |
| `voice()` / `update_voice(...)` / `speak(...)` | `/v1/voice*` | 语音回复播放与开关 |
| `websocket(events=...)` | WS `/v1/ws` | 信号面订阅 |

HAP 1.8.0 起，`ap.update_presence(companion_visible=False)` 隐藏画面并保留通讯器、文字/PTT 与声音；传 `True` 恢复。可见性由 `presence()["companion_visible"]` 和 `presence.changed` 回读，与 `paused` 独立。隐藏时普通视频暂停，语音无需等待画面帧即可完成；有声的视频通话仍需解码其音轨。

`call_incoming()` / `call_ended()` 对应兼容的本机动画接口，不是 Workbench 实际 Phone/Call 的启动和结束命令。Workbench 桥接和原生字幕接口不由此参考客户端封装，见 [Workbench 整合](../docs/WORKBENCH-INTEGRATION.md)。

## 配置项（环境变量，均可选）

- `AP_BASE_URL`：覆盖默认 `http://127.0.0.1:7740`
- `AP_TOKEN` / `AP_TOKEN_FILE`：覆盖默认 token 来源 `%APPDATA%\AgentPresence\ap-token`

## 测试

真机冒烟测试（对接正在运行的 AgentPresence 实例）：

```powershell
C:\Python314\python.exe scripts\client_smoke_test.py basic     # 非侵入检查
C:\Python314\python.exe scripts\client_smoke_test.py hold      # 来电→空椅定格（保持定格）
C:\Python314\python.exe scripts\client_smoke_test.py finish    # 挂断→回来→语音回复→终态断言
C:\Python314\python.exe scripts\client_smoke_test.py early     # 离场途中挂断→完整离场→自动回来
C:\Python314\python.exe scripts\client_smoke_test.py reentry   # 回场途中新来电→立即完整离场→最终回来
```
