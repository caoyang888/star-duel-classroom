# GameFramework-Next 兼容性检查

按确认采用 [Alex-Rachel/GameFramework-Next](https://github.com/Alex-Rachel/GameFramework-Next/tree/4f2fbfa6fc0eb0bfa55c92fd51df295eae3de4b3)，锁定 4f2fbfa。它是完整 Unity 工程，不是可以直接加进 manifest 的单个 UPM 包。上游使用 Unity 2021.3.24f1，NOVA 使用团结 2022.3.62t20；不是同一构建环境。

| 上游内容 | NOVA 首次接入计划 |
|---|---|
| Procedure、FSM、Event、ReferencePool | 先运行实际源码的进场、事件、退出测试。后续接管 TV 界面流程；房主权威规则仍独立。 |
| YooAsset 2.1.1、UniTask 2.5.4 | 上游为嵌入包，程序集按 GUID 引用。用冻结源码先验内置离线资源，不开热更。 |
| Scriptable Build Pipeline | 上游 manifest 写 1.20.2，YooAsset 依赖 1.21.21，旧锁表实际解到 1.21.21。 |
| URP 12.1.11、TextMesh Pro 3.0.6 | 只作为兼容记录，不导入上游 demo 的渲染管线与资源。 |
| HybridCLR | 不引入首次冷启动或 TV 验收。上游 manifest Git URL 不锁版本，旧 lock 有 hash，仅记录。 |

## 实测退出问题

用冻结上游源码跑流程，进场、切状态、投递排队事件正常，但关闭时课堂流程没有收到退出回调。原因是创建模块时写了类型索引与轮询队列，漏写用于逐个关闭的模块链表。

[局部补丁](../Config/GameFrameworkPatches/0001-register-created-module-for-shutdown.patch) 只补齐链表注册，保留上游优先级。修补后关闭流程会触发离开回调，并可建立干净的新模块。测试在临时源码目录应用补丁，不修改上游或 NOVA 团结程序集。

## 重跑

```bash
git clone --filter=blob:none --no-checkout https://github.com/Alex-Rachel/GameFramework-Next.git /path/to/next
git -C /path/to/next checkout --detach 4f2fbfa6fc0eb0bfa55c92fd51df295eae3de4b3
python3 -B tools/check-gameframework-next.py /path/to/next
```

工具从 Git 对象读源码，先复现原版，再运行补丁版。只有独立 C# 核心通过；.NET 10 对上游未使用的旧序列化构造方法仍有弃用警告。首次团结接入仍要单独测 Android IL2CPP 反射保留、YooAsset 内置资源与引用释放，再用 TV 原装遥控器走进房、答题、断线与退出。不能把这个检查点算作引擎通过。

## 编辑器隔离试验包

`python3 -B tools/check-gameframework-next.py /path/to/GameFramework-Next --stage-package /existing/parent/nova-next-core-check` 从锁定 Git 提交生成独立 UPM 本地包，只取核验过的纯 C# 核心源文件和 MIT 许可，应用已审计的退出修补，并在写出前用同一批源代码运行 .NET 回归。不会更改 NOVA 的包清单，也不会覆盖已有目录。使用团结的 Package Manager → Add package from disk，选该目录的 `package.json`，先在单独测试项目导入；这是 B02 的一项测试制品，不是完整框架的替代品。

验证记录：同一上游提交重复生成结果逐文件一致；实际编译、事件处理、流程退出和重启通过。团结尚未运行本地包导入、UI 生命周期、YooAsset 和 IL2CPP。

### 在已安装的团结上分开验证

```bash
python3 -B tools/check-tuanjie-framework.py /path/to/Tuanjie /path/to/next artifacts/framework-editor
```

分别创建空项目和嵌入锁定核心 UPM 的临时项目。后者在编辑器里执行与 .NET 相同的流程开关、事件回收和关闭重启测试，而不只是检查能否编译。退出码为零但没有执行标志不算通过；空项目失败时不再启动框架项目，不误判成框架问题。输出目录须为新目录，记录两份编辑器日志及源码/框架/编辑器版本，不修改任何工作树和实际游戏包。云端已验证入口编排与真实上游核心 .NET 回归；未运行实际团结，也未涵盖实际 UI、YooAsset 或 Android IL2CPP。
