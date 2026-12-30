# LMax Balance（原名 LMax Balance and Descriptions）

LMax 的平衡调整（BepInEx 5 插件，GUID `com.lmaxrouter.mtd.balance`，版本 1.1.1）。

> 1.1.1 起改名：`LMaxBalanceAndDescriptions` → `LMaxBalance`，插件名 `LMax Balance and Descriptions` → `LMax Balance`，GUID `com.lmaxrouter.mtd.balanceanddescriptions` → `com.lmaxrouter.mtd.balance`，DLL / 命名空间 / 目录同步改名；描述修正早已拆到 `LMaxOptimizationsAndFixes`，本模组只保留会改变原版玩法的平衡调整。

## 职责边界

本模组**只放会改变原版玩法的东西**；不改变玩法的描述修正、UI/性能优化都放在 `LMaxOptimizationsAndFixes`。两个模组通过仓库根 `Shared/LMaxTuning.cs` **源码级共享常量**（各自 csproj 用 `<Compile Include>` 链接同一份源码，分别编译进各自 DLL），**DLL 之间没有程序集引用**。

> 1.1.0 起，原 `DescriptionCatalog.cs` / `DescriptionPatches.cs`（描述修正）已挪到 `LMaxOptimizationsAndFixes`；原来的 `Tuning.cs` 变成 `Shared/LMaxTuning.cs`，同时编译进两个模组。

## 功能

1. **实施确认的数值修改（会改变原版行为）**
   - 成长符文：经验获取从 +2%/阶 改为 **+5%/阶**。
   - 暖流：给予敌人燃烧时的回血几率从 0.05% 改为 **0.5%**。
   - 有希：冰霜蝴蝶对已冻结敌人的追加伤害从 0 改为 **子弹伤害 ×2**（200%）。
   - 女忍：层数上限从 5 层改为 **20 层**（+200% 射速、+20 穿透）。
   - 超频效应：
     - 原有预制体里已经存在低弹药燃烧增幅（`BurnOnHitBelowAmmoThreshold`：2/秒 → 9/秒，阈值 75%），本模组把它纳入常量统一管理。
     - 补上原本缺失的「低弹药换弹大幅变慢」：不在射击且有余弹时每 0.2 秒自动装填 1 发；弹药 ≤ 最大弹药 75% 时，自动装填间隔变为 0.8 秒（速度降低 75%）。
2. **子弹大小对数递减曲线（1.1.0）**
   - 曲线：`f(x) = ln(1 + b*x) / ln(1 + b)`，`x` 是原版 `ProjectileSize` 属性算出来的原始倍率（无加成 `x = 1`），`b = Tuning.ProjectileSizeCurveB`（共享常量，默认 **0.6**；0 = 线性关闭曲线）。
   - `f(0)=0`、`f(1)=1`，无加成时与原版完全一致；`x` 越大增益越缓，**不设上限**。
   - `Gun.GetProjectileRecipe` 后置把 `recipe.size` 改成 `f(recipe.size)`：原版枪、M.A.D.M.A.N.（直接读 `recipe.size`）以及走 `GetProjectileRecipe` 的召唤/技能都生效；后续特殊效果（爆头 ×2、蓄力 ×1.25 等）仍是在曲线后的结果上乘算。
   - 移除原版 `Projectile.size` setter 的 5 倍硬上限：曲线结果超过 5 时绕过 `Clamp(0,5)` 直接调用虚方法 `SetSize`（保留 `ProjectileExplosive.SetSize` 同步爆炸范围）；0..5 完全走原版路径。
   - 曲线纯公式放在 `Shared/LMaxTuning.cs` 的 `LMaxShared.ProjectileSizeCurveMath`；玩法补丁在 `ProjectileSizeCurve.cs`。
   - 升级选择界面里「子弹大小 +X%」的描述修正不改变玩法，位于 `LMaxOptimizationsAndFixes/ProjectileSizeDescriptionCorrection.cs`，读取同一份共享公式。
3. **共享常量源与行为补丁**
   - `Shared/LMaxTuning.cs`：共享数值常量的唯一来源（含成长、暖流、有希、女忍、超频效应和子弹大小曲线参数/公式）；描述常量是原版资产/代码当前值的镜像。
   - `BalancePatches.cs`：把原版组件字段/协程同步为常量（成长、暖流、有希、女忍、超频效应）。
   - `ProjectileSizeCurve.cs`：子弹大小曲线的 `Gun.GetProjectileRecipe` 后置与 `Projectile.size` 5 倍上限绕过。

## 构建与安装

```powershell
dotnet build LMaxBalance\LMaxBalance.csproj -c Debug
Copy-Item LMaxBalance\bin\Debug\net462\LMaxBalance.dll "E:\!GAME\20 Minutes Till Dawn v1.0.3\BepInEx\plugins\" -Force
```

关闭游戏后覆盖 dll，再启动即可；无需配置项（曲线参数在 `Shared/LMaxTuning.cs` 的 `ProjectileSizeCurveB`）。

## 注意

- 本模组只负责行为改动；所有升级/武器/角色/符文描述修正（按资产名匹配的 `DescriptionCatalog`）现在在 `LMaxOptimizationsAndFixes`，改共享常量后需要重新编译两个模组。
- `LMaxCodex/upgrade-codex.md` 是静态旧文档，不会自动随模组刷新；游戏内图鉴读的是运行时 `description` getter，会自动生效。