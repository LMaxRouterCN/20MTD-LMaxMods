# LMax Codex（1.0.0）· 升级图鉴

原 LMax Arsenal 改名而来，**只保留升级图鉴**；5 把自制枪、枪池注入、存档守卫已全部删除。

## 装机（一分钟）

1. `LMaxCodex.dll` → 游戏目录 `BepInEx/plugins/`
2. **删掉旧的 `LMaxArsenal.dll`**（同一功能旧版，留着会双份注入按钮）
3. 进游戏验证：主菜单「升级图鉴」按钮 → 开窗从屏幕底部滑上来 → 窗内滚轮翻页 → 关闭；ESC 暂停屏底部「升级图鉴」胶囊，退出暂停后消失

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxCodex.dll` | 模组本体 1.0.0：主菜单按钮 + ESC 暂停屏胶囊按钮 + F1 开关 + 滑入动画 + 滚动 + 逐行图标 + 字号/图标加大 + 全角符号 + 顶部署名行 |
| `LMaxCodex.cs` | 源码 565 行，命名空间 `LMaxCodex`，插件 GUID `com.lmaxrouter.mtd.codex`，显示名 `LMax Codex` |
| `LMaxCodex.csproj` | 工程文件：只写 `<AssemblyName>LMaxCodex</AssemblyName>`；`net462`、游戏目录 `MTDGameDir`（默认 `E:\!GAME\20 Minutes Till Dawn v1.0.3`）和全部引用都在仓库根 `Directory.Build.props` |
| `upgrade-codex.md` | 离线图鉴终稿：167 词条 / 13 角色 / 11 原型枪 / 24 符文 / 26 解锁链 |
| `LMaxArsenal-2.1.1-package.dll` | 旧版存档留档，不装 |

## 重建

仓库根 `20MTD-LMaxMods\` 下：`dotnet build LMaxMods.sln -c Debug`（或只编本包 `dotnet build LMaxCodex\LMaxCodex.csproj`）→ `LMaxCodex\bin\Debug\net462\LMaxCodex.dll`（0 警告 0 错误）

## 1.0.0（相对 2.1.6）改了什么

- **删掉 5 把自制枪**：PixelArt、5 个弹幕类、GunDef、Arsenal、BulletFactory、MenuShowInjector（枪池注入）、LoadGunPoolGuard、SaveLoadGuard 整段移除
- **改名**：dll `LMaxArsenal.dll` → `LMaxCodex.dll`；命名空间/类/GUID/日志 tag 同步改为 `LMaxCodex` / `CodexPlugin` / `com.lmaxrouter.mtd.codex` / `[LMaxCodex]`；图鉴顶部署名行改为 `LMax Codex · 日期 · 运行时实采`
- 2.1.6 及以前的修复全部保留：窗口居中、F1 输入通道、开窗滑入动画、滚动修复（viewport 透明 Image + sensitivity 120）、退出暂停撤钮（`PauseState.Exit` Postfix 销毁按钮）、字号 18 / 图标 38 / 顶栏 30 / 按钮 18、`+` `%` 换全角走中文回退字体、文本 `overflowMode=Overflow` + `extraPadding`

## 已知（与本包无关）

- 如果 plugins 里还留着旧的第三方 `BetterUI.dll`（2022 年版），局内每帧会刷 `MissingFieldException: Field 'flanne.Core.GameController.optionsBackButton' not found`——那是它自己的 `PlayerControllerUpdatePostPatch` 适配旧版游戏留下的，本包不引用该字段。不想要这条报错就把 `BetterUI.dll` 移出 plugins。