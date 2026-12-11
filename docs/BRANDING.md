# HASHI Agent Presence（HAP）品牌与命名规范

Version 1.1 · October 2026

HAP 是 HASHI 生态中的可视化 AI 陪伴产品。完整版与简化版属于同一产品，角色包是视觉内容和行为的主要单位。

## 官方名称与标语

| 语言 | 官方名称 | 简称（界面空间有限时） | 标语 |
|---|---|---|---|
| English | HASHI Agent Presence | Agent Presence | Your AI companion, brought to life. |
| 中文 | HASHI 桌伴 | 桌伴 | 让 AI 伙伴来到你身边。 |
| 日本語 | ハシトモ | ハシトモ | AIの仲間が、もっと身近に。 |

共同技术缩写为 **HAP**；日文罗马字为 **Hashitomo**。启动标题、通知正文标题、菜单标题、系统应用名称及快捷方式使用对应语言的官方名称，不混写“Agent Presence · 桌伴”或“Companion”。

## 产品描述

**English**

HASHI Agent Presence (HAP) brings AI agents to life through animated characters, interactive scenes, voice conversations, and contextual behaviours.

Powered by character packages, HAP supports everything from simple, timeless ambient companions to immersive environments with day–night transitions and event-driven animations.

**中文**

HASHI 桌伴（HAP）是一套由角色包驱动的可视化 AI 陪伴系统。通过动态角色、互动场景、语音交流与情境动作，让 AI 智能体以更加自然、生动的方式融入用户的日常生活。

HAP 同时提供完整版与简化版，既可以呈现具有日夜变化的沉浸式场景，也可以运行不受时间限制的轻量级陪伴动画。

**日本語**

ハシトモ（HAP）は、キャラクターパッケージを中心とした、視覚的なAIコンパニオンシステムです。

アニメーション、音声対話、インタラクティブなシーンを通じて、AIエージェントをより身近な存在にします。昼夜の変化を伴う本格的なシーンから、時間に依存しないシンプルな演出まで対応します。

## 模式与角色包

| English | 中文 | 日本語 | 含义 |
|---|---|---|---|
| Full Mode | 完整版 | フルモード | 支持随时间变化的昼夜场景、自动或手动日夜选择、过渡与更复杂的角色行为 |
| Simple Mode | 简化版 | シンプルモード | 不依赖时间的场景、基础循环、随机及交互动画，配置与播放要求较少 |

两种模式均可配合语音与 Agent 交互；实际功能以角色包声明和运行时能力为准。模式不等同于“全屏 / 半屏 / 小窗”的窗口形态；兼容字段中的 form=full 只表示全屏。

角色包可以定义身份、外观、环境、动画、基础循环、随机事件、交互动作、可选昼夜变体、场景过渡、播放规则及配置。不同包可以有不同复杂度。衣着与视觉变体属于角色素材，不建立独立的 Outfit / 服装产品菜单。

## 统一术语

| English | 中文 | 日本語 |
|---|---|---|
| Character Package | 角色包 | キャラクターパッケージ |
| Scene | 场景 | シーン |
| Preview | 预览 | プレビュー |
| Random Event | 随机事件 | ランダムイベント |
| User message received | 收到用户消息 | ユーザーメッセージを受信 |
| Day / Night | 白天 / 夜间 | 昼 / 夜 |

这些术语用于菜单、帮助、README、设置和用户文档。角色名称读取角色包的三语名称；产品名称不由角色包覆盖。

输入反馈的预览项按事件命名：收到用户消息。各角色自行提供挥手、点头、记笔记等回应素材，通用菜单不把某个角色的具体动作写进该事件名称。

## 语言与图标规则

- 应用内菜单、托盘提示、窗口和启动动画标题跟随当前界面语言；“自动”使用 Windows UI 语言。
- 启动通知表示 **启动中… / Starting… / 起動中…**。通知出现时，启动动画和固定入场动画可能仍在播放，不能提前称为“已就位 / ready / 準備完了”。
- 安装时选择 zh、en 或 ja，记录在程序目录的 hap-installation.json。桌面、开始菜单快捷方式及 Windows 通知来源名称固定使用该安装语言。
- 运行时切换界面语言不改快捷方式、安装语言或通知来源名称。重新运行安装脚本并明确指定另一语言才更新这些名称；未指定时保留已有安装语言。未注册的便携构建以系统语言作为来源名称的回退。
- 唯一图标源为 src\Hashiko\Assets\AgentPresence.ico。EXE、窗口、托盘、快捷方式和通知来源复用它，发布目录中的 ICO 与源文件字节一致。
- 启动通知不请求 Windows 通用的蓝色信息图标；通知使用已注册的产品身份与图标。

安装方法见 [README](../README.md)。此项目当前以发布目录及安装脚本提供 Windows 注册与快捷方式配置，不另引入 MSI 安装器。

## 已有能力与未来扩展

已有能力包括常驻动画、支持包的语音与 Agent 交互、随机事件、角色与场景选择、播放和音频控制、HASHI 实例选择及共用上下文菜单。即使没有正在进行的对话，视觉陪伴仍可独立使用。

天气感知场景（晴、雨、云等）与场景内显示面（电视、显示器、全息投影等）属于未来扩展方向，尚不是现有保证功能；实现与可用性取决于后续开发和包支持。

## 兼容性与实现边界

命名更新保留现有 API、配置、播放生命周期、随机权重、角色包能力与客户端兼容性，不重排菜单或增加功能入口。

既有兼容标识继续使用：AgentPresence.exe、AgentPresence 客户端类、%APPDATA%\AgentPresence、Local\AgentPresence_v1、X-AP-Token、ap-pack/1、ap-events/1.0、ap-voice/1、/v1 路径及现有 JSON 字段。技术标识中的 AP / ap 不作机械替换；历史验收文档保留其当时名称和版本。

**HASHI Agent Presence · HASHI 桌伴 · ハシトモ**

*One product. Many characters. Different worlds. A living AI presence.*
