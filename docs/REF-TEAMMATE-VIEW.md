# 参考实现调研：右键队友头像观战 / 显示队友手牌

两个工坊模组反编译到了 `_decompile\mods\`（`ilspycmd -p`），下面记**它们实际怎么做的**，
以及我们（LocalParty）能直接借哪一段。记这一份是因为：它解答了我们卡住的两个问题
——切人为什么可以不抽搐、队友手牌怎么画。

---

## A. SpectateMate（工坊 3832499210，`SpectateMate.dll`，依赖 RitsuLib）

> 「（功能）右键队友头像观战」——右键队友头像 → 整屏 UI 切到那个人，看的还是别人的视角。

### 入口

`SpectateMate.Patches.AvatarRightClickPatch`：postfix `NMultiplayerPlayerState._Ready`。

```csharp
Player player = __instance.Player;
NButton hitbox = __instance.Hitbox;          // 头像上的按钮
if (hitbox == null || IsLocal(player) || hitbox.HasMeta("SpectateMate_bound")) return;
hitbox.Connect(SignalName.MouseReleased, ... ButtonIndex == 2 && !Pressed → SpectateOverlay.Toggle(player));
```

`IsLocal` 判定 = `RunManager.Instance.NetService.NetId == player.NetId`。

### 关键手法：不重建 UI，而是把现成控件的**内部绑定**改成指向目标玩家

`SpectateMate.Ui.DisplayedPlayer`：

```csharp
public static bool Push() {                       // 临时把"我是谁"改掉
    if (_depth == 0) { _savedNetId = LocalContext.NetId; LocalContext.NetId = target.NetId; }
    _depth++; return true;
}
public static void With(Player player, Action action) { _target = player; Push(); try { action(); } finally { Pop(...); } }
```

`SpectateMate.Ui.SpectateUi.Apply(target)` → `DisplayedPlayer.With(shown, Rebuild)`，`Rebuild` 分四步：

| 部件 | 做法 | 用到的东西 |
|---|---|---|
| 顶栏 金币/血/牌库 | 重挂事件 | `TopBarRebind.Gold/Hp/Deck(topBar.Gold, shown)` |
| 药水 | 清空 + 在切换后的上下文里重新 Initialize | `ContainerClear.Potions(topBar.PotionContainer)` → `PotionContainer.Initialize(_runState)` |
| 遗物栏 | 同上 | `ContainerClear.Relics(inventory)` → `inventory.Initialize(_runState)` |
| 抽/弃/消耗牌堆 | **反射改字段 + 重挂两个事件**，不新建节点 | `ReflectionUtil.Set(pile, "_pile", pile2)`；从旧 `CardPile` 摘、给新 `CardPile` 挂 `CardAddFinished`/`CardRemoveFinished`；再写 `_currentCount`、`_countLabel` |
| 星 | `NStarCounter.Initialize(shown)` | |
| 能量球 | 同角色就换 `_player` + 重挂 `EnergyChanged`；不同角色才新建节点 | `ReflectionUtil.Set(counter,"_player",shown)`；`PlayerCombatState.EnergyChanged` 挂私有 `OnEnergyChanged`（`Action<int,int>`）；`RefreshLabel` |

`CombatWidgetRebind.RebuildEnergy` 里那句判断很关键：

```csharp
string path = shown.Character.EnergyCounterPath;   // 每个角色的能量球是不同场景
if (path == currentPath) { RebindEnergy(counter, shown); return; }   // 同角色：只换绑定，不换节点
var fresh = NEnergyCounter.Create(shown);                            // 不同角色：才必须换节点
```

**这就是"切换非常完美、不抽搐"的来源**：绝大多数情况下节点一个都不动，只把内部引用和事件换掉。

### 手牌：不碰原版手牌，另挂一层

`SpectateUi.SyncHandEnabled(target)` 先把原版手牌 `AnimDisable`（战斗中切 4 帧确认再动，防抖），
然后 `HandMirror.Sync(手牌节点, 目标的手牌) → Rebuild(...)`：

- 在 `NPlayerHand` 下挂一个 `Control`（`SpectateMateHandLayer`），几何照抄原版 `VanillaHandVisibility.ContainerOf(hand)` 的锚点；
- 每张牌：`NCard.Create(model, ModelVisibility.Visible)` + `NHandCardHolder.Create(card, hand)`，
  位置/角度/缩放用 `HandPosHelper.GetPosition/GetAngle/GetScale`；
- 入场、出牌、弃牌、消耗用 `CardFlight`（自己写的小飞行器）；
- 手牌内容用 `Id#升级等级@附魔` 拼 key，key 不变就不重建；
- 观战期间 `SpectateUi.SetInteraction(false)` → `InteractionBlocker` 屏蔽"我能出牌"的错觉。

