# Runes in Endless Mode（无尽模式可用符文）

让无尽模式（Endless）里也能正常吃到已装备的符文效果，行为和标准模式一致。

## 原理

原版里无尽模式的 `MapData.runesDisabled = true`。全程序集唯一读取它的地方是 `LoadoutInitializer.Start`：

```
if (SelectedMap.MapData.runesDisabled) return;   // ← 无尽模式在这里被拦下
foreach (RuneData rune in Loadout.RuneSelection) rune.Apply(player);
```

本模组用 Harmony 给 `LoadoutInitializer.Start` 挂 Prefix / Postfix：

- Prefix：如果当前地图 `runesDisabled` 为 true，临时置为 false（并记下状态）
- 原版 Start 正常跑完，把 `Loadout.RuneSelection` 里的符文逐个 `Apply`
- Postfix：把 `runesDisabled` 还原回 true

这样不修改 ScriptableObject 资产数据，只在这一帧的 Start 执行期间「开闸」。

另外给 `flanne.UI.MapDescription.Refresh` 挂 Postfix：模式选择界面选中「无尽模式」（`runesDisabled = true`）时，
把原版描述（`挑战更高得分吧！<br>升级可以多次选择!<br>符文不可用。`）的**最后一句**（「符文不可用。」/「Runes disabled.」等）替换成
`[RunesInEndlessMode]: 无尽模式中符文依然可用!`，前面的得分/多次升级说明原样保留。

## 文件

- `RunesInEndlessMode.cs` — 源码（插件入口 + Harmony 补丁）
- `RunesInEndlessMode.csproj` — 极简工程文件（引用全部来自根目录 `Directory.Build.props`）

## 构建与安装

```
dotnet build RunesInEndlessMode\RunesInEndlessMode.csproj -c Debug
```

把 `bin\Debug\net462\RunesInEndlessMode.dll` 复制到游戏 `BepInEx\plugins\`。

## 验证要点

1. 主菜单选「开始游戏」→ 选人/选枪界面打开「符文」，装备几个符文
2. 模式选「无尽模式」→ 开始游戏
3. 进入战斗后符文效果生效，`Player.log` 里会出现 `[RunesInEndlessMode] 临时放开 runesDisabled（地图 ...，已选符文 N 个）`

## 版本

- 1.0.2 — 描述替换改为只换最后一句「符文不可用。」/「Runes disabled.」，前面的原版描述保留
- 1.0.1 — 模式选择界面的无尽模式描述文字替换为 `[RunesInEndlessMode]: 无尽模式中符文依然可用!`
- 1.0.0 — 初版：Prefix 临时置 `runesDisabled=false`，Postfix 还原；GUID `com.lmaxrouter.mtd.runesinendlessmode`