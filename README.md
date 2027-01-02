# 20MTD-LMaxMods

《20 Minutes Till Dawn》的 LMax 系模组总仓库（BepInEx 5 插件，.NET Framework 4.6.2）。**一个模组一个目录**，各自独立编译成各自的 dll。

## 目录结构

```
20MTD-LMaxMods/
├─ LMaxMods.sln                 # 解决方案，dotnet build 一把全编
├─ Directory.Build.props        # 公共构建设置：游戏目录 MTDGameDir + 所有游戏/BepInEx 引用
├─ .gitignore
├─ LMaxCodex/                   # ① 升级图鉴
│  ├─ LMaxCodex.cs / .csproj
│  ├─ MANIFEST.md
│  ├─ upgrade-codex.md
│  └─ LMaxArsenal-2.1.1-package.dll（旧版留档）
├─ TomeOfGlassNoInstantKill/    # ② 玻璃之书不再秒杀
│  ├─ TomeOfGlassNoInstantKill.cs / .csproj
│  └─ README.md
└─ RunesInEndlessMode/          # ③ 无尽模式可用符文
   ├─ RunesInEndlessMode.cs / .csproj
   └─ README.md
├─ SimpleHealthBars/            # ④ 简单血条
│  ├─ SimpleHealthBars.cs / .csproj
│  └─ README.md
└─ LMaxLevelBoosts/             # ⑤ LMax 的等级增益
   ├─ LMaxLevelBoosts.cs / .csproj
   └─ README.md
├─ ManualAim/                   # ⑥ 手动瞄准
│  ├─ ManualAim.cs / .csproj
│  └─ README.md
├─ AutoFire/                    # ⑦ 自动开火
│  ├─ AutoFire.cs / .csproj
│  └─ README.md
├─ LMaxInfoPanel/               # ⑧ LMax 的信息面板
│  ├─ LMaxInfoPanel.cs / .csproj
│  └─ README.md
├─ LMaxWeapons/                 # ⑨ LMax 的武器（爆炸狙击枪 + M.A.D.M.A.N.）
│  ├─ LMaxWeapons.cs / .csproj
│  └─ README.md
├─ Shared/                      # 共享源码（LMaxTuning.cs：Tuning + 子弹大小曲线纯公式，源码级编译进平衡调整与优化修复；BotSteeringCore.cs：LMaxAutoGame 与 LMaxLanCoop 人机共用的纯函数走位求解器，不产生 DLL 互相引用）
├─ LMaxOptimizationsAndFixes/   # ⑩ LMax 的优化和修复（不改玩法行为：虚无附魔光效 + 升级慢动作过渡 + 描述溢出修复 + 原版性能优化 + 从平衡调整挪入的描述修正 / 子弹大小曲线描述修正 + 每实例独立窗口控制 / 窗口自由拖拽缩放 / 退出时恢复原窗口过程防崩溃）
   ├─ LMaxOptimizationsAndFixes.cs / WindowControl.cs / DescriptionOverflowFix.cs / DescriptionCatalog.cs / DescriptionPatches.cs / ProjectileSizeDescriptionCorrection.cs / PerformanceOptimizations.cs / ExplosionTriggerOptimizations.cs / .csproj
   └─ README.md
├─ LMaxBalance/                 # ⑪ LMax 的平衡调整（改原版行为：数值调整 + 子弹大小对数递减曲线）
   ├─ LMaxBalance.cs / BalancePatches.cs / ProjectileSizeCurve.cs / .csproj
   └─ README.md
└─ LMaxMonstersAndSpawning/                    # ⑫ LMax的怪物和出怪（无尽森林扩展：脑怪 / 行走的树 / 罗戈格 / 死神 / 犹格 / 哈斯塔 / 莎布）
   ├─ LMaxMonstersAndSpawning.cs / BrainPrefabCatalog.cs / BrainTreeSpawnDirector.cs / EndlessForestDirector.cs / ShubEscapeSystem.cs / SpawnTimeScaling.cs / .csproj
   └─ README.md
└─ LMaxTestMap/                     # ⑬ LMax的测试地图（独立测试场景：作弊面板 + 怪物召唤 + 自选升级，软兼容「LMax的怪物和出怪」）
   ├─ TestMapPlugin.cs / TestMapFactory.cs / TestMonsterCatalog.cs / TestUpgradeCatalog.cs / TestMapSession.cs / TestMapSession.Ui.cs / UiKit.cs / .csproj
   └─ README.md
└─ LMaxLanCoop/                     # ⑭ LMax的局域网状态同步联机（原版风格多人游戏大厅 + 主机权威合作：局域网房间发现 + 状态快照 + 可靠事件/开火请求 + 倒地救援/重连 + 大厅人机）
   ├─ LanCoopPlugin.cs / CoopLobbyUi.cs / LobbyDiscovery.cs / CoopBattleMap.cs / CoopSession.cs / CoopSession.Battle.cs / CoopSession.ShadowDamage.cs / CoopSession.ShadowState.cs / CoopSpawnZones.cs / CoopBots.cs / CoopModels.cs / CoopUpgradeReset.cs
   ├─ CoopSharedCamera.cs / CoopPatches.cs / CoopVisuals.cs / CoopProxyAvatar.cs / CoopTargetFeed.cs / NetTransport.cs / .csproj
   ├─ tools/hidden_desktop_launch.py
   └─ README.md
└─ LMaxAutoGame/                    # ⑮ LMax的自动游戏模组（进战斗后自动走位/瞄准/开火，屏幕显示「正在托管中」，Ctrl+Alt+Space 开关；与联机人机共用 Shared/BotSteeringCore.cs）
   ├─ AutoGamePlugin.cs / AutoGameSettings.cs / AutoGameSteering.cs / AutoGameBot.cs / AutoGameHud.cs / .csproj
   └─ README.md
```

