# 自动化脚本

此目录存放项目维护与发布脚本。除非另有说明，请从仓库根目录执行命令。

## 前置条件

- PowerShell 脚本需要 PowerShell 7（`pwsh`）
- 构建脚本按目标检测所需工具；完整发布还需要 `bun`、`.NET SDK`、`7z.exe`、Docker、`od` 和 Codex CLI（选择 OpenCode 时需要 OpenCode）
- 发布会提交、推送分支与标签，并上传安装包和 Docker 镜像。执行前请确保工作区无未提交变更

## 公开脚本

| 脚本 | 作用 | 用法 |
| --- | --- | --- |
| `debug-backend.ps1` | 启动、停止或刷新当前仓库的 Debug / Server 后端服务 | `pwsh -NoProfile -File ./scripts/debug-backend.ps1 refresh` |
| `build.ps1` | 构建桌面端、服务端安装包和 Docker 镜像 | `pwsh -File ./scripts/build.ps1 -Target All` |
| `publish.ps1` | 更新版本、构建并上传产物、发布版本文档和 Git 标签 | `pwsh -File ./scripts/publish.ps1 [vX.Y.Z]` |
| `new-version-doc.ps1` | 基于上一版本后的 Git 提交生成中英文版本说明，并发布文档分支 | `pwsh -File ./scripts/new-version-doc.ps1 -Version X.Y.Z` |
| `docker-deploy.sh` | 使用已构建的 Linux 服务目录构建并启动 Docker Compose | `(cd build && bash ../scripts/docker-deploy.sh)` |
| `index-official-site.ps1` | 检查官网收录提交配置，预留搜索引擎收录入口 | `pwsh -File ./scripts/index-official-site.ps1` |

`publish.ps1` 不带版本参数时，会显示从当前可达版本标签计算出的下一 patch 版本。直接回车使用默认值，也可输入 `X.Y.Z` 或 `vX.Y.Z`。它在同一 PowerShell 进程中调用：

```powershell
& ./scripts/build.ps1 -Target All -PushDockerImage -UploadArtifacts
```

构建成功后，脚本提交版本文件，再调用 `new-version-doc.ps1` 发布文档。仅在版本文档发布成功后才会推送 `master` 和新版本标签。

Docker 构建自动探测 Windows 的 `7890` HTTP 代理端口，每个地址最多等待 2 秒。可连接时通过构建参数提供给依赖安装步骤，否则直连。代理启用后安装失败会终止构建并保留错误。生成的镜像运行时默认直连。本机 Docker 使用 `host.docker.internal`，WSL 镜像网络使用回环地址与 host 构建网络，NAT 模式使用 Windows 网关地址。

## 内部实现

- `internal/update-release-version.ps1` 由 `publish.ps1` 调用，将三段式发布版本写入服务端、桌面端和前端配置的四段式版本字段
- `internal/update-version-doc.ps1` 由 `new-version-doc.ps1` 调用，写入中英文下载页和更新清单
- `UzonMail.Build.psm1` 是 `build.ps1` 的共享实现模块
- `UzonMail.DockerBuild.psm1` 负责 Docker 构建和远程 Linux 包读取，`UzonMail.DockerProxy.psm1` 负责代理探测与构建参数
- `Dockerfile` 是构建服务端镜像时使用的 Docker 文件

内部脚本与模块不面向直接调用，调用入口和参数由对应公开脚本维护。

## 后端调试

脚本仅支持 Windows，要求 PowerShell 7，可从任意目录调用。操作参数支持 `start`、`stop`、`refresh`，省略时默认为 `start`；也可使用 `-Action` 指定。

- `start`：仅使用已有 Debug 编译产物启动服务，不编译。当前仓库已有服务时报告 PID 并返回，不重复启动、不重新检查健康；缺少产物时启动失败，提示执行 `refresh`。
- `stop`：停止本仓库的服务及其直接托管的 `dotnet run` 进程，无运行实例时正常返回，不要求 .NET SDK。
- `refresh`：更新服务。先验证环境和项目，再停止本仓库旧实例，按插件、数据库、宿主顺序编译，最后启动；未运行时也会编译后启动。单项目编译超时 10 分钟；停止失败不编译，编译失败不启动，不自动恢复旧服务。

`start` 和 `refresh` 要求 .NET 10 SDK。新启动的服务后台运行 Server 配置，等待 GET /api/v1/health 返回 200 Healthy 后退出并保留后端；可通过 `-StartupTimeoutSeconds` 调整默认 120 秒的启动等待。健康表示宿主及启动初始化完成，不持续探测外部依赖。后端代码有修改时统一使用 `refresh`。

[BACKEND_READY] 输出启动进程 PID、服务 PID、真实健康地址及 stdout/stderr 日志路径。日志保存在已忽略的 build/debug-backend 目录。启动失败或就绪前取消只清理本次进程树，保留日志；就绪后不会自动关闭。E2E 可直接调用脚本，不需额外套后台进程。

## 发布记录生成

`publish.ps1` 和 `new-version-doc.ps1` 默认使用已安装并完成认证的 Codex CLI。
通过 `-ReleaseNotesProvider OpenCode` 选择 OpenCode，通过 `-ReleaseNotesTimeoutSeconds` 调整默认 600 秒的生成超时，范围为 1–3600 秒。
模型和认证沿用所选 CLI 的配置。入口会先检查 CLI 及所需参数，生成或校验失败即中止发布，错误包含提供方和失败原因。

```powershell
pwsh -File ./scripts/publish.ps1 v0.24.0 -ReleaseNotesProvider OpenCode
pwsh -File ./scripts/new-version-doc.ps1 -Version 0.24.0 -ReleaseNotesTimeoutSeconds 900
```

内部发布记录模块聚合提示词、CLI 进程管理和双语 JSON 校验。Codex 使用 stdin、只读沙箱、输出 schema 和最终响应文件，OpenCode 使用 stdin 和 JSON 事件流。超时或取消会停止本次进程树并清理临时文件。
文档发布成功后返回 `master`，版本标签明确指向 `master` 提交。合并冲突时保留现场以便处理。