# 云端恢复和提交约定

## 以什么为准

- GitHub `caoyang888/star-duel-classroom` 的 `rewrite/tuanjie-nova` 是重写进度的恢复源；`main` 原版教师端保持不变。本地 worktree、下载缓存、会话历史都不作为进度凭证。
- 每个可验证的小阶段提交并推送：先运行该阶段最低测试、检查暂存内容，再使用有意义的中文提交说明。子任务可以在自己的分支落盘，但完成后及时合并并推重写主线，不留只存在临时盘的 worktree。遇到中断风险、阶段很长或转交，先推明确标记的检查点，不能当成阶段验收。禁止强推、禁止推到 `main`；有非快进冲突先 fetch，保留双方，在确认内容后正常合并或变基。
- 每次交接只更新 `docs/STATUS.md`：当前阶段、成果、验证命令和结果、阻断及下一步。提交后用 `git ls-remote origin refs/heads/rewrite/tuanjie-nova` 对比本地 HEAD。远程值不一致，不报告已备份。

## 从空白云端恢复

1. 跑下列命令，先看到重写分支的最新提交，再开始工作。只改重写版时，连原版都不必下载到工作区。

   ```bash
   git clone --single-branch --branch rewrite/tuanjie-nova https://github.com/caoyang888/star-duel-classroom.git nova-rewrite
   cd nova-rewrite
   git log -1 --oneline
   git status --short --branch
   cat docs/STATUS.md
   ```

2. 若需对照教师端，再单独取原版引用并建立独立工作区：

   ```bash
   git fetch origin refs/heads/main:refs/remotes/origin/main
   git worktree add --detach ../nova-teacher origin/main
   ```

3. 重跑轻量检查：`for f in tools/*.sh; do bash -n "$f" || exit; done`、`git diff --check`、`python3 -m json.tool UnityProject/Packages/manifest.json`。主机、表和协议进入实现后，把 .NET SDK、Luban、依赖锁和对应测试命令一并纳入 Git。未锁定或未验证的版本不写成已可用。
4. 只有需要引擎的任务才恢复编辑器。优先选能跨会话保留磁盘的 Linux 构建机；当前临时云端已实测重新附加后下载文件丢失，不再原地反复下载。将编辑器工具缓存挂到持久盘，并保留 SDK/NDK/JDK 版本清单，不能把本地安装路径当唯一依赖。
5. 在合适的 Linux 云机运行 `tools/install-tuanjie-linux.sh /absolute/persistent/cache` 下载锁定的 **团结 1.11.3 / 2022.3.62t20**，然后用 `tools/create-tuanjie-project.sh /绝对路径/Tuanjie` 验证项目导入。官方 Linux 编辑器包 3,735,530,632 字节；脚本校验长度和 XZ 完整性，不等同发布方签名验证。构建节点需有效的团结许可，不复用他人账号或机器许可证，Android 模块和工具链待初次安装确认后锁版本。下载失败先续传，不自动改用其他版本。
6. 导入、框架启动、Android 构建和电视真机分别记录。编辑器导不进不阻塞无引擎代码，但不冒报 APK 或实机通过。优先存构建命令、首个失败摘要与版本；能发布的构建产物可放受控的 CI 工件库，避免 Git 和重复传输。

**绝不提交**：许可证、令牌、签名文件、真实学生资料、引擎安装包、Unity 缓存、生成的 APK 和私密日志。保留可重建的源文件、依赖声明、工具版本、合成样例和测试。大型或授权不明的资源不上传这个公开分支。

### 无引擎测试工具恢复

若回收后 .NET 不在，使用 global.json 固定的 10.0.405。官方 Linux x64 安装包见 [微软下载页](https://dotnet.microsoft.com/en-us/download/dotnet/thank-you/sdk-10.0.405-linux-x64-binaries-targz)，首次已在云端对照官方发布元数据验 SHA-512。把缓存放在工作区以外的持久工具盘；在只读 HOME 环境给 .NET 一个可写的 `HOME`、`DOTNET_CLI_HOME`、`XDG_RUNTIME_DIR` 和 `XDG_DATA_HOME`（不需要管理员权限）。运行命令见 [主机验收](host-smoke.md)，这条路不依赖团结。
