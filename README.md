# RitsuDeathCompat

《杀戮尖塔 2》联机阵亡兼容补丁。用于缓解启用 RitsuLib 后，玩家阵亡时战斗无法进入下一回合的问题。保留 RitsuLib 和依赖它的模组。

**[下载 v1.1.0 安装包](https://github.com/baiye24/sts2-deathfix/raw/refs/heads/main/downloads/RitsuDeathCompat-1.1.0.zip)** · Windows x64 · 游戏 v0.115.0 PublicBeta · [RitsuLib 0.6.23](https://steamcommunity.com/sharedfiles/filedetails/?id=3747602295)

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

打开 `%APPDATA%\SlayTheSpire2\logs\godot.log`，搜索 `[RitsuDeathCompat] 1.1.0 installed` 即可确认加载。关闭 RitsuLib 时补丁不生效。卸载时退出游戏并移除 `mods/RitsuDeathCompat` 文件夹即可。

## 作用范围

房主和队友均可单独安装。补丁只改变本机的回调执行路径，不能替其他玩家发送回合确认，也不调整网络传输、存档或角色数值。

多人战斗中，补丁在阵亡和回合交接相关方法中绕过 RitsuLib 的监听器筛选和空回调跳过逻辑，保留原有等待、玩家选择和事件通知。单人模式沿用 RitsuLib 的处理方式。

**v1.1.0** 将移牌兼容处理限定在玩家阵亡清牌期间，包括延后执行的清牌。平时出牌、抽牌和弃牌继续使用 RitsuLib 的优化，避免每次移动卡牌时都遍历完整的监听器列表。网络延迟造成的出牌等待仍然存在。

已在游戏和 RitsuLib 的实际程序集上离线验证房主、客户端和单人模式的回调分流与回合确认逻辑。v1.1.0 尚未完成真实多机联机验证。

## 从源码构建

使用 .NET 9 SDK，传入本机游戏安装目录。

```powershell
dotnet build .\RitsuDeathCompat.csproj -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Slay the Spire 2"
```

从 `bin/Release/net9.0/` 取出上面列出的 DLL 和 JSON。构建引用游戏目录内的 `sts2.dll`、`0Harmony.dll` 和 `GodotSharp.dll`，安装包不包含这些依赖。
