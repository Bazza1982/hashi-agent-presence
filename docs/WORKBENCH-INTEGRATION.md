# Workbench desktop integration

## Decision and scope

The user approved the final communicator design in the 2026-11-02 handoff and
requested development on 2026-11-04 using a free HASHI instance, a free non-production
Workbench and the existing Presence checkout. Work uses existing branches.
Presence may be used directly; this does not authorize a HASHI Core migration or
production HASHI/Workbench deployment.

Frontend Connector clients own communicator UI, desktop intents and captions.
PAO keeps HASHI Agent, primary Conversation, call admission and control authority.
Workbench retains its browser, camera and media controllers. Presence retains
direct text/PTT ingress and owns no second transcript or Agent configuration.

## First checkpoint: native communicator and safe input

The communicator uses the approved one-large/two-small hierarchy: green hold-to-talk,
blue phone and purple video. Identity remains text-only. It uses editable WPF vector
resources, ordinary-language Chinese/English/Japanese copy and 44 DIP action targets.
On 2026-11-04 the user revised the layout: the two 44 DIP call circles stack to the
right of the unchanged 80 DIP hold button, sharing one action row. The base size
is now 168 by 318 DIP, 62 DIP shorter. Existing physical placement, nonactivation, explicit
typing/IME and companion visibility remain in use. Calls expose a separate hangup;
the central indicator neither records nor hangs up.

Mouse, touch, pen and keyboard share one hold owner. Capture must succeed before
the recorder starts. Deliberate release commits once. Capture loss, hide, lock,
sleep or disconnect cancel without upload; promoted/second-pointer releases do not
complete another pointer's hold. Old recorder callbacks are fenced by capture identity.
Pen-specific handlers leave touch stylus promotion to WPF. Component checks also
exercise actual WPF TouchDevice routing and capture with two synthetic fingers;
this remains distinct from a physical digitiser acceptance test.

Text remains visible and read-only while submission is pending. Only an accepted
HASHI receipt clears it. An explicit retry of unchanged input retains its idempotency
ID; an uncertain attempt retains its instance binding and cannot silently move to
another instance. A known rejection may be retried after fixing configuration.
There is no automatic resend.

The call buttons are capability-gated: an unambiguous matching desktop or an
explicitly chosen native Workbench app/shortcut is required. Without either they
remain unavailable. A local presentation flag, opened window or accepted delivery
is not proof of a connected call. The native call indicator shows the reported mode
and state, with a local elapsed clock beginning only after a real active/listening/
speaking receipt. Changing call identity resets it; missing telemetry is explicitly
unknown and never clears occupancy. A 44 DIP mute/unmute action replaces typing
during the desktop call and follows the existing media owner's acknowledgement.
The central indicator remains passive and hangup remains separate.

## Compact communicator revision (2026-11-08)

At ordinary compact/text settings, the body is now 84 by 159 DIP: half of each
prior dimension. The existing shared device/tray menu adds a 50–200% slider.
100% denotes this new compact baseline; the sole persisted preference is
AppSettings.DeviceSizePercent. Monitor DPI, density and accessible text scaling
compose with that preference without changing it. Existing settings default to
100; deserialization clamps out-of-range values.

Touch density retains its full design scale (1.125x) before the user's percentage
and text preferences. At 100% and ordinary text settings, its phone/video hit
regions are 49.5 by 49.5 DIP; the half-size baseline applies only to compact
density. Actual WPF regression checks measure both call buttons at 100%, verify
percentage scaling, and separately retain the compact 84 by 159 DIP assertion.

Idle microphone and keyboard actions are icon-only with localized accessible
names and tooltips. Phone/video use ellipse chrome for normal, hover, pressed
and disabled states, so hover cannot reveal rectangular button backing.

