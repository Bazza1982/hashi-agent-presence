# 公开角色包与私人角色包

角色包的分发属性与媒体、场景组织独立。视频包与图片包都可以公开或私人使用，私人包在本机仍能正常显示、播放、切换、接收语音与参与随机调度。

| 属性 | 本机加载 | Git / GitHub | 公开包导出 |
|---|---|---|---|
| `public` | 正常 | 可以按正常 Git 流程添加、提交和同步 | 包含 |
| `private` | 正常 | 整个包目录忽略，已有索引记录取消跟踪 | 排除 |

公开表示允许进入项目的公开分发流程，具体使用许可仍由该包的 `license` 决定。工具不会自动添加、提交或推送公开包，也不会上传私人包。

## 1. 配置与标记

包目录根部存在一个普通文件 `.private`，即为私人包；没有该文件的旧包默认公开。文件内容仅作备注，不执行，也不需要改动 `ap-pack/1`、`ap-pack/2` 或媒体清单。它独立于生成的 `pack.json`，因此重建素材和清单不会重置私人属性。更新私人包时应保留这个标记，避免用删除整个目录后重新复制的方式遗失它。

仓库内的私人包还必须在根 `.gitignore` 的受管区块中登记整个目录：

~~~gitignore
# BEGIN HAP PRIVATE PACKS
/packs/example-private/
# END HAP PRIVATE PACKS
~~~

登记后的私人包应始终留在本机和私人备份中。公开候选必须排除这些包的复制件、参考素材和派生文件。

`.private` 与受管忽略区块不一致时，发布检查和公开导出都会失败。即使有人误删标记，忽略清单仍保留保护；即使强制 Git add 绕过忽略规则，索引检查仍会报告错误。

## 2. 设为私人包

在仓库根目录执行，需要 Python 3.10+ 和 Git：

~~~powershell
python -B scripts\pack_distribution.py set-visibility example-private private
python -B scripts\pack_distribution.py check
~~~

参数也接受仓库相对目录（如 `packs\my-companion`）或其绝对路径，但只接受仓库 `packs` 的直接子目录。

工具会创建 `.private`、维护受管忽略区块，并对该目录执行 `git rm -r --cached --ignore-unmatch`。`--cached` 只移除 Git 索引记录，**保留磁盘文件和未提交的素材修改**；这会产生待提交的删除记录，使下次提交不再包含该包。工具不会改动素材、包版本、制作凭据或播放设置。

如果该包已有另外暂存的版本，工具会先报错，避免丢失暂存内容；请先妥善保存那份索引状态。重复对已处理的私人包执行相同命令是安全的。

查看当前仓库分类：

~~~powershell
python -B scripts\pack_distribution.py list
~~~

恢复公开时，明确执行以下命令，然后自行检查许可和要提交的文件：

~~~powershell
python -B scripts\pack_distribution.py set-visibility my-companion public
git add -- packs/my-companion
~~~

恢复公开只移除标记和对应受管规则，不自动暂存素材。手工为新私人包创建标记时，也要执行 `set-visibility ... private` 以补齐 Git 防护。

## 3. 本机安装和加载

原有安装路径保持有效：

- 工程或便携程序所使用的 `packs\<角色目录>`。
- 用户安装目录 `%APPDATA%\AgentPresence\packs\<角色目录>`，同 id 用户包优先。

用户目录位于仓库之外，不参加本仓库的 Git 同步或默认公开导出。要让程序同时报告它为私人包，也在其根目录保留 `.private`。安装位置与私人属性是两个维度，用户安装包也可以声明为公开。

角色包仍是声明式素材；私人属性不会绕过无可执行代码、资源路径或媒体合法性检查。

本次源码新增 `GET /v1/agent/packs` 和 `GET /v1/agent` 的 `visibility` 字段，取值 `public` / `private`。程序在扫描包时读取标记，私人包仍出现在本机角色列表。此前已发布的程序可继续使用这些目录，但不会返回新增字段；要使用此字段须构建本次源码并正常退出、重新打开程序。Git 隔离和导出检查本身不依赖运行中的程序版本。

## 4. 校验与公开导出

发布前先运行分发检查，再按[制作规范](PACK-AUTHORING.md#8-校验与发布流程)校验每个准备发布的包：

~~~powershell
python -B scripts\pack_distribution.py check
python -B scripts\validate_pack.py packs\my-companion
~~~

分发检查确认标记、忽略规则和 Git 索引一致；素材校验负责媒体与协议。两者用途不同。

公开分发使用专用导出命令，输出目录必须尚不存在：

~~~powershell
python -B scripts\pack_distribution.py export tmp\public-packs-preview --dry-run
python -B scripts\pack_distribution.py export tmp\public-packs
~~~

这个导出工具按可见性筛选，并不审查版权或归档内容。先审查候选文件，尤其是原始 ZIP、参考素材、来源记录、第三方内容和 Git LFS 文件。按[素材授权](../ASSET_LICENSES.md)确认权利，只有明确获准的内容才能纳入发行候选。

输出包含公开包目录和 `pack-distribution.json` 清单，可再将这个新目录压缩或用于发布。不要直接压缩本机整个 `packs`：手工复制或压缩不会理解 Git 忽略规则。

导出会：

- 排除所有私人包和用户安装目录；视频包、图片包使用同一规则。
- 排除工作目录 `.originals`、`.web`、`normalized`、`__pycache__`、`.git`、`qa` 和 `reference`，以及源归档与准备记录。
- 拒绝指向私人或缺失基础包的公开扩展包，避免发布无法独立解析的依赖。
- 拒绝符号链接、Windows junction / reparse point 和公开包内嵌套的私人标记。
- 拒绝复用旧输出目录，避免上次遗留的私人素材混入；复制后复查分类再交付。

`scripts\build.ps1` 只构建程序，不会复制角色包；构建程序后仍应通过上述命令准备公开角色资源。GitHub Actions 的 `Pack distribution boundary` 工作流对 push / pull request 执行分发检查和隔离测试，用来阻止误跟踪私人文件的变更通过检查。它不替代 GitHub 分支保护设置。

## 5. 历史范围与恢复

`.gitignore` 只影响未跟踪内容，单独添加规则不能隔离已跟踪的包；因此工具会同时取消索引跟踪。忽略规则和索引删除需要一起提交并同步，远端当前版本才会相应移除这些目录。

**取消跟踪不会删除旧提交里的文件。** 从已审查的文件准备独立、干净历史的公开快照。公开快照不得包含旧 Git 或 LFS 历史、私有包及其复制件、内部发布记录或未审查的素材。

本机备份应覆盖整个私人目录及其 `.private`。私人包不包含在公开仓库克隆或公开导出中，换机时从个人备份恢复；不要以重新拉取 GitHub 代替私人素材备份。恢复到仓库后重新运行 `set-visibility ... private` 与 `check`。

实现与验证入口：[分发工具](../scripts/pack_distribution.py)、[Git 与导出隔离测试](../scripts/test_pack_distribution.py)、[加载与 API 字段测试](../tests/PackDistributionTests/Program.cs)。

Runtime pack export skips ZIP and other source archives, preparation sidecars
and the QA, reference and working directories. Review the remaining media and
metadata against the release allowlist before assembling the source snapshot.
The export command produces packs only.
