# RitsuDeathCompat

《杀戮尖塔 2》联机阵亡兼容补丁。用于缓解启用 RitsuLib 后玩家阵亡时的回合卡死，改善本机连续出牌反馈，并减少房主广播出牌确认前的等待。**房主可单独安装，队友无需安装本补丁。**

**[下载 v1.5.0 安装包](https://github.com/baiye24/sts2-deathfix/raw/refs/heads/main/downloads/RitsuDeathCompat-1.5.0.zip)** · Windows x64 · 游戏 v0.115.0 PublicBeta · [RitsuLib 0.6.23](https://steamcommunity.com/sharedfiles/filedetails/?id=3747602295)

## v1.5.0 客户端出牌

- 你加入别人房间时，本机通过 Steam 发出的出牌请求使用 `ReliableNoNagle`，减少等待合包的时间。房主和其他玩家无需安装。不会尝试跳过房主确认或重复发包。
- 客户端的入队动画从 120 毫秒缩短到 80 毫秒。多人模式省去三类重复的队列轮询和空队列日志，保留警告与错误。使用 `-log` 或 `--verbose` 启动时保留详细轮询日志。
- 在 `[RitsuDeathCompat.Net]` 中看 `ackMs` 和 `acks`。前者是本机开始发送出牌请求到本机处理对应入队确认的平均值/峰值，单位为毫秒。后者是本次统计匹配的确认数。只统计本机玩家、同一卡牌战斗编号与目标、30 秒内收到且能匹配原请求的确认。计时不包含后续排队、执行和动画，也不能单独代表房主处理时间。
- 已在本机程序集上离线验证连续出牌、确认匹配和发送异常恢复。未实测多机提速或联机同步。

## v1.4.0 收包优化与延迟定位

Steam 收包和游戏分发消息时，先检查日志级别，省去未启用的批次、单包和消息日志格式化。保留原版网络轮询频率、收包顺序、回调和释放流程。使用现有连接采集数据，不额外发包。

在 `%APPDATA%\SlayTheSpire2\logs\godot.log` 搜索 `[RitsuDeathCompat.Net]`。持续收包时，每条连接约 10 秒汇总一次。`Host` 或 `Client` 表示本机角色，`peer` 为本次会话中按连接出现顺序分配的临时编号。统计行不包含 Steam ID、IP 或消息内容。

| 字段 | 如何理解 |
| --- | --- |
| `steamRttMs` | [Steam 报告的连接往返延迟](https://partner.steamgames.com/doc/api/ISteamNetworkingSockets#GetConnectionRealTimeStatus) |
| `gameRttMs` | 游戏平滑后的心跳往返延迟，含网络和两端轮询、处理时间 |
| `inboxMs` | 从 Steam 收到消息到本机开始处理的估计等待时间，每条连接每秒最多采样 4 次 |
| `dispatchMs` | 本机处理一次收包回调的同步耗时，含该回调触发的同步工作 |
| `replyMs` | 房主开始处理队友的请求，到本次出牌确认交给 Steam 的耗时。只统计在同一次收包回调内完成的广播，不含队友收包和画面结算 |
| `plays`、`packets` | 本次统计中的队友出牌确认样本数、成功处理的包数 |

时间单位为毫秒，后三项耗时以“平均值/峰值”显示。`n/a` 表示没有有效样本。客户端通常没有 `replyMs`。两项 RTT 都高且本机耗时低时，优先排查网络线路。`inboxMs` 经常偏高时，检查本机掉帧或主线程繁忙。`replyMs` 偏高时，重点看房主请求处理和广播耗时。

两项 RTT 的采样和平滑方式不同，直接相减无法算出游戏处理时间。`replyMs` 与 `dispatchMs` 有重叠，也不能相加。单端安装无法测量对方电脑内部的耗时。

## v1.3.0 房主端出牌优化

1. 房主收到请求后，先检查调试日志级别。关闭相应日志时，省去请求处理、入队广播和 Steam 发送前为日志查询卡牌、构造字符串的开销。
2. 当房主通过 Steam 广播出牌确认时，使用 [ReliableNoNagle](https://github.com/ValveSoftware/GameNetworkingSockets/blob/master/include/steam/steamnetworkingtypes.h#L916-L928)，让 Steam 尽快发送，减少等待小包合并的时间。仍使用原版可靠通道，由游戏决定接收人、内容和发送顺序。
3. 队友仍需等房主确认才能结算。补丁不会提前执行、代发确认或改变回合条件。队友发往房主的请求、网络线路和队友本地画面不受本机补丁控制。

只有安装补丁的玩家担任房主时，队友才可能受益于这项优化。实际改善取决于等待发生在哪一端。Steam 仍可能受网络拥塞和发送队列影响，详见 [Steamworks 发送说明](https://partner.steamgames.com/doc/api/ISteamnetworkingSockets#FlushMessagesOnConnection)。

## 保留 v1.2.0 本机出牌反馈

- **客户端**提交出牌后，待房主确认的牌会立即缩小，按提交顺序排开。此时可以按原版允许的操作继续出牌。收到确认后由游戏接管，取消时走原版回手流程。
- **房主和客户端**每次重排手牌只读取一次可见手牌列表，加快卡牌移动，将出牌队列的位置、缩放和透明度动画从 350 毫秒缩短到房主 120 毫秒、客户端 80 毫秒。
- 缩小的牌表示已提交。能量、伤害、随机数和出牌顺序仍由原版处理。补丁不重复发包、不跳过确认，也不会降低 Steam 网络延迟。

## 安装与升级

1. 完全退出游戏。在 Steam 库中右键游戏，选择“管理” → “浏览本地文件”。
2. 解压安装包，将 `RitsuDeathCompat` 文件夹复制到游戏的 `mods` 目录。升级时替换原有补丁文件，保留创意工坊里的 RitsuLib。
3. 在模组列表启用 RitsuLib 和「RitsuLib 联机阵亡兼容补丁」。如果更改了勾选，完全退出游戏后再启动。

安装后应有这两个文件。

```text
mods/
└── RitsuDeathCompat/
    ├── RitsuDeathCompat.dll
    └── RitsuDeathCompat.json
```

在 `%APPDATA%\SlayTheSpire2\logs\godot.log` 中搜索下面五条记录，可分别确认阵亡兼容、出牌界面、房主端优化、收包计时和客户端请求优化已加载。

```text
[RitsuDeathCompat] 1.5.0 installed for Host/Client
[RitsuDeathCompat] 1.5.0 local card feedback installed
[RitsuDeathCompat] 1.5.0 host card relay installed
[RitsuDeathCompat] 1.5.0 Steam receive timing installed
[RitsuDeathCompat] 1.5.0 client card requests installed
```

关闭 RitsuLib 时补丁不生效。卸载时退出游戏并移除 `mods/RitsuDeathCompat` 文件夹即可。需要回退时可覆盖安装 [v1.4.0](https://github.com/baiye24/sts2-deathfix/raw/refs/heads/main/downloads/RitsuDeathCompat-1.4.0.zip)。

## 阵亡兼容与验证范围

多人战斗中，阵亡和回合交接相关方法执行完整的监听器回调。保留 v1.1.0 的处理方式，只有阵亡清牌时才对移牌事件恢复完整回调，普通出牌、抽牌和弃牌继续使用 RitsuLib 的优化。单人模式保持原有行为。

补丁只作用于本机，无法替卡住的队友发回合确认。其他模组及游戏版本仍需满足原版联机要求。

已用上述版本的游戏和 RitsuLib 程序集离线核对界面补丁和阵亡清牌逻辑。模拟两条连接时，延迟分别统计，Steam 读数缺失时显示 `n/a`。模拟三次连续出牌时，每次都先广播一次再本地入队。模拟发送失败后，下一次普通发送仍使用原有参数。模拟三人战斗中，回合等待全部三人确认后才继续。尚未实测多机 Steam 联机的延迟、画面和同步表现。

## 从源码构建

使用 .NET 9 SDK，传入本机游戏安装目录。

```powershell
dotnet build .\RitsuDeathCompat.csproj -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Slay the Spire 2"
```

从 `bin/Release/net9.0/` 取出上面列出的 DLL 和 JSON。构建引用游戏目录内的 `sts2.dll`、`0Harmony.dll`、`GodotSharp.dll` 和 `Steamworks.NET.dll`，安装包不包含这些依赖。