Text entry slides into a separate owned, unscaled side window. It chooses the
free side at the screen edge, follows explicit body movement/resizing and retains
drafts when hidden. It never changes the body's physical position, width or
height merely to open/close input. The existing accepted-delivery and explicit
retry contract remains unchanged. Input explicitly activates; passive feedback
does not. The prior foreground is captured before activating the side input.

The same side window wraps and scrolls complete feedback. Known failures persist
until dismissed or replaced. Ordinary progress/success uses an eight-second
timeout, paused while the pointer is reading the panel. The body route remains
readable instead of being replaced by clipped error text.

InteractionDeviceTests --ui-layout exercises actual WPF body size, icon-only
presentation, side-entry geometry/draft retention, long feedback and circular
chrome. Size serialization, screen-edge flipping and resizing protect the added
preference/placement boundary. Existing input tests preserve capture loss,
exactly-once send, media exclusion and actual PTT recovery after confirmed hangup.
TrayMenuTests verifies slider commands/labels across the existing three locales.
These checks run in native-contracts CI alongside the existing caption/bridge
contracts. A local OS foreground-activation fixture could not acquire foreground;
that attempt is retained as a verification limitation, not a product failure or
a successful physical-focus acceptance. See ignored diagnostics for observations.

The same quick panel now offers compact/touch density, explicit larger text,
ordinary call entry and access to the existing full settings menu. Touch density
scales the existing layout independently of monitor DPI; system text enlargement
is respected and placement is clamped when the display changes. A settings action
remains reachable during a call. The camera action invokes Workbench's exact
current direct Call owner; Phone cannot gain a second camera/Call admission.

Cold launches may cancel only while their intent remains unclaimed. A retained
cancelled receipt prevents a later desktop registration or duplicate local request
from resurrecting it. Once Workbench claims the intent, Presence exposes the
actual call controls rather than falsely reporting a cancelled media admission.

## Verification and FYI

A native WPF regression first reproduced lost capture committing the recording.
After correction, native UI tests cover release/cancel, duplicate completion,
failed capture, call/PTT exclusion, distinct button actions, draft retention and
accepted delivery. Real mouse-click/drag checks also exposed a focus regression:
passive action buttons now avoid focusing on pointer-down while preserving keyboard
focus for explicit input mode. The original quick-control test passed unchanged.

Run the existing InteractionDeviceTests, QuickControlsTests, HashiIngressTests and
CallAnimationStateTests projects with the local .NET SDK, plus the product language
audit. Native layout and callback timings are observations, not real microphone,
end-to-end call or physical touch qualification. Detailed local observations and
native renders belong in ignored diagnostics, never in public character assets.

## Second checkpoint: typed desktop entry

The current-user AP API now carries one bounded, authenticated desktop long poll,
typed state updates and receipts. It reuses the existing AP credential and loopback
listener, not another listener, pairing role or credential store. Pending intents
are in memory, short-lived, claimed once and never automatically replayed after a
lost process. Several Workbench profiles offering the same HASHI instance fail
closed instead of picking a production/NP profile.

Before dispatch, Presence reads HASHI's configured Agent and primary Session.
Workbench independently verifies that target through its ordinary Remote gateway,
selects the existing primary conversation view and invokes its existing Phone or
direct Call launcher once. Native hold and text controls are excluded while dialing
or media occupancy requires it. Legacy scene completion cannot clear desktop
media occupancy. Other registered desktop media also excludes PTT without granting
controls over another Agent's call. Capture occupancy is a read-only projection,
not a second capture-authority or a new cross-instance lease service. Hangup/mute
stay pinned to the exact existing call/profile even after opening another primary
Conversation or discovering another desktop profile; their delivery
acknowledgement alone does not prove terminal device release.

The shared device/tray menu exposes Open current conversation, Choose Workbench
app or shortcut, and call mute. The launcher is an explicit private local setting:
a fully-qualified existing executable or shortcut, without arbitrary command
arguments. Cold launch queues the same intent until registration or expiry;
it does not infer installation/profile identity. An uncertain dispatched dial
continues to exclude PTT until the call owner supplies a usable projection; the
user should inspect Workbench rather than start a second recording. Normal
quit/crash recovery and confirmed release after a lost desktop remain explicit
live qualification items; an absent process/window alone is not a release receipt.

