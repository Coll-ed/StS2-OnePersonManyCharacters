# 切人（v0.11.6 现状 + 下一步）

用户的原话：「不好去分清楚自己切了谁；P1 完成流程等 P2，P2 在拿卡牌，切回 P1 想看怎么取舍的时候
还是处于 P2 奖励界面；卡牌抽搐仍然存在；自动切换有好有坏。」

拆成四个独立问题，逐个记事实与做法。

---

## 1) 「切了谁」看不出来 —— 已用原版多人头像条解决（本机可验）

0.114 事实（`_decompile\sts2full`）：

```csharp
// NGlobalUi.Initialize(runState)
MultiplayerPlayerContainer.Initialize(runState);

// NMultiplayerPlayerStateContainer.Initialize(runState)
_runState = runState;
if (_runState.Players.Count <= 1) return;                     // 单人局不建
Player me = LocalContext.GetMe(_runState);
_nodes.Add(NMultiplayerPlayerState.Create(me));                // 先给自己建一格
foreach (var p in _runState.Players.Except(new[]{ me })) ...   // 再给别人建
```

也就是说：**只要 runState 里有 >1 个玩家，这条头像条本来就该存在**（它显示每个角色的血/能量/回合状态，
`NMultiplayerPlayerState.Hitbox` 是原版 `NButton`，已经连了 `Released`）。

`src\Ui\PartyAvatarRow.cs`：

- `Ensure(runState)`：头像条没建出来（`GetChildCount()==0` 且队伍 >1）就调一次原版 `Initialize(runState)`；
  给每格的 `Hitbox.Released` 接「点头像 → `PartyController.SwitchTo(那个角色)`」（用 meta 防重复连接）。
- `SetCurrent(player)`：当前操控者 `OnCreatureHovered()`、其余 `OnCreatureUnhovered()`
  —— 这是原版自己的高亮状态（`_isCreatureHovered` + `UpdateHighlightedState()`，持续有效，不是一次性动画）。
  用 `_currentNetId` 缓存，避免每帧重设导致抖动。
- `PartyRuntimePoller.EnsureAvatarRow()`（33ms）兜底；`PartyController.SwitchTo` 里也立刻调一次。

## 2) 切人后还停在"别人的界面" —— 未解决，机制已查清

事实：**奖励界面是按玩家开关的，开关条件是"你是不是本地玩家"**。

```csharp
// RewardsSet.Offer()
Task task = _synchronizer.BeginRewardsSet(this);   // 每名玩家的奖励集都会登记
...
if (LocalContext.IsMe(Player)) {                   // ← 只有"我"的奖励才开界面
    NRewardsScreen.ShowScreen(this, flag, Player.RunState);
}
await task;
```

所以 P2 拿卡时，P1 的屏幕当然还是 P2 的那一屏（P1 自己没有待处理界面，也就没有新界面替换）。
`NRewardsScreen.ShowScreen(RewardsSet set, bool fromCombat, IRunState runState)` **是 public static**。

下一步做法（据上面两条）：

1. 切人前：如果 `NOverlayStack.Instance.Peek()` 是"某人专属"的界面（`NRewardsScreen`、
   `NCardRewardSelectionScreen`、`NCardGridSelectionScreen` …），把它关掉 —— 待处理状态在
   `RewardsSetSynchronizer` 里，不会丢。
2. 切人后：取新玩家的未完成奖励集并重开界面：
   - 反射 `RewardsSetSynchronizer.GetRewardStateForPlayer(player)`（private）→ `PlayerRewardState.rewardsStack`（`List<RewardsSetState>`）
   - 栈顶 `RewardsSetState.set`，若 `IsRewardsSetCompleted(set) == false` → `NRewardsScreen.ShowScreen(set, set.Room is CombatRoom, runState)`
