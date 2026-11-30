# 重构方针：整局游戏都走"原版多客户端"流程

> 用户的模型（原话）：「类似 2 个窗口本地玩杀戮尖塔 2，我们再对部分事件进行一个连续自动化整合不用切人而已」。
> 一句话：**每个队员都是一个独立的本地客户端**，各自跑原版状态机；我们只额外做两件事——
> ① 把"本机是谁"从一个队员换到另一个队员；② 某人决策完成后，自动把操控权交给下一个还没决策的人。
> 凡是我们自己发明流程（自己记账、自己调 OnPicked、替别人投票、替全队确认）的地方，都是 bug 的来源，
> 一律改回原版状态机。

## 三条硬规则

1. **不许绕开原版状态机**。每个系统的 session/轮次/结算都必须由原版自己开、自己收。
   反例：旧宝箱协调器自己维护轮次并手调 `OnPicked`，某个回合没走到 `AwardRelics` 就留下
   `_currentRelics != null`，下一间宝箱的 `BeginRelicPicking` 直接抛
   `Attempted to start new relic picking session while one was already occurring!`。
2. **我们的队员不是 dummy player**。原版里凡是"给假玩家随机决定"的分支（`VoteForDummyPlayers`、
   `RunManager.IsSingleplayerOrFakeMultiplayer` 相关特判）都要挡住，让本人自己决定。
3. **切人只换"本机身份"，不动数据**。`LocalContext.NetId` + 各 synchronizer 的 `_localPlayerId`
   + 界面归属；绝不复用一个人的决策去填另一个人。

## 各系统对照表

| 系统 | 原版状态机（依据 0.114 反编译） | 现状 | 目标 / 状态 |
| --- | --- | --- | --- |
| 宝箱 | `BeginRelicPicking` 生成每人一件 → 每人投票 → 集齐 `AwardRelics` → `EndRelicVoting`；多人同名件有原版"抢遗物"小游戏，没人投的给安慰奖 | 本轮重构：屏蔽 `VoteForDummyPlayers`，只按人轮换 `_localPlayerId` + 交操控权 | ✅ v0.17.0 |
| 奖励 | `RewardsSetSynchronizer` 每人一个 set，`RewardsSet.Offer` 按 `LocalContext.IsMe` 弹 | 已按人切界面 + 选完自动切下一位 | ✅ |
| 商店 | `MerchantSynchronizer` 每人一个 `MerchantInventory` | 已按人切库存 + 「继续」切下一位 | ✅ |
| 地图 | `MapSelectionSynchronizer` 要 `_votes.All(...)` 才移动 | 队长=当前操控者，同一帧把票补齐（不等票） | ✅ |
| 升幕 | `ActChangeSynchronizer._readyPlayers` 全 true 才 `MoveToNextAct` | 每人自己确认；死亡队员代确认 | ✅ |
| 火堆 | `RestSiteSynchronizer` 每人一份 options + `completionTaskSource` | 原版 `ChooseLocalOption` + 选完交给下一位有选项的队员（不再硬切回 P1） | ✅ v0.19.0 |
| 事件 | `EventSynchronizer._events` 每人一份 `EventModel`；共享事件是"投票"（`_playerVotes`，全票后 host 随机取一票） | 非共享：每人各自决策 + 交房间；共享：交回原版投票，只做交接 | ✅ v0.19.0 |
| 事件界面 | `NEventRoom.Create(EventModel,…)` 进房绑死一份，无 rebind 接口 | 切人时 `ShowEventFor` 就地重绑（标题/描述/选项/信号） | ✅ v0.19.0 |
| 战斗回合 | `private AllPlayersReadyToEndTurn(CombatTurnState)` 在假联机分支里**直接 return true** | 挂私有重载：全员结束（死亡算结束）+ 当前玩家侧 | ✅ v0.19.0 |
| 卡牌/遗物/药水选择 | `CardSelectCmd` / `Reward` / `PotionProcure` 按 owner 走 | `LocalCardChoicePatch` / `LocalRelicChoicePatch` / `PotionProcureOwnerPatch` / `HookChoice*Patch` | ✅ 已审：这些只改"这次选择归谁"，没有"替别人做决定" |
| 界面归属 | 只有一套 UI（单进程） | 地图（按人记账）+ 事件（就地重绑）+ 看牌界面（关掉） | ✅ v0.20.0 |

## 事件界面按人重建（下一轮第一件事）

依据：
- `NRun.EventRoom => _roomContainer.CurrentScene as NEventRoom`（只读计算属性）→ 换事件只能换场景。
- `NEventRoom.Create(eventModel, runState, isPreFinished)`；`_Ready` 里
  `if (_event.Node != null) throw new InvalidOperationException("Tried to create event room, but event already has a node!")`。
- `_ExitTree` 会 `_cts.Cancel()`、解订阅 `_event.StateChanged`；`SetupLayout` 是 async（含 0.2s 等待）。

所以必须带护栏：
1. 只在 `EventRoom` 且"当前显示的事件 ≠ 新操控者的事件"时动手；
2. 新事件模型的 `Node` 必须为 null（否则先清节点）；
3. 换场景失败 → 恢复旧房间节点，别让事件房间变成空壳；
4. 快速连切要丢掉中间态（`SetupLayout` 还在 await 时不要再次替换）。

## 验证方式（每一条都要能复现）

```
pwsh -File .\build.ps1 -Clean            # 0 个错误 + 打印 sha256
pwsh -File .\tools\verify-changes.ps1    # 结构断言全 PASS，exit=0
pwsh -File .\tools\verify-changes.ps1 -Dll .\vendor\LocalParty-v0.7.6\LocalParty.dll  # 必须大面积 FAIL
pwsh -File .\install.ps1 -Apply          # 哈希一致 True
pwsh -File .\tools\selfcheck.ps1         # 114 个反射目标 missing=0
```
运行时证据看 `%APPDATA%\SlayTheSpire2\logs\godot.log`：`Loaded LocalParty vX`（确认跑的是哪一版）、
`Treasure: handing the relic pick over to member N`、`Rewrote the cached local player id`、
以及任何 `InvalidOperationException` / `Attempted to start` / `Nullable object`。

## 回滚

每轮改动都在 `dist\LocalParty\` 里有对应 dll；回滚 = 把上一版 dll 覆盖回
`Steam\steamapps\common\Slay the Spire 2\mods\LocalParty\` 并重启游戏。
