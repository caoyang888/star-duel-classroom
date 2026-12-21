# 配置表：静态玩法与课包独立

修改 `Config/Data`，不手改生成文件。Schema 用 XML，源数据目前是版本库可读的 JSON；需要由策划维护更多行时可为对应表换成 Luban 支持的 Excel 源，运行时 JSON 合同不用变。

| 配置 | 导出目标 | 当前用途 |
|---|---|---|
| `classroom-rules.json` | Host JSON + Luban 生成的 C# | 房主控制答对分值、人数下限/上限、老师未指定时的题目秒数 |
| `tv-mode/<mode-id>.json` | Client JSON，镜像进团结 Resources | 模式标题、默认主题和备用主题 |
| `tv-theme/<theme-id>.json` | Client JSON，镜像进团结 Resources | 标题安全区、底色、正文、面板、选中与焦点配色 |
| `*.lesson.host.json` | 不经过 Luban，单独导入 | 老师自己的题面、图片、正确选项，仅主机读取；不进 Git 或电视包 |

现在只有课堂对战玩法，随包提供深蓝 `nova-pilot` 和暖色 `nova-ember` 两套基础配色。编辑器的 `ClassroomPilotView → Preferred Theme Id` 留空用默认主题，填 `nova-ember` 后重新运行即可在试点切换。未知主题回退到当前模式默认；模式引用不存在的主题直接阻断导出。第二个模式复用相同主题已经用合成表验证，不代表第二玩法已经实现。舞台预制体、角色演出、音效与 YooAsset 资源尚未接入。

不要把旧教师端导出字段直接变成游戏静态字段。客户端不消费 Host 表，资格、时钟、分数均由房主判定。

## 重新生成

1. 安装 `global.json` 锁定的 .NET SDK。下载 [Luban v5.2.0 官方发布包](https://github.com/focus-creative-games/luban/releases/tag/v5.2.0) 的 `Luban.7z`，用 `Config/luban.lock.json` 所列 SHA-256 校验，再用 7-Zip 解压到工具缓存。版本和运行时来源也记在该锁文件；不提交工具二进制。
2. 从项目根目录执行：
   ```bash
   python3 -B tools/generate-config.py --luban-dll /path/to/Luban.dll
   python3 -B tools/generate-config.py --luban-dll /path/to/Luban.dll --verify
   dotnet build -c Release host/Nova.Host
   python3 -B checks/check_luban_rules.py --luban-dll /path/to/Luban.dll
   dotnet run -c Release --project checks/Nova.Television.Checks
   ```
3. 生成器分别走 Host 和 Client 目标，校验产物名单、模式 ID、人数关系和 Client 字段隔离，校验无误才写文件。规范化生成代码格式方便 Git 审查。`--verify` 从原始表重跑并逐字节比对产物，包括团结镜像。

主机包内置生成的规则表；缺表或无效时拒绝开房。开发覆盖可用 `NOVA_RULES_FILE` 指定另一份 Luban 生成的 Host JSON。Luban 生成 C# 的最小 .NET JSON 运行类型来自锁定的官方 MIT 样例，保留许可。
TV 状态层已验证读取真实导出的客户端表；团结包缺表或表损坏时输出警告、用试点安全默认值，实际渲染与 IL2CPP 仍需要引擎验证。
