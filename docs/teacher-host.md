# NOVA 老师电脑主机（试点）

主机是房主，主持、计时与计分都发生在这台电脑。电视只需要本机局域网 IP、玩家端口、房间码；不需要管理员令牌，不需要访问学生或成绩文件。教师端旧工作台仍原样保留，用它导出「仅当前题库」，转换步骤见仓库 [课堂课包](teacher-lessons.md)。

## 使用

1. 此包需要 [Microsoft ASP.NET Core Runtime 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)，不是仅 .NET Desktop Runtime。在 Windows 安装与系统架构匹配的官方 ASP.NET Core Runtime，解压整个压缩包。
2. 将已转换的 `.lesson.host.json` 放在本机自己能读写的位置。打开 CMD，先用 `Start-Nova.cmd --list-network` 查看本机候选 IPv4，选择与电视同网的 Wi-Fi 或有线地址，不选 VPN/虚拟网卡。此命令不会启动房间或发送广播。再执行：
   ```bat
   Start-Nova.cmd "C:\Classroom\我的课包.lesson.host.json" 192.168.1.42
   ```
   把地址换成老师电脑在同一 Wi-Fi / 有线网中的实际 IPv4；省略时只供电脑本机验证。CLI 不会擅自改防火墙、绑定到所有网卡或联网找教室。
3. 把主机输出的 IPv4、玩家端口（默认 48110）和 12 位房间码输入电视。至少两位玩家进房，所有座位点就绪，再执行 `open`。如果网络需改防火墙，只允许可信专用网络进入玩家端口，不开放管理端口。访客模式/跨 VLAN 的网络可能隔离设备。
4. `status` 看人数、就绪情况和候场座位编号。电视端在开题前主动离开会释放自己的座位；电视断电或离线没能释放时，老师可用 `remove s3`（替换为显示的座位编号）清掉空座，不必重开房间。开题后不能移除，短暂掉线保留原座位供重连。
5. `open 30` 开第一题；`reveal` 提前揭晓（也可等截止）；`next 30` 开下一题，末题之后进入结算。默认每题 30 秒，允许 5–180 秒；默认时长、答对分数和座位区间由 [静态配置表](configuration.md) 提供。每道题揭晓后主机会显示答对、答错和未答的席位数。结算时按总分显示匿名座位成绩，仅老师终端可见，不保存学生姓名或答卷。`quit` 关闭课堂。主机退出或重启不会保留该房间与成绩。
6. 本包调试用默认走受控局域网明文，不用于公网或共享校园网发行。仅用合成样例做冒烟，不把真实课包、日志、密钥放入代码库。

## Windows 自动验收包

GitHub Actions 的 **NOVA Windows Teacher Host** 在 Windows runner 用含中文和空格的合成课包路径启动解压后的 `Start-Nova.cmd`，实测候场、开题、判分和退出，成功才上传该次参与测试的 ZIP。有成功运行时在该次运行的 Artifacts 查找 `nova-windows-teacher-host`，保存 5 天。这只验证 Windows 回环，不代表实际教室网络、防火墙或电视已经通过。

## 重新打包与验证

仓库根目录运行 `python3 tools/package-teacher-host.py /existing/output/folder/nova-host.zip`。输出框架依赖包，不含运行时、许可证或课包；拒绝覆盖现有包。核心为可移植 IL，Windows `.cmd` 启动器须在 Windows 真正验证。云端通过的是从解压包启动同一主机、跑双端进房、手动开题/揭晓、读取各自的分数、推进题目和关停；不代表已验 Windows 防火墙或电视 APK。


## 让电视发现课堂

可信局域网内可在末尾加 `--discover`：

```bat
Start-Nova.cmd "C:\Classroom\我的课包.lesson.host.json" 192.168.1.42 --discover
```

老师主机只在明确开启且仍在候场时、从指定网卡每约 0.9 秒发送一条小型 IPv4 UDP 房间公告（48112，TTL 1）。公告只有协议版本、房间随机 ID 和玩家端口，不含房间码、课包、管理端口或任何凭据。电视端搜索只监听，不扫 IP 或探测其他设备；点选后填 IP/端口，仍要人工输入房间码。公告不是可信主机身份认证。不支持跨网段发现；学校 Wi-Fi 若阻断广播，继续手输老师电脑 IP。

云端用真实 UDP 套接字在本机回环验证了收发、去重、退出后停止发包；还未验 Windows 防火墙、教室路由器转发或电视真机列表。
