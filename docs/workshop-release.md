# Steam 创意工坊发布

核对 `src/StaticSingleAnthony.Mod/StaticSingleAnthony.json` 中的版本号，并把对应提交推送到 GitHub 的 `master`。在 GitHub **Releases → Draft a new release** 为该提交选择或创建与版本一致的标签（本版为 `v0.2.0`），将正式版设为 **Latest** 并发布。本机轮询 GitHub 的最新正式 Release。单独推送标签、保存草稿或发布预览版都不会上传工坊。

GitHub Actions 会校验标签、提交和清单版本，并运行无头测试。通过后，Windows 发布端会在下次轮询时拉取同一个提交，使用机器上安装的游戏引用构建 Release，再调用 Mega Crit 的 ModUploader。工坊内容包含宿主 DLL 和 Mod 清单。Steam 更新说明附带版本、提交和 GitHub Release 链接。常规更新只需操作 GitHub Release 页面。

首次发布会创建一个**私有**工坊条目，使用 Mod 清单中的说明和仓库的 `workshop/image.png` 封面。可在 Steam 中预览并调整可见性。之后发布会读取同一个 `mod_id.txt`，继续更新该条目，并沿用 Steam 中设定的可见性和说明。替换仓库中的封面即可在下一次发布时更新封面。

## 一次性设置 Windows 发布端

使用发布账号所在的 Windows 用户安装 .NET 10 SDK、Git、PowerShell 7.3 或更高版本及游戏，订阅并安装 RitsuLib。保持 Steam 客户端在这个 Windows 会话里登录。若 Steam 提示接受工坊条款，在 Steam 中完成操作。

在 PowerShell 7 中从仓库根目录运行一次 `./scripts/install_workshop_publisher.ps1`。游戏路径不同的时候用 `-GameDirectory` 指定。安装器下载固定版本的官方上传器、校验 SHA-256，并注册当前用户的 Windows 计划任务。默认每 10 分钟检查一次，用户登录时也会检查。公开仓库的 GitHub Actions 始终运行在 GitHub 托管机器，Steam 登录保留在 Windows 客户端。

轮询在后台运行。正式版通过 CI 且 Steam 客户端就绪后，才打开控制台显示拉取、构建和上传进度。发布结束后窗口保留 10 秒，完整输出可随时在发布目录的 last-publish.log 中查看。已有安装可重新运行安装器来更新任务的启动方式。

计划任务运行安装时复制的脚本。修改发布脚本后重新运行安装器，并沿用原有参数（例如 `-DirectGitHub`）。安装器优先使用系统安装的 PowerShell 7，可用 `-PowerShellPath` 指定其他长期可用的安装位置。

## 状态与重试

- 任务名为 `StaticSingleAnthony Workshop Publisher`，目录为 `%LOCALAPPDATA%\StaticSingleAnthonyWorkshop`。查看 `last-run.log` 和 `workspace\mod-uploader.log` 了解执行结果。
- CI 未通过时修复原因并重新运行对应的 GitHub Actions，发布端会在验证通过后继续。若 Steam 尚未登录，任务等待下次轮询。
- 备份 `workspace\mod_id.txt` 和 `published.json`，迁移机器时将两者放入新发布端相同位置。首次上传中断且没有 ID 文件时，先检查 Steam 我的工坊条目和上传日志。若已创建，将正确 ID 写入 `workspace\mod_id.txt` 后重跑任务。只有确认没有创建条目时，才移除 `item-creation-pending.txt` 以重试首次创建。
- 需要回退时，以更高版本发布已确认可用的代码。发布端只处理比最后一次上传版本更新的正式 Release。

[Mega Crit ModUploader](https://github.com/megacrit/sts2-mod-uploader) · [GitHub Release 工作流事件](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#release)
