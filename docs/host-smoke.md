# 局域网主机 HTTP 与 WebSocket 验证（A03/A04 主机侧）

这个检查点跑通一个房间、两到十二个座位的多题开答、逐题揭晓和课末结算。同一进程采用串行修改房间状态，使用主机单调时钟、座位凭据、首次交卷锁定和按座位返回分数。不包含教师桌面 UI、跨进程重连、房间发现或实际 TV 端；不要当课堂发行包用。

## 重跑

必须使用 global.json 锁定的 .NET SDK（Linux/Windows 均可安装），题图合成样例验证用 Python 3 与 Pillow。执行：

```bash
dotnet run --configuration Release --project checks/Nova.Rules.Checks
dotnet build --configuration Release host/Nova.Host
python3 -B checks/check_host.py
python3 -m pip install -r checks/requirements-events.txt
python3 -B checks/check_host_events.py
python3 -B checks/check_host_lesson.py
```

测试以一次性随机管理员令牌启动两个本机监听端口，用原教师端导出处理器产生的合成题库让两个模拟座位走过：加入、就绪、开题、提交、重复提交、提前揭晓、各自读分。还验证了管理路由不挂在玩家端口，未授权和错误房号不能进入，揭晓之前的响应没有正确项或得分。覆盖的是 HTTP 与 .NET，不是 Unity 编辑器、Windows 安装和遥控器真机。

## 端口和安全边界

- 玩家监听默认 `127.0.0.1:48110`；若是明确的可信内网示范，可以用 `NOVA_PLAYER_BIND` 指定单个局域网 NIC 的 IP，不允许通配地址。
- 老师管理固定回环地址，默认端口 48111，并要求 `Authorization: Bearer` 头里的进程级 64 字符十六进制随机字符串（32 随机字节）；玩家只持自己的凭据。不能暴露给互联网或不可信网段。原始主机课包、管理员令牌和座位凭据不得提交或打入电视包。
- 健康检查 `GET /health`，玩家 `POST /v1/join`、`PUT /v1/ready`、`DELETE /v1/seat`（仅开题前退出自己的座位）、`GET /v1/snapshot`、`POST /v1/submit`。老师 `GET /admin/room` 读房间码、`POST /admin/open` 开题、`POST /admin/reveal` 提前揭晓；到时由推送或取快照触发自动揭晓。
- 揭晓时快照的可选 `review` 只含本题正确选项和当前座位自己的已交选项，没有其他席位答卷。候场、开题、交卷回执和终局不返回答案；不能回读其他题。题目超时也由主机统一揭晓，并支持同座位断线恢复。

- 教师用 `POST /admin/next` 发送 `{"afterRoundId":"当前已揭晓的轮次ID","seconds":30}` 进入下一题；末题之后同一操作进入 `results`。必须匹配当前轮次，不接受未揭晓时跳题或旧命令重复跳题。每题首次揭晓才累计积分；快照中的 `score` 是本轮分数（揭晓前为空），`totalScore` 为本座位已经结算的累计分。课末快照不再带题面与题图。进程重启不保留成绩。
- 有题图的快照提供 `imageId`，通过 `GET /v1/images/{id}` 用席位 Bearer 凭据取得 PNG。只允许读取当前可见题目的图片，不能提前获取后续题图；不发送教师课包，也不将大图塞进 WebSocket 快照。主机检查 PNG 头部尺寸、大小和内容 ID；原始课包仍应先经过导入工具。
- 玩家推送 `GET /v1/events`：WebSocket 子协议 `nova.v1`，用席位 Bearer 凭据认证。当前为原生客户端通道，拒绝浏览器 Origin；不支持的子协议返回 400 和 `unsupported-protocol-use-nova.v1`。
- 推送为玩家专属的完整快照，不是事件流水。连接后立即发送当前状态，之后仅推送递增的 `revision`；并发状态变化可合并，客户端可跳过旧版快照，不必追补每个序号。`remainingMs` 是生成快照时的剩余时长，客户端可以据此显示倒计时，但主机负责到时揭晓。
- 重连用原凭据重新开 WebSocket，不重新进房；同主机进程内保留座位、已交卷状态与分数。请求回执丢失时用原 `requestId` 和原选项重试，正确的重复提交不会再记分。玩家仍通过 HTTP 发命令，推送通道不接受业务帧。主机重启会失去房间，客户端应明确提示会话已失效；TV UI 尚未接入。
- 主机最多保留 24 条玩家推送连接，关闭或超时释放连接而不释放座位。当前仅在可信内网做受控开发验证；发布前另定链路保护和正式限流策略。

WebSocket 回归用两个实际 WebSocket 客户端覆盖初始快照、同步开题、两个座位各自的提交与分数、赛中断线重连、旧轮次拒收、重复提交、截止自动揭晓（不依赖 HTTP 轮询），以及无凭据、错误版本、浏览器来源和管理端口拒绝升级。

完整课包回归验证两位玩家走完判断、单选、多选、截图 4 题，覆盖旧轮次拒绝、题图鉴权及像素解码、逐题累计、结束页断线恢复；这不是电视解码与显示的真机结果。

可操作的老师电脑包、启动命令和真机边界见 [NOVA 老师电脑主机](teacher-host.md)。本地终端主持仍复用同一个房间模型，不开放管理员网络权限。
