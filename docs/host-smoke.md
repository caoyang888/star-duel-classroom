# 局域网主机 HTTP 验证入口（A03a）

这个检查点跑通一个房间、一题、两到十二个座位的开题和揭晓。同一进程采用串行修改房间状态，使用主机单调时钟、座位凭据、首次交卷锁定和按座位返回分数。不包含教师桌面 UI、WebSocket 广播、课包图片送达客户端、跨进程重连、房间发现或实际 TV 端；不要当课堂发行包用。

## 重跑

必须使用 global.json 锁定的 .NET SDK（Linux/Windows 均可安装），题图合成样例验证用 Python 3 与 Pillow。执行：

```bash
dotnet run --configuration Release --project checks/Nova.Rules.Checks
dotnet build --configuration Release host/Nova.Host
python3 -B checks/check_host.py
```

测试以一次性随机管理员令牌启动两个本机监听端口，用原教师端导出处理器产生的合成题库让两个模拟座位走过：加入、就绪、开题、提交、重复提交、提前揭晓、各自读分。还验证了管理路由不挂在玩家端口，未授权和错误房号不能进入，揭晓之前的响应没有正确项或得分。覆盖的是 HTTP 与 .NET，不是 Unity 编辑器、Windows 安装和遥控器真机。

## 端口和安全边界

- 玩家监听默认 `127.0.0.1:48110`；若是明确的可信内网示范，可以用 `NOVA_PLAYER_BIND` 指定单个局域网 NIC 的 IP，不允许通配地址。
- 老师管理固定回环地址，默认端口 48111，并要求 `Authorization: Bearer` 头里的进程级 64 字符十六进制随机字符串（32 随机字节）；玩家只持自己的凭据。不能暴露给互联网或不可信网段。原始主机课包、管理员令牌和座位凭据不得提交或打入电视包。
- 健康检查 `GET /health`，玩家 `POST /v1/join`、`PUT /v1/ready`、`GET /v1/snapshot`、`POST /v1/submit`。老师 `GET /admin/room` 读房间码、`POST /admin/open` 开题、`POST /admin/reveal` 提前揭晓；到时读取快照也会自动揭晓。
- 后续 A03b/A04 补事件推送、版本协商、顺序号、限流和重连验收；使用原始 HTTP 仅作为受控开发流程。发布前另定目标网络中的链路保护和错误处理策略。