退出：`RestoreOwnHandState()`（把原版手牌 `AnimEnable` + `ForceRefreshCardIndices()`）→ `Apply(null)`。

---

## B. Show Player Hand Cards（工坊 3747606660，`STS2-ShowPlayerHandCards.dll`）

> 队友头像旁边飘一排他自己的手牌（小牌，鼠标可穿透，可拖动改位置）。

`STS2ShowPlayerHandCards.Utils.HandCardDisplayService`：

- **数据源**：`SubscribeCurrentCombat()` 遍历 `NGlobalUi.MultiplayerPlayerContainer` 的子节点，
  取 `NMultiplayerPlayerState.Player`，跳过 `LocalContext.IsMe(player)`；
  给 `player.PlayerCombatState.Hand`（`CardPile`）挂 `ContentsChanged += ...` → 打脏标记 →
  `Callable.From(...).CallDeferred()` 合批，避免每张牌一次重建。
- **容器**：每个队友一个 `CardDisplayContainer : HBoxContainer`，`AddChild` 到那个
  `NMultiplayerPlayerState` 下面；`_Process` 每帧把 `GlobalPosition` 拉回
  `LayoutSettingsSnapshot.Current.GetSlotPosition(GetSlotIndex())`（拖动后写回设置，所以位置持久）。
- **每张牌**：`NCard.Create(model, ModelVisibility.Visible)`，`Scale = 1 * GetMiniCardScale()`，
  复用同一个 `NCard`（`_nCard.Model = card`）而不是重建；
  `UpdateVisuals(PileType.Hand, CardPreviewMode.Normal)`；
  `MouseFilter = Ignore` 并递归传给子节点（鼠标穿透，点它不会误触）；
  hover 用 `NHoverTipSet.CreateAndShow(Wrapper, new CardHoverTip(card), HoverTipAlignment.Right)`。
- **牌面描述**：`model.GetDescriptionForPile(PileType.Hand, model.CurrentTarget)` 写进 `%DescriptionLabel`。
- 战斗结束 `HideAll()`。

值映射（`ModelVisibility`）：`None=0, Visible=1, NotSeen=2, Locked=3`；
`CardPreviewMode`：`None=0, Normal=1, Upgrade=2, MultiCreatureTargeting=3`。
反编译里出现的 `(ModelVisibility)1` = `Visible`，`(CardPreviewMode)1` = `Normal`。

---

## C. 对 LocalParty 的可用结论

1. **切人抽搐**：我们现在是"拆了重画"。改成 SpectateMate 的"换绑定"——
   `NEnergyCounter._player` + 重挂 `PlayerCombatState.EnergyChanged`、
   `NCombatCardPile._pile` + 重挂 `CardAddFinished`/`CardRemoveFinished`、
   遗物/药水走 `ContainerClear + Initialize`。
   只有角色 `EnergyCounterPath` 不同时才允许新建节点（那时抖动不可避免，但也是必要的）。
2. **显示队友手牌**：直接照 B 做——mini `NCard` 挂在队友的 `NMultiplayerPlayerState` 上，
   订阅 `CardPile.ContentsChanged`，鼠标穿透，hover 出 tooltip。
3. 两份实现都说明：**原版 UI 是可以"就地改绑定"的**，不需要自绘，也不需要每帧重建。
