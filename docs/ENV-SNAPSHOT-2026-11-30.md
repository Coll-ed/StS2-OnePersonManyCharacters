# OnePersonManyCharacters 环境勘察 + 交接说明（2026-11-30 · v1.0.0）

> 这份文档的用途：**压缩上下文 / 换会话之前的事实底稿**。接手时先读这里，
> 不需要再从日志和反编译里重新推一遍。写法只写"已经验证过的"和"明确标注为未验证的"。
>
> **2026-11-30 07:45 改名**：模组从 `LocalParty` / 「单人控制多角色」改名为
> `OnePersonManyCharacters` / 「单人操控多名角色」(One Person, Many Characters)，版本 `1.0.0`，
> 作者 Coll-ed；程序集 / 命名空间 / ModId / Harmony id / 本地化 key / pck 路径前缀全部换新，
> 类名仍保留 `LocalParty*` 前缀（不影响运行）。
> 旧 id 的安装目录 `mods\LocalParty\` 已删除；旧存档里本模组的配置不会迁移（新 id 是另一份 config.ini）。
>
> **2026-11-30 07:16 历史**：用户决定回滚到 v0.24.4 并删死代码，团队模式（v0.25.0）已封存成
> `archive\LocalPartyPlus-v0.25.0-team-mode.zip`，见 `NOTES.md` §14w。本文档第 4/5/6/7 节描述的
> **行为语义**仍按那份 v0.24.4 基线（当前代码就是它 + 改名 + Dread 适配）。

---

## 1. 工程与运行环境

| 项 | 值 |
|---|---|
| 工程目录 | `D:\AI\AI实验室\杀戮尖塔2mod开发\LocalPartyPlus` |
| 当前版本 | **1.0.0**（`LocalPartyPlus.csproj` 的 AssemblyName / `mod\OnePersonManyCharacters.json` 同步） |
| 产物 dll | `dist\OnePersonManyCharacters\OnePersonManyCharacters.dll`，sha256 = `9AACB74E22D0ABCD1FD70B617EEF007C97A583794018C0C5EA59838BE16A5BF3`（151,040 B） |
| 产物 pck | `dist\OnePersonManyCharacters\OnePersonManyCharacters.pck`（4 条目：中英 `main_menu_ui.json` + `mod_image.png.import` + 导入后的 ctex） |
| 安装位置 | `D:\Steam\steamapps\common\Slay the Spire 2\mods\OnePersonManyCharacters\`（install 后哈希一致） |
| 目标运行时 | 游戏 `sts2.dll` 0.1.0.0（游戏本体 0.114.0）/ .NET 9 / Godot 4.5.1 / Harmony 2.4.2 |
| 编译引用（只读） | `..\_refs\game\sts2.dll`、`..\_refs\game\0Harmony.dll`（另有 GodotSharp / MonoMod），**不碰游戏安装目录** |
| 反编译全量源码 | `_decompile\sts2full\`（约 3900 个 .cs，ilspycmd 产物，含 XML 注释） |
| 第三方模组反编译 | `_decompile\mods\{SpectateMate, ShowPlayerHandCards, NotEnoughDifficulty, Act4Heart}` |
| 本地校验样本 | `vendor\LocalParty-v0.7.6\`（**只用于反向对照，证明断言不是空转；不进发布包**） |
| 运行日志 | `C:\Users\34294\AppData\Roaming\SlayTheSpire2\logs\godot.log`；每次启动会把上一份轮转成 `godot2026-<MM-ddTHH.mm.ss>.log` |
| 依据文档 | `NOTES.md`（逐轮实录，§14a–§14z）、`docs\PLAN-VANILLA-FLOW.md`、`docs\PLAN-SWITCHING.md`、`docs\REF-TEAMMATE-VIEW.md`、`docs\COMPAT-0.114.md` |

**DLL 只在整局重启时重载**，版本号在启动日志 `Loaded OnePersonManyCharacters vX.Y.Z` 和切人按钮 tooltip 里都能看到。

**恐惧模式（Dread）**：选人界面可加人 / 指派职业 / 切编辑对象（`Patches\Mp\PartyCharSelect.cs` 里的
`PartyDreadScreenBindPatch` / `PartyDreadCharacterAssignPatch` / `PartyDreadEmbarkPatch`）。
**2026-11-30 用户实机验证：选人界面切换玩家正常**（这条以前是"未验证"）。

---

## 2. 四条命令（改动后的验收链）

```powershell
cd 'D:\AI\AI实验室\杀戮尖塔2mod开发\LocalPartyPlus'
pwsh -File .\build.ps1 -Clean            # 期望 "0 个错误" + 打印 dll SHA256
pwsh -File .\tools\verify-changes.ps1    # 当前 64 项断言全 PASS，exit 0
pwsh -File .\tools\verify-changes.ps1 -Dll .\vendor\LocalParty-v0.7.6\LocalParty.dll   # 反向对照，必须 FAIL 61 项 / exit 1
pwsh -File .\install.ps1 -Apply          # 拷到游戏 mods（会把 config.ini 一起覆盖），打印"dll 哈希一致: True"
pwsh -File .\tools\selfcheck.ps1         # 反射目标 checked=118 missing=0，全 PASS
```

- `verify-changes.ps1` 的做法：`ilspycmd` 反编译**编出来的 dll**，按方法名切块做结构断言（不是看源码）。
  反编译会常量折叠/改名，断言必须按折叠后的形态写（例：`Math.Min(cards, 10)`、`(size.Y * 0.5f + num3) * 0.5f`、`(int)Side == 1`）。
- `verify-targets.ps1` / `selfcheck.ps1` 校验"名字型反射目标"（`AccessTools.Field/Method` 里的字符串）在 `sts2-api.txt` 里确实存在，missing 必须为 0。
- 依赖：`dotnet`、`ilspycmd`、`pwsh`。**不要用 here-string / Set-Content 写文件**（会被 dsh-gate 拦）。

---

## 3. 源码地图（src\，约 5.6k 行）

```
Compat\GlobalUsings.cs               Godot 嵌套类型的 using static
Core\ModEntry.cs                     入口 + 延迟 PatchAll + 启动补丁自检（LogPatchSelfCheck）
Core\PartyConfig.cs                  config.ini（人数/角色/结束回合自动换人）
Core\PartyRuntimePoller.cs           33ms 心跳：切人热键(F1-F6/Tab)、UI 跟随、手牌自愈、头像条、投影驱动
Party\PartyController.cs             核心：SwitchTo / 切人、名字、NetId 重写、结束回合自动换人、横幅
Party\PartyAutoAdvance.cs            自动接手（挂在同步器事件上，不轮询）+ 离房闸门 AllowRoomExit
Party\PartyActChangeFlow.cs          升幕：兜底（有奖励→交给他；没奖励/已死→代确认）
Party\PartyRewardsFlow.cs            奖励界面按人独立：切人时换界面、点继续时轮到下一位
Party\PartyMerchantFlow.cs           商店：按「继续」轮换购买者
Party\PartyScreenFlow.cs             地图/看牌界面按人独立（Open/Close 归属）
Party\PartyKeyShare.cs               三色钥匙全队共享
Party\LocalPartyTreasureCoordinator.cs 宝箱：走原版投票轮次 + 清预判票 + 逐人交接
Patches\Mp\LocalPartyRoom.cs         本地"房间"：假 lobby、加/减成员、行点击、行重排、选人绑定
Patches\Mp\LocalPartyCharacterAssign.cs 给指定成员指派职业（借用原版 SelectCharacter 再还原本机）
Patches\Mp\LocalPartyCharacterIcons.cs  校正角色卡"谁选了这张卡"的图标（_isSelected 同步真值）
Patches\Mp\LocalPartyPlayerIconLayout.cs 多图标横向摊开
Patches\Mp\LocalPartyVanillaHostPatch.cs 把原版联机大厅流程借来开本地局
Patches\Choice\LeaderEventChoicePatch.cs 事件：非共享→各自决策+换人；共享→原版投票+交接
Patches\Choice\PartyRoomExitGatePatch.cs 离房闸门（RunManager.Proceed 前检查别人事件没结束）
Patches\Choice\*OwnerPatch.cs        选牌/选遗物/拿遗物/药水归属（让"谁在做决定"落到正确的人）
Patches\Combat\PartyCreatureLocalPatch.cs 队员的 creature 当本机对待（血条/悬停/宠物）
Patches\Combat\RequireEveryLocalPartyMemberToEndTurnPatch.cs 全员结束回合才轮到敌人（挂私有重载）
Patches\Map\LeaderOnlyMapSelectionPatch.cs 地图：当前操控者的票复刻给全队，不等票数
Patches\Rewards\LocalPartyRewardsProceedPatch.cs 「继续」时换人 + 领完自动换人（0.23.5 语义）
Patches\Rewards\SequentialRestSiteChoicePatch.cs 火堆：选完换下一位
Patches\Treasure\BeginLocalPartyTreasurePatch.cs 宝箱：清残留 session / 屏蔽假玩家投票 / 交接
Ui\CombatUiRebinder.cs               换人后重建战斗 UI（手牌/能量/星辉/牌堆/结束回合），出牌中延后补做
Ui\PassiveUiRebinder.cs              顶栏身份/遗物/药水按人重绑（按内容指纹，避免抽搐）
Ui\MerchantUiRebinder.cs             商店界面按人重绑
Ui\PartyAvatarRow.cs                 头像条只显示当前操控者那一格
Ui\PartyHandProjection.cs            其他队员手牌缩成小牌投影（位置/可见性变化才写）
Ui\MainMenuIntegration.cs            主菜单「单人小队」按钮
```

**07:20 删掉的死代码**（都已不在树里，需要时从封存 zip 取）：

| 被删 | 为什么是死代码 |
|---|---|
| `src\Ui\NPartyBuilderScreen.cs.removed-20261129`、`src\Ui\NSoloPartySubmenu.cs.removed-20261129` | 11-29 就改名停用的旧自绘界面，扩展名不是 `.cs`，`csproj` 的 `src\**\*.cs` 从来没编它们 |
| `PartyConfig.MinPartySize` / `MaxPartySize` | 全工程零引用（`Load` 里用的是字面量 `2` / `6`） |
| `PartyController.SlotOf(Player)` | 全工程零引用（切人用的是 `ActiveSlot` / `CurrentPlayers` 的另一条路） |

---

## 4. 当前行为语义（v0.24.4，用户逐条拍板的结论）

**换人入口（就这些）**：

| 时机 | 谁触发 |
|---|---|
| 玩家主动 | F1–F6 / Tab / 点头像 / 切人按钮（无任何闸门，必要时撤销他的"结束回合"） |
| 战斗 | 某人结束回合 → 交给下一位还能动的人（`unEndTurn: false`，不白送回合） |
| 事件 | 做完本页选择 → 交给下一位没做完的（共享事件＝原版投票） |
| 火堆 | 选完 → 交给下一位还有选项的 |
| 宝箱 | 投完票 → 交给下一位没投的（先清 `_predictedVote`） |
| 奖励界面 | **领完自动换人**（0.23.5 语义，用户 06:05 定稿）+ 按「继续」时也检查一次 |
| 升幕 | `SetLocalPlayerReady` 之后：真有奖励没领的人接手；没奖励/已死 → **代确认** |
| 商店 | 按「继续」→ 轮换下一位 |
| 离房闸门 | `RunManager.Proceed` 前若别人事件没结束 → 交给他，不放行 |

**投影位置**（用户 06:15）：X = 左上角人物头像左边缘 + 8px（只右侧夹取，不出屏）；Y = **屏幕中心线与头像中点的中间值**；每条按自己牌数算宽度。

**界面**：不新增任何自绘控件；只调用原版公开 API 与既有节点（`PartyRuntimePoller` 里那颗「切换队员」按钮是唯一例外，且它只是复制原版按钮样式）。

---

## 5. 已经验证过的原版机制（不要重新推）

- `RunManager.Proceed()` = "准备好进下一个房间"；事件房/火堆/商店/水晶球都从这里离开。地图节点投票**不等**全票（被 `LeaderOnlyMapSelectionPatch` 复刻）。
- 奖励界面的「继续」分两条路（`NRewardsScreen.OnProceedButtonPressed`）：普通房间 → `ProceedFromTerminalRewardsScreen`；**幕末 BOSS → 只调 `ActChangeSynchronizer.SetLocalPlayerReady()`**。
- 升幕只有 `_readyPlayers.All()` 全真才 `MoveToNextAct()`；`OnPlayerReady` 对旧 actIndex 会忽略，可安全重复调用。
- 宝箱：`TreasureRoomRelicSynchronizer` 一轮要 `_votes.All(voteReceived)` 才 `AwardRelics`；`GetPlayerVote` 对 `LocalPlayer` 会返回 `_predictedVote`（预判票）—— 交接时必须先清，否则图标串人。
- 事件：非共享事件每人一份 `EventModel`（`GetEventForPlayer`）；房间节点进房时绑死，只能就地重绑（标题/描述/选项/信号）。
- `NRemoteLobbyPlayer.SetCharacter` 会启动 0.4s "抖动"，期间 `_Process` **每帧**按 `_originalPosition` 写 `Position`，抖完不复位 —— 这是大厅成员行重叠的根因；修法 = `CancelShake()` + 下一帧 `QueueSort()`。
- `NCharacterSelectButton.RefreshPlayerIcons` 的图标数 = `_remoteSelectedPlayers.Count + (_isSelected?1:0)`，而 `_isSelected` **只由 Select/Deselect 改、从不回读 lobby**。
- `CombatManager.AllPlayersReadyToEndTurn` 的**私有重载**在假联机里无条件返回 true（公开无参重载没人调）。挂错重载等于没挂。
- Harmony 的 `PatchAll()` **只认带 `[HarmonyPatch]` 的类**，缺了特性静默跳过（v0.23.0 事件补丁整段死于此）。`verify-changes.ps1` 有一条规定"每个 Prefix/Postfix 的类必须带 [HarmonyPatch]"。
- 大厅/选人界面**不在 33ms 心跳里**（心跳 `ArmForRun` 才装），所以那一段的卡顿不可能来自我们的每帧工作。
- **出牌归属**（封存的那轮挖到的，留着备用）：`PlayCardAction.OwnerId => Player.NetId`，构造时 `Player = cardModel.Owner`，能量扣 `card.Owner.PlayerCombatState` —— "以别人身份出牌"原版就支持，不需要换人。
- **投影牌的坑**（同上）：投影牌若是 `NPlayerHand` 的后代，`CardPileCmd.RemoveFromPile` 会对它调原版 `hand.Remove`，而 `Remove` 找不到 holder 会 `throw "No holder for card …"`。

---

## 6. 日志速查（诊断用字符串）

```
Loaded LocalParty vX.Y.Z.0 …                       版本确认（重启才换）
Patch self-check: … patched by LocalParty = True   启动补丁自检（缺失会 ERROR）
Auto-advance hooked: rest=True, events=True, treasure=True.
Switching to member N (from <调用方>, slot X).      每次换人的来源（v0.23.4+）
Act change: member N still has unclaimed rewards … / every controllable member is ready (N confirmed automatically)
Rewards: member N still has unclaimed rewards … / showing rewards for member N
Event: showing <Type> for member N. / <Event> choice passed to local party member N.
Treasure: cleared the previous member's in-flight vote before … / handing the relic pick over to member N
[rows] relayout after … → rows=[row(id=1 … y=0, h=68), row(id=2 … y=72, h=68)]   （排序在下一帧生效，这条是排前读的）
Screen: closed the map … / reopened member N's own map screen
Combat UI rebind for member N deferred … / applied after the card play/selection finished
Hand projection: x A → B (viewport …, strip …)      投影被右侧夹住时才有
```

---

## 7. 已知问题 / 未验证项（诚实清单）

1. **帧耗**：06:22 那次实测 `projection` 单项 4–16ms（探针已按用户要求移除），已改为"位置/可见性变化才写"，**效果未实测**。
2. **升幕兜底**：0.23.5 的"代确认"逻辑从未在"真的出幕"上验证过；用户 06:05 选择回滚到它。
3. 火堆 UI 不做按人重绑（切人后界面仍显示上一位的选项）；目前靠"选完交接"绕开。
4. `RebindIndependentRoom` 对没有 `NEventLayout` 的自定义事件（如 FakeMerchant）会抛，属已知边界（该事件是共享事件，不走这条路）。
5. 大厅行重排日志的 y 值是"排序前"读数，判读要看下一条 `after a character was assigned`。
6. 第三方 mod（`necrobinderHpWear`、`Orca`、`NotEnoughDifficulty`、`Act4Heart`、`CardFusion`、`YUICore`…）在选人界面各自 hook，日志刷屏与偶发卡顿有一部分来自它们，未逐一定位。

---

## 8. 下一步（用户 07:16：先停在 0.24.4，团队模式待续）

团队模式那一整套已经**做完并跑通**（构建 0 错误、70 项断言全 PASS、反向对照 67 FAIL、已安装），
只是用户选择先回滚保稳定。要接着做的时候：

1. 解压 `archive\LocalPartyPlus-v0.25.0-team-mode.zip`，对照 `NOTES.md` §14w 看设计、查证结论与坑；
2. 那一轮新增/改动的文件清单在 §14w 的表格里（`PartyConfig` / `PartyModeSwitch` / `PartyHandProjection` /
   `SharedPotionBelt` / 两个补丁 / `PassiveUiRebinder` / `PartyRuntimePoller`）；
3. 已知待调项：投影每层露出比例（`RowStepFraction = 0.45`）、5 人时是否压顶栏、点击时卡面从投影尺寸跳到"被拿起"尺寸的落差、
   共享药水栏顺序按队伍槽位而非拾取时间。

---

## 9. 回滚 / 版本历史

| 版本 | 关键内容 |
|---|---|
| v0.23.0 | 自动接手改事件驱动（不轮询）+ 切人彻底放开；**但事件补丁漏 `[HarmonyPatch]`、自动接手挂空** |
| v0.23.1 | 补上特性 + 自动接手改在 `SetRun` 挂载 + 加离房闸门 |
| v0.23.2 | 投影左边缘夹取 + 宝箱预判票 + 选人图标同步 + UI 重绑延后 |
| v0.23.3–v0.23.5 | 投影对齐头像/纵向回滚；升幕"代确认"兜底（用户认为这是稳定版） |
| v0.23.6 | 你要求的"只在按继续时换人"（**后来证明会卡死在 BOSS 房间**） |
| v0.23.7–0.23.9 | 选人少重绘 + 成员行重排/停抖（**保留**，与换人规则无关） |
| **v0.24.0** | **回滚到 0.23.5 换人语义**（用户 06:05 拍板），保留 0.23.7–9 的界面修复 |
| v0.24.2 | 投影：X 对齐头像左边缘、Y = 屏幕中心线与头像中值 |
| v0.24.4 | 投影位置/可见性变化才写（砍掉每帧 transform 重算）；帧耗探针按用户要求移除 |
| （v0.25.0，**已封存未采用**） | 模式互斥开关 / 手牌堆叠且可直接打出 / 共享药水栏 / 团队模式一次结束全队 —— 代码在 `archive\LocalPartyPlus-v0.25.0-team-mode.zip` |
| **v0.24.4-clean（当前）** | 用户 07:16：回滚到 06:30 的 v0.24.4 + 删掉三处死代码；本文档即此状态的底稿 |

回滚办法：本工程**没有 git**。回滚靠"改源码重编"或"从 `archive\*.zip` 解压覆盖"（`dist\` 与游戏目录里的 dll 都只是产物）。
`vendor\LocalParty-v0.7.6\LocalParty.dll` 永远可以用来跑反向对照，确认断言不是空转。

---

## 10. 封存件

| 文件 | 内容 |
|---|---|
| `archive\LocalPartyPlus-v0.25.0-team-mode.zip` | 团队模式完整树：源码 + 脚本 + 文档 + `dist\` 产物（dll sha256 `B2C9BED9…`）。解压即可继续做 |
| `archive\LocalPartyPlus-v0.24.4-baseline.zip` | 当前主工程（v0.24.4 + 删死代码后）的完整树，用作还原点 |