Broker tests cover expiry, ambiguity, duplicate ids, wrong-profile receipts and
cold registration, immutable control targets and foreign media occupancy. Expired
microphone/camera permission and authorization-epoch changes have focused red/green
regressions in the Workbench media owners. Native UI checks also cover pending-dial and independent media
occupancy. A bounded cross-language probe uses the real AP HTTP routes and Node
bridge, with fixture renderer/media owners and no microphone or camera. Removing
the bridge receipt fence makes the native broker test fail. These are component
qualification, distinct from actual end-to-end desktop call acceptance.

## Confirmed call animation projection (2026-11-09)

The native Frontend Connector projects the existing desktop media owner into AP
visuals. A real active Phone uses the existing phase-frozen departure/empty-seat/
return lifecycle. An admitted direct Call uses the pack's muted enter/idle/exit
player while Workbench retains microphone and audio ownership. This does not
enable VideoTTS or create a second PAO call. Explicit VideoTTS output can take over
the same Call's presentation without changing its audio-owner protocol.

Calls opened directly in Workbench resolve the canonical primary target through
the existing authenticated HASHI desktop-context endpoint. Foreign instances,
Agents, Sessions and context generations never gain presentation or call controls.
A connecting/rejected Phone does not animate as connected. Duplicate heartbeats,
mute changes and lost telemetry do not restart or end an animation. Only confirmed
same-call release returns it; pause/pack replacement clears local visuals without
ending Workbench media. Deferred renderer/phase readiness retries only while the
matching bridge is fresh. Renderer callbacks carry an independent context fence.

WorkbenchBridgeTests exercises real broker snapshots through target selection and
presentation, including direct Workbench entry, rejected Phone, duplicate/mute,
lease loss, foreign terminal state, exact release, deferred start and pause/resume.
CallAnimationStateTests retains the noninterruptible departure/deferred-return
contract. These are component checks; real provider connection and human audio/
animation acceptance remain separate. Readiness or a nonempty key is not evidence
of successful provider authentication.

## Remaining roadmap

Next qualify the implemented bridge in the actual desktop applications: adopt the
complete candidate, configure the explicit non-production launcher, and verify
real Phone/Call operation, permissions, canonical context and cold/warm/busy latency.
Keep one microphone/output owner. Remove the Workbench legacy companion only after replacement acceptance;
preserve the shared browser and its component closure. Desktop-only
background lifecycle, approved-text captions, no-pack installation and rollback
have source implementations described below; validate them on the adopted build.
Real microphone/camera/touch/mixed-DPI and cold/warm/busy latency acceptance remain
separate from native component checks. No production adoption is implied.


## Live failure follow-up (2026-11-04)

The initial native-to-desktop trial selected the correct primary Conversation.
An unconfigured Phone, however, waited until expiry and became uncertain. The
Workbench consumer now reports a known failure before media admission when the
Phone owner's current, scope-matching configuration is unavailable.

Dispatch still stops at the intent's original expiry. Only delivery of a receipt
from its exact claimed profile gets a three-second grace; the Electron fallback
allows the renderer one second to report its result. Expired cold intents remain
undeliverable. A known, bound failure received during this grace is preserved as
a failure, while a genuinely unknown dispatch continues to block competing PTT.
The broker regression first failed with a stale-receipt rejection, then passed;
cold-expiry and unknown-result protection remain covered.

## Captions, desktop lifetime and standalone runtime (2026-11-05)

The optional native caption window supports public replacement snapshots, current
scope/generation checks, monotonic producer sequences, matching terminal events,
close suppression, long-text paging, review/follow, full text, font/contrast
preferences and Open Workbench. Touch actions have 44 DIP targets. Captions remain
independent of companion visibility and audio. No transcript is stored.

