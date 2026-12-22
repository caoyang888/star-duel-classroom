# NOVA 单电视课前联调

这个下载包含通过 Windows 自动验收的主机 ZIP、**同一次验收实际使用的四题合成课包**和本说明。不含电视 APK，不需要 Python 或真实题库。

1. 在已获允许运行软件的 **Windows 11 老师电脑**上准备与系统架构匹配的 [ASP.NET Core Runtime 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)。Windows 7/8.1 不支持；其他 Windows 版本先查 [微软支持表](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)。原教师端可继续离线使用，但不能替代这个联机主机。
2. 解压主机 ZIP，把同一下载里的 `Nova-Pilot.lesson.host.json` 放到 `Start-Nova.cmd` 旁边。从该目录打开 CMD。先运行 `Start-Nova.cmd --list-network`，选与电视同网的 Wi-Fi 或有线 IPv4，不用 VPN 或虚拟网卡。
3. 在第一个 CMD 开房（替换示例 IP）；在第二个 CMD 使用主机打印的真实玩家端口和房间码，加入一个只就绪、不答题的试点席：

   ```bat
   Start-Nova.cmd "Nova-Pilot.lesson.host.json" 192.168.1.42
   Start-Nova.cmd --pilot-seat 192.168.1.42 48110 YOUR_ROOM_CODE
   ```

4. 有真实试点 APK 后，在同一可信局域网上从电视主界面打开应用，手输地址、端口和房间码，按遥控器确认就绪。主机 `status` 看见两席均就绪才 `open 30`。试单选数字、多选数字后再确认、`reveal` 判分、`next 30` 读图和结算，并断开网络再接回，确认恢复同一座位。第二个席位是试点程序，不能算第二台真机，未答和零分也正常。
5. 如果电视找不到主机，确认两台设备不是在隔离的访客网络，找校方管理员确认应用和玩家端口的访问权限。不要关闭防火墙或暴露管理端口。结束后在主机输入 `quit`。
