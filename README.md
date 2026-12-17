# RitsuDeathCompat

《杀戮尖塔 2》联机阵亡兼容补丁。用于缓解启用 RitsuLib 后玩家阵亡时的回合卡死，并改善连续出牌时的本机反馈。房主或客户端都可以单独安装，队友无需安装本补丁。

**[下载 v1.2.0 安装包](https://github.com/baiye24/sts2-deathfix/raw/refs/heads/main/downloads/RitsuDeathCompat-1.2.0.zip)** · Windows x64 · 游戏 v0.115.0 PublicBeta · [RitsuLib 0.6.23](https://steamcommunity.com/sharedfiles/filedetails/?id=3747602295)

## v1.2.0 出牌反馈

- **客户端**提交出牌后，待房主确认的牌会立即缩小，按提交顺序排开。此时可以按原版允许的操作继续出牌。收到确认后由游戏接管，取消时走原版回手流程。
- **房主和客户端**每次重排手牌只读取一次可见手牌列表，加快卡牌移动，将出牌队列的位置、缩放和透明度动画从 350 毫秒缩短到 120 毫秒。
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

在 `%APPDATA%\SlayTheSpire2\logs\godot.log` 中搜索下面两条记录，可分别确认阵亡兼容和出牌界面补丁已加载。

```text
[RitsuDeathCompat] 1.2.0 installed for Host/Client
[RitsuDeathCompat] 1.2.0 local card feedback installed
```

关闭 RitsuLib 时补丁不生效。卸载时退出游戏并移除 `mods/RitsuDeathCompat` 文件夹即可。需要回退时可覆盖安装 [v1.1.0](https://github.com/baiye24/sts2-deathfix/raw/refs/heads/main/downloads/RitsuDeathCompat-1.1.0.zip)。

## 阵亡兼容与验证范围

多人战斗中，阵亡和回合交接相关方法执行完整的监听器回调。保留 v1.1.0 的处理方式，只有阵亡清牌时才对移牌事件恢复完整回调，普通出牌、抽牌和弃牌继续使用 RitsuLib 的优化。单人模式保持原有行为。

补丁只作用于本机，无法替卡住的队友发回合确认。其他模组及游戏版本仍需满足原版联机要求。

已用上述版本的游戏和 RitsuLib 程序集离线核对界面补丁、动画参数、手牌列表复用和阵亡清牌逻辑。在模拟三人联机中，回合等待全部三人确认后才继续。尚未验证实际画面和多机联机表现。

## 从源码构建

使用 .NET 9 SDK，传入本机游戏安装目录。

```powershell
dotnet build .\RitsuDeathCompat.csproj -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Slay the Spire 2"
```

从 `bin/Release/net9.0/` 取出上面列出的 DLL 和 JSON。构建引用游戏目录内的 `sts2.dll`、`0Harmony.dll` 和 `GodotSharp.dll`，安装包不包含这些依赖。