Call/Phone captions come from existing Workbench controllers; playing is derived
from their actual output. Ordinary native captions use HASHI's standard public
Frontend Event outbox. Voice captions bind to the actual speak receipt; advancing
WebAudio time marks playing. Stop releases only that output and fences late
uploads for the stopped/replaced caption. Reasoning, tools and commands are excluded.

Desktop Workbench hiding/minimizing/close-to-tray retains the same call. Lock and
sleep suspend/release input; unlock never silently captures or unmutes. Explicit
Quit asks the real owner to end the call before exit. Ordinary web/mobile
visibility behavior is retained. Native lock/sleep also discards unfinished PTT.

Base-only startup loads no built-in or user packs and initializes the same audio
renderer without showing a scene. The communicator, text/PTT, captions and calls
remain available. Missing scene content is a content capability, not a startup failure.
Use --base-only for an explicit communicator-only run.

Package-Runtime.ps1 publishes an application-only archive with source identity
and file hashes. Install-Runtime.ps1 validates it, keeps private settings/packs
outside the application, preserves the prior managed runtime and supports
rollback from that preserved directory. It refuses to overwrite unknown files
or update a running installed application. Content packs remain separately managed.

For an approved clean source revision, package with `scripts\Package-Runtime.ps1
-Dotnet <dotnet.exe> -OutputDirectory <output-directory>`. The receipt names the
ZIP and source commit. On the intended machine, exit the installed application
before using `scripts\Install-Runtime.ps1 -Archive <runtime.zip>`. The default
install root is `%LOCALAPPDATA%\Programs\AgentPresence`; settings, packs and
other user data remain under `%APPDATA%\AgentPresence`. Save the returned
`previous` directory if present. To restore that managed runtime later, use
`scripts\Install-Runtime.ps1 -RollbackFrom <previous-directory>` (and pass the
same `-InstallRoot` if you chose a nondefault path). Installing a runtime does not
install character packs or establish a Workbench bridge.

### 隔离影子侧载和切回演练

先在非生产目录准备候选 ZIP、回滚基线 ZIP 和四个工具文件（参见下文）。运行以下命令可以在并列的目录中验证候选。应使用已经安装 WebView2 Runtime 的 Windows 机器。lane 路径是专门新建的目录，避免和当前安装或用户数据复用。

~~~powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Invoke-RuntimeShadow.ps1 -Action Shadow -LaneRoot <隔离目录> -Archive <应用ZIP>
~~~

- Shadow 解包并验证文件哈希，启动实际 AgentPresence.exe 的诊断入口并校验回执，保留已有选择。
- Switch 也完成这些步骤，首次切换从同目录的 AgentPresence-rollback-baseline.zip 加载独立基线（命令行也可用 -BaselineArchive 指定）。基线和候选均须通过发布物完整性与启动检查，随后原子更新该 lane 的 selection.json。切换到不同源码版本时保留当前代。重复切换同一版本时保留原有的回滚目标。双击 Switch-Shadow.cmd 可选用同目录唯一的 AgentPresence-runtime ZIP；也可把指定 ZIP 拖到该文件上。
- 双击 Rollback-Shadow.cmd 会从上一代的保留目录复制并重验发布物，然后恢复该 lane 的选择。失败的候选不会替换选择。
- Status 打印当前选择。演练结束后的发布物、回执及旧目录保存在 lane 下，可用于复审。

双击包应将 Invoke-RuntimeShadow.ps1、Install-Runtime.ps1、Switch-Shadow.cmd 和 Rollback-Shadow.cmd 放在同一目录。随包候选使用 AgentPresence-runtime-*.zip 命名，基线使用 AgentPresence-rollback-baseline.zip。两个启动器管理同目录 shadow-state。生产切换仍使用上面的既有安装流程。

