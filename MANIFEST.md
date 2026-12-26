# LMax Arsenal · 转移阵地包（2.1.6）

## 装机（一分钟）

1. `LMaxArsenal.dll` → 游戏目录 `BepInEx/plugins/`（删掉旧版再放，同名覆盖不留双份）
2. 进游戏验证：主菜单「升级图鉴」按钮、开窗滑入动画 + 居中、窗口内滚轮翻页、局内 F1、ESC 暂停屏底部「升级图鉴」胶囊、图鉴每行左侧词条图标

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxArsenal.dll` | 模组本体 2.1.6：四修版（窗口居中 / F1 新输入通道 / 按钮不叠 / 标签防回滚）＋ ESC 按钮独立锚定 ＋ 退出暂停自动撤钮 ＋ 图鉴逐行带图标 ＋ 开窗滑入动画 ＋ 滚动修复 ＋ 字号/图标加大 ＋ 符号换全角 ＋ 顶部署名行放大 |
| `LMaxArsenal.cs` | 源码，1115 行，与 2.1.6 dll 同版本 |
| `LMaxArsenal.csproj` | 重建工程文件：`MTDGameDir` 默认指本机游戏目录 `E:\!GAME\20 Minutes Till Dawn v1.0.3`，换机改这一处或 `-p:MTDGameDir=...` |
| `upgrade-codex.md` | 离线图鉴终稿：167词条/13角色/11原型枪/24符文/26解锁链 |

## 重建

`dotnet build -c Debug` → `bin\Debug\net462\LMaxArsenal.dll`（本机 dotnet 8 SDK 已验证，0 警告 0 错误）

## 2.1.6 改了什么（相对 2.1.5）

- 顶部 LMax Arsenal · 日期 · 运行时实采 这行从 <size=70%>（12.6pt，像素字体缩小后笔画糊、显示不全）放大到 <size=90%>（16.2pt，贴近 Lantern 原生 17pt，字形完整）

## 2.1.5 改了什么（相对 2.1.4）

- **字号、图标加大一号**：条目正文/行文字 15→18，词条图标 30→38（图标列 4→50 起，文本宽 RowW-52，行高下限 38→50）；顶栏标题 26→30、按钮 16→18
- **修复 + / ％ 显示不完整**：游戏主字体 Lantern 是像素字体，+ 和 % 的字形只有 8~9px 高且贴在字顶（h=9, bearingY=10 @17pt），小字号下像缺胳膊少腿。CodexUI.FixSymbols 在显示时把富文本标签之外的 '+'→'＋'、'%'→'％' 换成全角形，交给中文回退字体 NotoSansJP SDF 渲染（与汉字同高同基线）；导出的 md 不受影响
- 文本统一 overflowMode=Overflow + xtraPadding=true，行框不再裁字形

## 2.1.4 改了什么（相对 2.1.3）

- **修复 ESC 暂停菜单「升级图鉴」按钮退出暂停后残留**：新增 `PauseButtonCleanup`（Harmony Postfix 打在 `flanne.Core.PauseState.Exit`），退出暂停（继续 / 放弃）时把 `LMaxCodexButton` 停用并销毁；下次进暂停 `PauseState.Enter` 会重新注入。之前它挂在根 Canvas 上不跟 `pauseMenu` 一起隐藏，且 `Find` 命中旧按钮后不再重建，所以一直留在屏幕上

## 2.1.3 改了什么（相对 2.1.2）

- **开窗滑入动画**：打开图鉴时窗口从屏幕底边滑上来（`CodexUI.SlideIn`，0.28s，easeOutBack 轻微过冲）；每次打开都重播（用 `played` 标记，不 disable 组件，保证 `OnEnable` 能重置回起点）
- **滚动修复**：viewport 加了一层 alpha=0 的 `Image`（raycastTarget=true）当接收层。之前滚轮/拖拽命中的是窗体底板 `winImg`，事件冒泡不到 `ScrollRect`，所以滚不动；顺带把 `scrollSensitivity` 从 28 调到 120（滚轮一格 ≈ 两行）
- 已实机验证（主菜单）：开窗动画中帧/落位居中、第二次打开重播、滚轮下滚正常

## 2.1.2 改了什么（相对 2.1.1）

- ESC 暂停「升级图鉴」：挂到暂停屏根 Canvas 底部居中（anchor 0.5,0 / pivot 0.5,0 / y=36），独立胶囊，不再跟暂停面板布局组走
- 图鉴条目配图标：由单个 TMP 大文本改为逐行铺行（FillRows / AddTextRow / AddEntryRow），每行左侧 30×30 Image 直取 `Powerup.icon`（有图 preserveAspect 显示，没图留 6% 透明度占位、行不塌）
- 导出 MD 后改为顶部一行提示（ExportedNote），导出文件内容不变
- 文案微调：未缓存提示去掉「将」字

## 已知待办 / 待验证

- 2.1.5 的字号/图标/符号由主菜单实机截图确认：＋／％ 与汉字同高，18pt 排版正常；退出暂停撤钮、局内 F1、ESC 暂停屏胶囊位置待用户实机验收
- 若 ESC 胶囊与暂停屏其它 UI 打架：调 `PauseButtonInjector` 里 `anchoredPosition` 的 y（现为 36）
