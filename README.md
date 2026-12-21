# 星穹对决 NOVA · 团结重写

独立重写游戏端，目标引擎为团结 1.11.3（编辑器 ID：`2022.3.62t20`）；原版与教师工作台继续保留在 `main`。
本分支不继承原网页游戏运行时，也不以浏览器或 WebView 作为 TV 游戏客户端。

- [实施任务、依赖与验收](docs/implementation-plan.md) · [总体方案](docs/rewrite-plan.md)
- [一键恢复步骤与持续提交约定](docs/RECOVERY.md) · [当前进度与阻断](docs/STATUS.md)
- [目录规范、导入规则和旧素材迁移](docs/assets.md) · [源素材约定](ContentSource/README.md)
- [教师端课包导入工具](docs/teacher-lessons.md)
- 云端引擎验证：`tools/create-tuanjie-project.sh /absolute/path/to/Tuanjie`
  （需官方团结编辑器及有效许可；脚本不会安装、激活或覆盖现有项目）。
- 当前已建立最小项目骨架、资产结构和批处理导入入口，尚未导入、编译、打包或接入游戏框架。
