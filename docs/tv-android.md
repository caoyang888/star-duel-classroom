# Android TV 遥控器试点

## 生成试点 APK 的代码路径

1. 团结使用仓库锁定版本，菜单 **NOVA → Create Classroom TV Pilot Scene**。增加场景到 Android Build Settings；入口用 **Activity**（非 GameActivity），导出到独立 Gradle 工作目录。
2. 导出完成后执行 `python3 tools/prepare-tv-export.py /path/to/gradle-export`。它保留 Unity Activity 原配置和 metadata，在导出副本更换 Activity、打开横屏与 TV 启动入口、声明 Internet 和无需触摸屏，接入 Java 桥和试点启动图。普通 Android、Windows 和仓库的原版教师端不受影响。
3. 仅用于受控局域网试点：导出工具允许明文 HTTP/WS，不能用这套网络设置直接上线。使用随团结安装的 Android SDK/NDK/JDK 对该 Gradle 工程构建；机构环境准备后记录实际工具版本和构建日志，不能把 Python 导出测试当作 APK 已生成。

参考 [Unity 自定义 Android Activity](https://docs.unity3d.com/2022.3/Documentation/Manual/android-custom-activity.html) 与 [Android TV 入口和触摸声明](https://developer.android.com/training/tv/start/start)。

## 如何验收

- 先用原装遥控器进房；输入 IP/房间码、待机与弹窗保留普通 Unity 焦点与 Android IME 路径。游戏内才截获已登记的方向、返回、确认、顶排/小键盘 1–4，不吃音量、Home、退格、其他数字。返回打开离开确认；不应从输入框直接误交卷。
- 单选、带/不带数字键多选各走一遍；按住数字直到下一道题、把游戏切到后台再回前台、断网恢复后立即按选项，验证松开后重新按才生效。桥只发送初次按下与一次松开，Activity 与 Unity 间使用捕获代号过滤旧消息。
- 桌面键盘回退仍保留。不同厂商可能不给应用分发数字键；原装遥控器未测时不能宣告支持该机型，ADB 按键注入只用作调试。

## 无引擎回归

```bash
out="$(mktemp -d)"
javac --release 8 -d "$out" android/tv-pilot/RemoteKeyPolicy.java checks/android/RemoteKeyCheck.java
java -cp "$out" net.novaclassroom.tv.RemoteKeyCheck
python3 -B checks/check_tv_export.py
dotnet run -c Release --project checks/Nova.Television.Checks
```

以上覆盖输入路由逻辑、C# 消息过滤和合成 Gradle 导出清单。没有编译 `NovaTvActivity` 所需的真实 Android/团结类库，没实机、没 APK。

## 已安装团结的机器上批量导出

从仓库根目录运行 `python3 -B tools/export-tv-pilot.py /absolute/path/to/Tuanjie artifacts/tv-debug --font /absolute/path/to/NotoSansCJKsc-Regular.otf`。需要 Python 3.12+、锁定版本的团结和 Android 模块；`artifacts` 必须已存在，`tv-debug` 不得已存在。脚本只导出已提交的工程，在临时副本生成场景，不改主工作区的 Assets、设置或缓存。首次打开编辑器会自动生成设置、场景和包锁；若这些本地修改不需要进入试点 APK，可明确在命令末尾加 `--committed-only`。此选项只使用同一 HEAD 的工程、版本、Android 桥和后处理脚本，不提交、覆盖或撤销本地文件；有业务修改需先提交再导出。保留来源提交、团结导出日志与接好遥控器的 Gradle 工程。用 Android Studio 打开生成的 `gradle/` 后仍需构建调试 APK、安装并用原装遥控器验证。此命令还没有在合资格的团结节点运行通过。


### Gradle 产出 APK 后先查包

```bash
python3 -B tools/check-tv-apk.py /path/to/launcher-debug.apk --apkanalyzer /path/to/android-sdk/cmdline-tools/latest/bin/apkanalyzer
```

用构建机的 [Android SDK APK Analyzer](https://developer.android.com/tools/apkanalyzer) 读取成品的清单和 DEX，不拿导出前 XML 代替。检查合并后唯一的电视入口、横屏入口类对应的遥控器代码、启动图引用、无触屏要求、网络权限和调试明文设置。通过后把产物 SHA-256 和导出目录的 `source-commit.txt` 一起记录；检查不负责验证签名、ABI、字体显示、IL2CPP 或框架运行。安装后从电视主界面而非 ADB 启动，再按下方遥控器用例跑完；另记机型、系统和固件、Noto 字体显示及舞台效果。
目前这个检查只通过模拟分析器的回归，没有实际 APK。

### IL2CPP 的保留清单

电视端 JSON 通过反射绑定 DTO，`Runtime/Television/link.xml` 只保留协议和主题表的具体契约，不保留整个程序集。纯 C# 回归按编译后的 `DataContract` 集合检查覆盖，缺项或重复项会失败。JNI 入口继续使用 `[Preserve]`。这不代替 IL2CPP 真机验证，首次构建后要实际检查进房、推送、交卷、揭晓、主题与遥控消息。

### 电视中文字体

使用 [Noto CJK Sans2.004 的官方静态简中 Regular OTF（16.4 MB）](https://raw.githubusercontent.com/notofonts/noto-cjk/523d033d6cb47f4a80c58a35753646f5c3608a78/Sans/OTF/SimplifiedChinese/NotoSansCJKsc-Regular.otf)。同一文件可跨工作区复用；导出不自动下载。导出前验证字节数和固定 SHA-256，再复制到临时项目；编辑器将字体绑定到试点场景，字体不能导入时停止导出，不回退到设备字体生成 APK。许可和版权声明随游戏 StreamingAssets 分发。编辑器单独预览没有提供此字体时，仍可使用已有系统字体回退。

云端可离线验证复制、许可和常用字符覆盖；字体是否进入 APK、电视中文是否清晰、实际题库的特殊字符覆盖和运行时内存，必须在真实构建和电视上核对。

### 遥控器分阶段验收

答题时直接按数字；揭晓时屏蔽多余的按键避免误操作。候场、结算和退出确认只由 Android 原生桥接管返回键，方向与确认交给 UI 焦点；长按返回不能连续打开和关闭弹窗。结算默认聚焦「离开课堂」，退出弹窗默认聚焦「继续课堂」。若替换新版 Activity，必须同时更新 Unity C# 桥（`novaConfigureRemoteMode`）；二者随同一 Gradle 脚本打包。

真机验收：候场用遥控器就绪；结算方向/确认打开退出确认；保持返回键按下验证不连跳；释放再按返回应关闭确认并恢复焦点；回到答题验证 1–4 和多选确认。Java/C# 策略测试已覆盖按键归属、长按和阶段切换；原装遥控输入与原生 UI 焦点需上电视验证。
