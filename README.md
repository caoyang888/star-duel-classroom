# 星穹对决 NOVA · 团结重写

独立重写游戏端，目标引擎为团结 1.11.3；原版与教师工作台继续保留在 `main`。
本分支不继承原网页游戏运行时，也不以浏览器或 WebView 作为 TV 游戏客户端。

- [实现范围、数据设计与验收](docs/rewrite-plan.md)
- 云端引擎验证：`tools/create-tuanjie-project.sh /absolute/path/to/Tuanjie`
  （需官方团结编辑器及有效许可；脚本不会安装、激活或覆盖现有项目）。
- 当前仅有重写计划与引擎初始化入口，尚未导入、编译、打包或接入游戏框架。
