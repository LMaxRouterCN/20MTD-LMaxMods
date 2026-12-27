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
└─ LMaxOptimizationsAndFixes/   # ⑩ LMax 的优化和修复（当前功能：虚无状态附魔光效 + 人物环/准星环扩散）
   ├─ LMaxOptimizationsAndFixes.cs / .csproj
   └─ README.md
```

| 目录 | dll（装到 BepInEx/plugins/） | 插件名 | GUID | 版本 |
|---|---|---|---|---|
| `LMaxCodex` | `LMaxCodex.dll` | LMax Codex | `com.lmaxrouter.mtd.codex` | 1.5.0 |
| `TomeOfGlassNoInstantKill` | `TomeOfGlassNoInstantKill.dll` | Tome of Glass - No Instant Kill | `com.lmaxrouter.mtd.tomeofglass.noinstantkill` | 1.0.1 |
| `RunesInEndlessMode` | `RunesInEndlessMode.dll` | Runes in Endless Mode | `com.lmaxrouter.mtd.runesinendlessmode` | 1.0.2 |
| `SimpleHealthBars` | `SimpleHealthBars.dll` | Simple Health Bars | `com.lmaxrouter.mtd.simplehealthbars` | 1.1.1 |
| `LMaxLevelBoosts` | `LMaxLevelBoosts.dll` | LMax Level Boosts | `com.lmaxrouter.mtd.levelboosts` | 1.2.0 |
| `ManualAim` | `ManualAim.dll` | Manual Aim | `com.lmaxrouter.mtd.manualaim` | 1.1.0 |
| `AutoFire` | `AutoFire.dll` | Auto Fire | `com.lmaxrouter.mtd.autofire` | 1.1.1 |
| `LMaxInfoPanel` | `LMaxInfoPanel.dll` | LMax Info Panel | `com.lmaxrouter.mtd.infopanel` | 1.0.1 |
| `LMaxWeapons` | `LMaxWeapons.dll` | LMax Weapons | `com.lmaxrouter.mtd.weapons` | 1.1.18 |
| `LMaxOptimizationsAndFixes` | `LMaxOptimizationsAndFixes.dll` | LMax Optimizations and Fixes | `com.lmaxrouter.mtd.optimizationsandfixes` | 1.0.2 |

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