3. 同类界面各做一遍：卡牌三选一（`NCardRewardSelectionScreen`）、休息点、商店。
   休息点还有独立的坑：日志里反复出现
   `Rest site option SmithRestSiteOption was selected, but it was not in the list of rest site options!`
   —— 休息点选项列表是**按玩家**的（`RestSiteSynchronizer` 有 `PlayerRestSite`），跨人操作就会对不上。

## 3) 卡牌抽搐 —— v0.11.8 已改成"搬牌不建牌"

原版手牌 `NPlayerHand` 是**被动容器**：卡由 `CardPileCmd` 在"这张牌属于本地玩家"时
`hand.Add(NCard, index)` / `hand.Remove(model)`，`OnCombatStateChanged` 只做 `holder.UpdateCard()`，
**从不整手重建**。我们原来照旧"清空再 Create 一堆 NCard"，于是：
- 新 `NCard` 默认在界面 (0,0) → 看到牌从**左上角**飞到自己位置；
- 奇巧（Sly）、指定消耗这类牌每次手牌数量变化都会被 `RefreshIfDesynchronized` 判成失同步 →
  `ResetBinding + SwitchTo` → 又整手重建一次 → 又抖。

现在的 `CombatUiRebinder.SyncHand(hand, playerCombatState)`：
1. 手上不属于新玩家的牌 → 走原版 `hand.Remove(model)`（只摘 holder），再把牌节点放回桌面
   （`NCombatRoom.Instance.Ui.AddChildSafely`）——和原版 `MoveCardNodeToNewPileBeforeTween` 同一条路；
2. 新玩家手上缺的牌 → 先 `NCard.FindOnTable(card)` 复用桌面上**同一张牌的节点**（原版 `CardPileCmd`
   也是靠它找节点），找不到才 `NCard.Create`；
3. 搬完 `SnapHandIntoPlace`（`HandPosHelper.GetPosition/GetAngle/GetScale` + `SetScaleInstantly`
   + 直接写 `Position`）→ 牌"就在手里"，没有入场动画。

`RefreshIfDesynchronized` 的修复路径也改成调 `SyncHand`，不再 `SwitchTo`（不再重建）。
`ClearHand` 已删除。

## 3b) 「切到谁，谁就得是"队长"」—— v0.11.8

`RunManager` 上 14 个 synchronizer，其中 7 个在构造时把本地玩家 id 缓存进 `_localPlayerId`：
`EventSynchronizer / FlavorSynchronizer / OneOffSynchronizer / RestSiteSynchronizer /
RewardsSetSynchronizer / RewardSynchronizer / TreasureRoomRelicSynchronizer`。
它们不看 `LocalContext`，所以不重写就会"人切了、奖励/休息点还按上一个角色算"。

`PartyController.RewriteSynchronizerLocalPlayerIds` 现在扫 `RunManager` 的**全部成员**
（属性 + 私有字段），对任何带 `ulong _localPlayerId` 的对象写入新 id，并打印重写条数——
日志里能看到 `Rewrote the cached local player id on N synchronizer(s) → X`；
如果哪天游戏改了字段名，这条会变成 0，就能立刻发现。

`BranchingPlayerChoiceContext` / `HookPlayerChoiceContext` 也缓存 `_localPlayerId`，但它们是**每次选牌新建**的；
切人时若正处于选牌，`SwitchTo` 本来就会拒绝（`Hand.InCardPlay || IsInCardSelection`），所以不需要重写。


## 4) 自动切换 —— 待做取舍

现在有两套自动切：`OnTurnStarted`（回合开始保当前/死了才换）与 `AutoSwitchEndedPlayer`
（有人结束回合就顺势切下一个）。用户说"有好有坏"。

可调的三处：
- 回合开始是否**强制**停在当前操控者（现在已经是了）；
- 结束回合后是否自动切（`config.ini` 的 `auto_switch_after_end_turn`）；
- 自动切是否只在 `NCharacterSelectScreen` 之外生效 / 是否在"该角色有待处理界面"时跳过。

建议做成三档（关 / 只切给还有事可做的角色 / 老行为），由配置选。**这一条要用户拍板再改**。