探测覆盖了 .NET 10 发布进程、提交标识、WebView2 Runtime 可发现性、内嵌播放器资源、NAudio 录制格式和中文输入法文化数据。探测在普通程序初始化前返回，不启动托盘、监听端口、角色渲染或采集设备。实际桌面和音视频验收属于后续灰度窗口。

Implementation and component qualification do not imply physical touch, hearing,
mixed-DPI, sleep or production acceptance. Actual per-instance runtime evidence
and the handoff manifest are maintained separately in private diagnostics.

## Caption ownership and scope recovery (2026-11-05)

Caption ownership comes from the authenticated API entry: only snapshots admitted
through the Workbench bridge are bridge-owned. Direct native ingress and HASHI
public outbox captions remain independent of bridge refresh, replacement or expiry.
The host records this ownership with the accepted snapshot; it never infers it
from a producer-id prefix. Losing the matching bridge hides its own presentation
without claiming media release or cancelling native captions.

Producer sequence deduplication belongs to the complete authenticated desktop
target (instance, Agent, primary Session, context generation and route revision).
Changing that target clears the previous presentation and sequence window. A new
scope can begin at sequence 1; duplicate/older events within that scope and events
for a different current target remain rejected.

CaptionTests exercises the actual host refresh with real bridge leases, native
and bridge-owned producers, primary/Context/route changes and stale events. Its
new scope and native-refresh scenarios both failed on the prior behavior, then
passed after their respective repairs. WorkbenchBridgeTests (including its real
authenticated HTTP/Node wire probe), InteractionDeviceTests and HashiIngressTests
remain focused qualification. Successful prior real Phone/Call/caption and device
release observations are reused; physical touch, multiple displays, sleep/wake and
subjective audio remain separate release work.

## Desktop startup and failure feedback (2026-11-08)

A production communicator must launch a durable Workbench desktop entry that
serves the intended authenticated HASHI connection. A retained temporary test
shortcut is not a production installation. Updating the web service alone does
not update an older installed Electron client; the desktop must contain the
Presence bridge from the same reviewed Workbench version.

AP distinguishes an unclaimed expired request (no desktop received it, no call
started), a claimed no-admission readiness expiry, and an unknown post-dispatch
outcome. Only the unknown outcome keeps the existing conservative media fence;
no dial is replayed automatically. Localized feedback explains the next action.
Stage/receipt logs retain the action, instance, request id, safe error code and
elapsed time, without credentials or raw exception text. WorkbenchBridgeTests
uses actual broker expiry receipts to verify the different messages in all
three existing locales and checks that private diagnostic text is never echoed.

## Phone service failure explanations (2026-11-09)

The desktop receipt preserves the known safe Phone cause instead of replacing
all Live Voice failures with a generic desktop error. Native feedback explains
expired/invalid/missing credentials, access denial, quota, rate limiting, disabled
or incomplete configuration, and temporary service/read failures in the existing
three locales. Unknown Live Voice strings are not admitted to diagnostic logs.

This is a presentation view of the existing owner receipt. It creates no service
health writer, new admission, credential editor or automatic retry. Known
pre-admission failures remain distinct from uncertain dispatch/media outcomes.
The real broker regression first reproduced discarded expiry causes and now
verifies their preservation through the localized side feedback.

## Opening Workbench while HASHI is offline (2026-11-27)

Select the Workbench executable or shortcut in the communicator's context menu
if the desktop app may need a cold launch. This preference is local. Open
Workbench first tries to verify the active HASHI target (bounded to five seconds).
When that lookup fails, Presence may reuse only a same-instance navigation target
from the current process, as a local resume hint. Without such a target it can
start the configured launcher without claiming to open a verified conversation.
Live bridge ambiguity remains an error rather than a reason to pick a profile.

This fallback applies only to opening the desktop app. Phone/Call start still
requires verified HASHI context, the bridge and Workbench's actual controller
receipt. Offline navigation is not evidence that the backend or a call is ready.
