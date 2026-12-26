# 转移阵地包（2.1.2）

## 装机（一分钟）

1. `LMaxArsenal.dll` → 游戏目录 `BepInEx/plugins/`（删掉旧版再放，同名覆盖不留双份）
2. 进游戏验证五处：主菜单「升级图鉴」按钮、开窗居中、局内 F1、ESC 暂停屏底部「升级图鉴」胶囊、图鉴每行左侧词条图标

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxArsenal.dll` | 模组本体 2.1.2：四修版（窗口居中 / F1 新输入通道 / 按钮不叠 / 标签防回滚）＋ ESC 按钮独立锚定 ＋ 图鉴逐行带图标 |
| `LMaxArsenal.cs` | 源码，1021 行，与 2.1.2 dll 同版本（本机 dotnet 重建后 IL 与已装 dll 全量一致） |
| `LMaxArsenal.csproj` | 重建工程文件：`MTDGameDir` 默认指本机游戏目录 `E:\!GAME\20 Minutes Till Dawn v1.0.3`，换机改这一处或 `-p:MTDGameDir=...` |
| `upgrade-codex.md` | 离线图鉴终稿：167词条/13角色/11原型枪/24符文/26解锁链 |

## 重建

`dotnet build -c Debug` → `bin\Debug\net462\LMaxArsenal.dll`（本机 dotnet 8 SDK 已验证，0 警告 0 错误）

## 2.1.2 改了什么（相对 2.1.1）

- ESC 暂停「升级图鉴」：不再克隆后硬挪一行，改为挂到暂停屏根 Canvas 底部居中（anchor 0.5,0 / pivot 0.5,0 / y=36），独立胶囊，不再跟着暂停面板的布局组走
- 图鉴条目配图标：由单个 TMP 大文本改为逐行铺行（FillRows / AddTextRow / AddEntryRow），每行左侧 30×30 Image 直取 `Powerup.icon`（有图 preserveAspect 显示，没图留 6% 透明度占位、行不塌）
- 导出 MD 后改为顶部一行提示（ExportedNote），导出文件内容不变
- 文案微调：未缓存提示去掉「将」字

## 已知待办（后续版本）

- 2.1.2 这两处改动（ESC 胶囊位置、图标行渲染）还没实机验证——目前日志只到 Awake
- 若 ESC 胶囊与暂停屏其它 UI 打架：调 `PauseButtonInjector` 里 `anchoredPosition` 的 y（现为 36）