| 目录 | dll（装到 BepInEx/plugins/） | 插件名 | GUID | 版本 |
|---|---|---|---|---|
| `LMaxCodex` | `LMaxCodex.dll` | LMax Codex | `com.lmaxrouter.mtd.codex` | 1.6.0 |
| `TomeOfGlassNoInstantKill` | `TomeOfGlassNoInstantKill.dll` | Tome of Glass - No Instant Kill | `com.lmaxrouter.mtd.tomeofglass.noinstantkill` | 1.0.1 |
| `RunesInEndlessMode` | `RunesInEndlessMode.dll` | Runes in Endless Mode | `com.lmaxrouter.mtd.runesinendlessmode` | 1.0.2 |
| `SimpleHealthBars` | `SimpleHealthBars.dll` | Simple Health Bars | `com.lmaxrouter.mtd.simplehealthbars` | 1.4.1 |
| `LMaxLevelBoosts` | `LMaxLevelBoosts.dll` | LMax Level Boosts | `com.lmaxrouter.mtd.levelboosts` | 1.2.0 |
| `ManualAim` | `ManualAim.dll` | Manual Aim | `com.lmaxrouter.mtd.manualaim` | 1.1.0 |
| `AutoFire` | `AutoFire.dll` | Auto Fire | `com.lmaxrouter.mtd.autofire` | 1.1.1 |
| `LMaxInfoPanel` | `LMaxInfoPanel.dll` | LMax Info Panel | `com.lmaxrouter.mtd.infopanel` | 1.0.1 |
| `LMaxWeapons` | `LMaxWeapons.dll` | LMax Weapons | `com.lmaxrouter.mtd.weapons` | 1.1.26 |
| `LMaxOptimizationsAndFixes` | `LMaxOptimizationsAndFixes.dll` | LMax Optimizations and Fixes | `com.lmaxrouter.mtd.optimizationsandfixes` | 1.6.2 |
| `LMaxBalance` | `LMaxBalance.dll` | LMax Balance | `com.lmaxrouter.mtd.balance` | 1.1.1 |
| `LMaxMonstersAndSpawning` | `LMaxMonstersAndSpawning.dll` | LMax的怪物和出怪 | `com.lmaxrouter.mtd.spawning` | 2.1.0 |
| `LMaxTestMap` | `LMaxTestMap.dll` | LMax的测试地图 | `com.lmaxrouter.mtd.testmap` | 1.1.0 |
| `LMaxLanCoop` | `LMaxLanCoop.dll` | LMax的局域网状态同步联机 | `com.lmaxrouter.mtd.lancoop` | 0.8.6 |
| `LMaxAutoGame` | `LMaxAutoGame.dll` | LMax的自动游戏模组 | `com.lmaxrouter.mtd.autogame` | 1.2.0 |

## 构建

在仓库根目录：

```
dotnet build LMaxMods.sln -c Debug
```

每个模组的产物落在 `＜模组目录＞\bin\Debug\net462\＜AssemblyName＞.dll`。也可以单独编一个：`dotnet build LMaxCodex\LMaxCodex.csproj`。

游戏目录默认 `E:\!GAME\20 Minutes Till Dawn v1.0.3`（在 `Directory.Build.props` 里改一处即可，或 `-p:MTDGameDir=...` 临时覆盖）。

安装：把 `bin\Debug\net462\＜AssemblyName＞.dll` 复制到游戏 `BepInEx\plugins\`（覆盖前先关游戏）。

## 新增一个模组（约定）

1. 在仓库根目录建一个与模组同名的新目录，比如 `MyNewMod\`
2. 里面放 `MyNewMod.cs` 和只写名字的 `MyNewMod.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <AssemblyName>MyNewMod</AssemblyName>
  </PropertyGroup>
</Project>
```

   （`TargetFramework`、`LangVersion`、`MTDGameDir` 和全部引用都由根目录 `Directory.Build.props` 提供，不用重复写）
3. `dotnet sln LMaxMods.sln add MyNewMod\MyNewMod.csproj`
4. 模组自带说明放自己目录里（`README.md` 或 `MANIFEST.md`），插件 GUID 用 `com.lmaxrouter.mtd.＜模组名＞` 命名空间，避免撞车
5. `dotnet build LMaxMods.sln -c Debug` → 复制 dll 到 `BepInEx\plugins\` → 实机验证

不再把单个模组拆成独立仓库/独立根目录（旧的 `20MTD-LMaxCodex`、`20MTD-TomeOfGlassNoInstantKill` 已并入本仓库的子目录）。

## 许可证 / License

本项目采用 [Mozilla Public License 2.0 (MPL-2.0)](LICENSE) 许可证。 / This project is licensed under the Mozilla Public License 2.0 (MPL-2.0).
