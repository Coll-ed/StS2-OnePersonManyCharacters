using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

internal static class CombatUiRebinder
{
	// 界面和模型对不上要连续看这么多帧才动手：抽牌/打牌的飞行动画最长 0.25s（≈8 帧），
	// 太急就会在动画中途"纠正"，表现出来就是"抽牌动画被跳过"。
	private const int DesyncFramesBeforeRepair = 20;

	private static int _desyncFrames;

	// 上一次绑定到谁：内容没变就不重建，免得每回合开始或每次冗余 SwitchTo 都把能量球/牌堆/手牌拆了重画（观感抽搐）。
	private static ulong? _boundNetId;

	private static ulong? _boundPilesNetId;

	private static ulong? _boundEnergyNetId;

	private static ulong? _boundStarNetId;

	// 能量球容器的原始位置：原版只在"总有星辉"的角色开局时把它右移给星辉让位，之后不再还原。
	private static Vector2? _energyHome;

	internal static void ResetBinding()
	{
		_boundNetId = null;
		_boundPilesNetId = null;
		_boundEnergyNetId = null;
		_boundStarNetId = null;
		_desyncFrames = 0;
		_energyHome = null;
		_rebindPending = false;
		_pendingNetId = null;
	}

	private static readonly FieldInfo PilesField = AccessTools.Field(typeof(NCombatUi), "_combatPilesContainer");

	private static readonly FieldInfo StarField = AccessTools.Field(typeof(NCombatUi), "_starCounter");

	private static readonly FieldInfo EnergyField = AccessTools.Field(typeof(NCombatUi), "_energyCounter");

	private static readonly FieldInfo HandStateField = AccessTools.Field(typeof(NPlayerHand), "_combatState");

	private static readonly FieldInfo CombatPileField = AccessTools.Field(typeof(NCombatCardPile), "_pile");

	private static readonly FieldInfo StarPlayerField = AccessTools.Field(typeof(NStarCounter), "_player");

	private static readonly FieldInfo StarListeningField = AccessTools.Field(typeof(NStarCounter), "_isListeningToCombatState");

	private static readonly FieldInfo StarLerpField = AccessTools.Field(typeof(NStarCounter), "_lerpingStarCount");

	private static readonly FieldInfo StarVelocityField = AccessTools.Field(typeof(NStarCounter), "_velocity");

	private static readonly MethodInfo StarChangedMethod = AccessTools.Method(typeof(NStarCounter), "OnStarsChanged", (Type[])null, (Type[])null);

	private static readonly EventInfo StarsChangedEvent = typeof(PlayerCombatState).GetEvent("StarsChanged");

	private static readonly MethodInfo PlayerEndedTurnMethod = AccessTools.Method(typeof(NEndTurnButton), "AfterPlayerEndedTurn", (Type[])null, (Type[])null);

	private static readonly MethodInfo PlayerUnendedTurnMethod = AccessTools.Method(typeof(NEndTurnButton), "AfterPlayerUnendedTurn", (Type[])null, (Type[])null);

	// 用户 05:17 日志里的一次「卡牌自动化延续失败」：
	//   [WARN] [LocalParty] Ignored party switch while a card play/selection is active.
	// 这是"人已经切了（LocalContext 改完了），战斗 UI 却整块没跟上"——能量球/结束回合按钮/牌堆还挂在原来那位身上，
	// 直到下一次切人才修好。切人本身不能再被丢掉（用户明确要求随时可切、状态只是暂停），
	// 所以这里改成**延后重绑**：先把这件事记下来，等那一手牌打完/选牌界面收起，由轮询把它补上。
	private static bool _rebindPending;

	private static ulong? _pendingNetId;

    private static bool HasAwaitingCardPlays(NPlayerHand hand)
    {
        return AccessTools.Field(typeof(NPlayerHand), "_holdersAwaitingQueue")?.GetValue(hand)
            is System.Collections.ICollection pending && pending.Count > 0;
    }

    public static void Rebind(NCombatUi ui, CombatState state, Player player)
	{
		if (ui.Hand.InCardPlay || ui.Hand.IsInCardSelection || HasAwaitingCardPlays(ui.Hand))
		{
			_rebindPending = true;
			_pendingNetId = player.NetId;
			ModLog.Info($"Combat UI rebind for member {player.NetId} deferred: a card play/selection is still active (it will be applied when that finishes).", 1);
			return;
		}
		_rebindPending = false;
		_pendingNetId = null;
		// Do not cancel or reparent queued play holders during a member UI hand-off.
		PlayerCombatState val = player.PlayerCombatState ?? throw new InvalidOperationException("The selected player has no combat state.");
		bool samePlayer = _boundNetId == player.NetId;
		if (!samePlayer)
		{
			// 不重建：原版每张牌在桌上都有节点（NCard.FindOnTable），切人只是把这些节点搬进/搬出手牌。
			// 重建才会看到"从左上角飞进来"，而且奇巧/指定消耗这类牌每次手牌数量一变就会触发一次。
			// 只在"真的对不上"时才搬：开场第一次绑定时界面通常是干净的，
			// 这时候动手就会把正在飞进来的牌收走 —— 也就是"第一回合抽牌动画被跳过 + 屏幕下方留一块白色残片"。
			HandStateField.SetValue(ui.Hand, state);
			if (HandIsStale(ui.Hand, val))
			{
				SyncHand(ui.Hand, val);
				ui.Hand.ForceRefreshCardIndices();
			}
		}
		NCombatPilesContainer val3 = (NCombatPilesContainer)PilesField.GetValue(ui);
		if (_boundPilesNetId != player.NetId)
		{
			DetachPileListeners((NCombatCardPile)(object)val3.DrawPile);
			DetachPileListeners((NCombatCardPile)(object)val3.DiscardPile);
			DetachPileListeners((NCombatCardPile)(object)val3.ExhaustPile);
			val3.Initialize(player);
			_boundPilesNetId = player.NetId;
		}
		// 能量球的横向位置要在建新球之前定下来（原版 Activate 就是这么排的）
		if (_boundEnergyNetId != player.NetId)
		{
			PlaceEnergyCounter(ui, player);
			object? value = EnergyField.GetValue(ui);
			NEnergyCounter val5 = (NEnergyCounter)((value is NEnergyCounter) ? value : null);
			if (val5 != null)
			{
				Node parent = ((Node)val5).GetParent();
				if (parent != null)
				{
					parent.RemoveChild((Node)(object)val5);
				}
				((Node)val5).QueueFree();
			}
			NEnergyCounter val6 = NEnergyCounter.Create(player) ?? throw new InvalidOperationException("Failed to create the active player's energy counter.");
			((Node)ui.EnergyCounterContainer).AddChild((Node)(object)val6, false, (InternalMode)0);
			EnergyField.SetValue(ui, val6);
			_boundEnergyNetId = player.NetId;
		}
		if (_boundStarNetId != player.NetId)
		{
			RebindStarCounter(ui, player);
		}
		ui.EndTurnButton.Initialize(state);
		if (CombatManager.Instance.IsPlayerReadyToEndTurn(player))
		{
			PlayerEndedTurnMethod.Invoke(ui.EndTurnButton, new object[2] { player, true });
		}
		else
		{
			PlayerUnendedTurnMethod.Invoke(ui.EndTurnButton, new object[1] { player });
		}
		ui.EndTurnButton.RefreshEnabled();
		ui.Hand.EnableControllerNavigation();
		_boundNetId = player.NetId;
		_desyncFrames = 0;
	}

	// 星辉（储君的资源）走原版 NStarCounter。原版的 Initialize 是"一次性的"：
	// 它只在 _isListeningToCombatState 为 false 时才订阅 StarsChanged，而这个字段一旦置 true 就再也不会回落。
	// 我们拿着同一个节点换人，于是：界面上是新的那个人，数据却还接着上一个人的事件。
	// 更直观的毛病是位置：原版 Activate 里会给"总有星辉"的角色把能量球右移到 (100,806) 给星辉让位，
	// 我们换到储君时没做这一步，星辉就落在能量球底下/屏幕边上 —— 看起来就是"星辉没显示"。
	private static void RebindStarCounter(NCombatUi ui, Player player)
	{
		NStarCounter counter = (NStarCounter)StarField.GetValue(ui);
		if (counter == null || !GodotObject.IsInstanceValid((GodotObject)(object)counter))
		{
			_boundStarNetId = player.NetId;
			return;
		}
		DetachStarListener(counter);
		ClearStarGainVfx(counter);
		counter.Initialize(player);
		// 数字从新玩家的真实值开始，别从上一个人的值滑过来
		StarLerpField?.SetValue(counter, (float)player.PlayerCombatState.Stars);
		StarVelocityField?.SetValue(counter, 0f);
		if (EnergyField.GetValue(ui) is NEnergyCounter energy && ((Node)counter).GetParent() != (Node)(object)energy)
		{
			((Node)counter).Reparent((Node)(object)energy, true);
		}
		_boundStarNetId = player.NetId;
	}

	private static void DetachStarListener(NStarCounter counter)
	{
		try
		{
			if (StarListeningField?.GetValue(counter) is not bool listening || !listening)
			{
				return;
			}
			if (StarPlayerField?.GetValue(counter) is not Player previous || previous.PlayerCombatState == null)
			{
				return;
			}
			if (StarsChangedEvent == null || StarChangedMethod == null)
			{
				return;
			}
			Delegate handler = StarChangedMethod.CreateDelegate(StarsChangedEvent.EventHandlerType, counter);
			StarsChangedEvent.RemoveEventHandler(previous.PlayerCombatState, handler);
			StarListeningField.SetValue(counter, false);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not detach the star counter from the previous member: {ex.Message}", 1);
		}
	}

	// 原版 UpdateStarCount 拿到星星时会往自己身上塞一个 star_gain_vfx（Node2D）再动效自毁。
	// 换人瞬间还挂着上一个人的这个特效，就会在原来的位置留下一块白色碎片。星辉自己的节点全是 Control，
	// 所以这里的 Node2D 子节点一定是这类残留。
	private static void ClearStarGainVfx(NStarCounter counter)
	{
		foreach (Node child in ((IEnumerable)((Node)counter).GetChildren(false)).Cast<Node>().ToList())
		{
			if (child is Node2D)
			{
				((Node)counter).RemoveChildSafely(child);
				child.QueueFreeSafely();
			}
		}
	}

	private static void PlaceEnergyCounter(NCombatUi ui, Player player)
	{
		try
		{
			Control container = (Control)(object)ui.EnergyCounterContainer;
			if (container == null)
			{
				return;
			}
			// 第一次见到它时记下原版摆的位置（只有"总有星辉"的角色会被原版动过，所以记到的就是默认值）
			_energyHome ??= container.Position;
			if (player.Character.ShouldAlwaysShowStarCounter)
			{
				container.SetPosition(new Vector2(100f, 806f), true);
			}
			else if (_energyHome.HasValue)
			{
				container.SetPosition(_energyHome.Value, true);
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not place the energy counter for the active member: {ex.Message}", 1);
		}
	}

	// 切人时"搬牌不建牌"：
	//   · 手上不属于新玩家的牌 → 走原版 hand.Remove（只摘 holder），牌节点 QueueFreeSafely 交回 NodePool
	//   · 新玩家手上缺的牌 → 先找桌面上已有的同一张牌（NCard.FindOnTable），没有就 NCard.Create（从池里取）；
	//     新建的从牌堆位置长出来（原版的观感），不从 (0,0) 飞。
	private static void SyncHand(NPlayerHand hand, PlayerCombatState combat)
	{
		try
		{
			List<CardModel> wanted = combat.Hand.Cards.ToList();
			List<NHandCardHolder> holders = ((IEnumerable)((Node)hand.CardHolderContainer).GetChildren(false))
				.OfType<NHandCardHolder>()
				.ToList();
			foreach (NHandCardHolder holder in holders)
			{
				try
				{
					if (holder == null || !GodotObject.IsInstanceValid((GodotObject)(object)holder))
					{
						continue;
					}
					// 正在拖动/排队等出牌的牌由原版自己收回手牌，别在这里抢
					if (hand.IsAwaitingPlay(holder))
					{
						continue;
					}
					CardModel? model = ModelOf((NCardHolder)holder);
					if (model != null && wanted.Contains(model))
					{
						continue;
					}
					if (model != null)
					{
						NCard? cardNode = ((NCardHolder)holder).CardNode;
						hand.Remove(model);
						if (cardNode != null && GodotObject.IsInstanceValid((GodotObject)(object)cardNode))
						{
							cardNode.QueueFreeSafely();
						}
					}
					else
					{
						// 节点已经死了（或本来就没有牌）：把 holder 丢掉，牌由下面的补齐循环重新建
						if (((NCardHolder)holder).CardNode != null)
						{
							ModLog.Warn($"Dropping a hand holder whose card node is gone ({CountShown(hand)} shown, {wanted.Count} in model); rebuilding that card.", 1);
						}
						hand.RemoveCardHolder((NCardHolder)holder);
					}
				}
				catch (Exception ex)
				{
					// 一个坏 holder 不能把整次搬运带走（否则"牌消失后怎么刷都回不来"）
					ModLog.Warn($"Could not evict a stale hand holder: {ex.Message}", 1);
				}
			}
			foreach (CardModel card in wanted)
			{
				if (hand.GetCardHolder(card) != null)
				{
					continue;
				}
				// 按官方文档（BaseLib Wiki → Utilities → Node Pooling）：
				// NCard 是 IPoolable，节点离开场景树时要经 QueueFreeSafely 交回 NodePool，
				// 下次 NCard.Create 直接从池里取（不实例化场景，也不留孤儿节点）。
				// 之前"把节点摘下来藏着等切回来复用"会绕开池子，既漏节点又可能被原版二次释放
				// （日志里的 "Tried to free object NCard back to pool"）。
				NCard? node = NCard.FindOnTable(card);
				if (node != null && IsInPlayQueue(node))
				{
					// "待出牌队列"里的节点不能搬：搬走队列不知道，那张牌会卡在队列槽位里被摆到屏幕外
					continue;
				}
				bool fresh = node == null;
				if (fresh)
				{
					node = NCard.Create(card, (ModelVisibility)1);
				}
				if (node == null)
				{
					continue;
				}
				if (fresh)
				{
					NCombatRoom.Instance?.Ui.AddChildSafely(node);
					node.Position = (card.Pile?.Type ?? PileType.Hand).GetTargetPosition(node);
					node.UpdateVisuals(PileType.Hand, CardPreviewMode.Normal);
				}
				else
				{
					node.GetParent()?.RemoveChildSafely(node);
				}
				hand.Add(node, -1);
			}
		}
		catch (Exception ex)
		{
			ModLog.Error($"Could not move the hand over to the new player: {ex}", 1);
		}
	}

	private static bool IsInPlayQueue(NCard node)
	{
		NCombatUi? ui = NCombatRoom.Instance?.Ui;
		return ui != null && ((Node)ui.PlayQueue).IsAncestorOf((Node)(object)node);
	}

	/// <summary>
	/// 切人时因为"正在出牌/选牌"而被推迟的那次 UI 重绑，由轮询补做。
	/// 条件与 <see cref="Rebind"/> 的闸门一致：出牌/选牌还在进行就继续等，结束后立刻按**当前操控者**重绑。
	/// 不重跑一遍切人：人早就切好了，缺的只是界面。
	/// </summary>
	public static void RetryPendingRebind()
	{
		if (!_rebindPending)
		{
			return;
		}
		if (!PartyController.Active || !CombatManager.Instance.IsInProgress)
		{
			_rebindPending = false;
			_pendingNetId = null;
			return;
		}
		NCombatRoom? room = NCombatRoom.Instance;
		NCombatUi? ui = room?.Ui;
		if (ui == null || !GodotObject.IsInstanceValid(ui))
		{
			return;
		}
		if (ui.Hand.InCardPlay || ui.Hand.IsInCardSelection || HasAwaitingCardPlays(ui.Hand))
		{
			return; // 还没结束，继续等
		}
		RunState? runState = PartyController.RunState;
		Player? me = runState?.GetPlayer(LocalContext.NetId.GetValueOrDefault());
		CombatState? state = CombatManager.Instance.DebugOnlyGetState();
		if (me == null || state == null)
		{
			_rebindPending = false;
			_pendingNetId = null;
			return;
		}
		ulong pending = _pendingNetId ?? 0UL;
		ModLog.Info($"Combat UI rebind for member {me.NetId} applied after the card play/selection finished (was deferred for member {pending}).", 1);
		Rebind(ui, state, me);
	}

	public static void RefreshIfDesynchronized()
	{
		if (PartyController.Active && CombatManager.Instance.IsInProgress)
		{
			NCombatRoom instance = NCombatRoom.Instance;
			NCombatUi val = ((instance != null) ? instance.Ui : null);
			if (val != null && !val.Hand.InCardPlay && !val.Hand.IsInCardSelection && !HasAwaitingCardPlays(val.Hand))
			{
				RunState? runState = PartyController.RunState;
				Player val2 = ((runState != null) ? runState.GetPlayer(LocalContext.NetId.GetValueOrDefault()) : null);
				PlayerCombatState? playerCombatState = val2?.PlayerCombatState;
				if (playerCombatState != null)
				{
					if (!HandIsStale(val.Hand, playerCombatState))
					{
						_desyncFrames = 0;
						return;
					}
					if (++_desyncFrames >= DesyncFramesBeforeRepair)
					{
						// 只把牌搬对，不重建 —— 重建会让奇巧/指定消耗这类"手牌数量变化"的牌每次抖一下
						ModLog.Warn($"Repairing stale hand UI for player {val2!.NetId}: {CountShown(val.Hand)} displayed, {playerCombatState.Hand.Cards.Count} in model.", 1);
						SyncHand(val.Hand, playerCombatState);
						val.Hand.ForceRefreshCardIndices();
						_desyncFrames = 0;
					}
					return;
				}
			}
		}
		_desyncFrames = 0;
	}

	private static int CountShown(NPlayerHand hand)
	{
		return ((IEnumerable)((Node)hand.CardHolderContainer).GetChildren(false)).OfType<NHandCardHolder>().Count();
	}

	// 手牌"被挤出屏幕"的自愈 + 取证。
	// 用户实测：出现之后**切一次人就回来了** —— 切人做的正是原版 RefreshLayout（按 HandPosHelper 重排整手）。
	// 所以那张牌其实还在手牌容器里，只是它的目标位置被推到了外面；这里把"切人能干的事"改成自动的：
	// 连续 20 次（≈0.66s，抽牌/打牌动画 0.25s，不会误判）都比 HandPosHelper 的槽位差 >300px 就按原版重排，
	// 并把具体是哪张牌、差多少打进日志 —— 下次出现时日志直接指出是谁把它推出去的。
	private const float LayoutDriftTolerance = 300f;

	private const int LayoutDriftFramesBeforeReset = 20;

	private static int _layoutDriftFrames;

	public static void GuardHandLayout()
	{
		if (!PartyController.Active || !CombatManager.Instance.IsInProgress)
		{
			_layoutDriftFrames = 0;
			return;
		}
		NCombatUi? ui = NCombatRoom.Instance?.Ui;
		if (ui == null || ui.Hand.InCardPlay || ui.Hand.IsInCardSelection || HasAwaitingCardPlays(ui.Hand))
		{
			_layoutDriftFrames = 0;
			return;
		}
		List<NHandCardHolder> holders = ((IEnumerable)((Node)ui.Hand.CardHolderContainer).GetChildren(false))
			.OfType<NHandCardHolder>()
			.ToList();
		int count = holders.Count;
		if (count == 0 || count > 10)
		{
			_layoutDriftFrames = 0;
			return;
		}
		int worstIndex = -1;
		float worstDistance = 0f;
		Vector2 worstActual = default(Vector2);
		Vector2 worstExpected = default(Vector2);
		for (int i = 0; i < count; i++)
		{
			NHandCardHolder holder = holders[i];
			if (holder == null || !GodotObject.IsInstanceValid((GodotObject)(object)holder) || ui.Hand.IsAwaitingPlay(holder))
			{
				continue;
			}
			Vector2 expected = HandPosHelper.GetPosition(count, i);
			float distance = holder.Position.DistanceTo(expected);
			if (distance > LayoutDriftTolerance && distance > worstDistance)
			{
				worstIndex = i;
				worstDistance = distance;
				worstActual = holder.Position;
				worstExpected = expected;
			}
		}
		if (worstIndex < 0)
		{
			_layoutDriftFrames = 0;
			return;
		}
		if (++_layoutDriftFrames < LayoutDriftFramesBeforeReset)
		{
			return;
		}
		_layoutDriftFrames = 0;
		CardModel? model = ModelOf((NCardHolder)holders[worstIndex]);
		ModLog.Warn($"Hand card squeezed out of place: slot {worstIndex + 1}/{count} {((model != null) ? ((AbstractModel)model).Id.Entry : "?")} at {worstActual} (expected {worstExpected}, {worstDistance:0}px off). Re-laying out the hand.", 1);
		ui.Hand.ForceRefreshCardIndices();
	}

	// holder 的牌节点可能已经被释放（"Tried to free object NCard back to pool" 之后就发生过），
	// 这时候直接读 CardNode.Model 会抛 ObjectDisposedException —— 而它会把整条修复路径带走，
	// 牌就"怎么刷都回不来"。统一走这里拿模型，拿不到就当"这个 holder 是坏的"。
	private static CardModel? ModelOf(NCardHolder holder)
	{
		try
		{
			NCard? node = holder.CardNode;
			if (node == null || !GodotObject.IsInstanceValid((GodotObject)(object)node))
			{
				return null;
			}
			return node.Model;
		}
		catch
		{
			return null;
		}
	}

	// 按"模型里有谁的牌"来判定，而不是数个数：
	// 拖动/排队中的牌、正在飞进来的牌，节点的位置和数量和模型本来就会短暂不一致，数个数就会一直误判，
	// 于是每 5 帧"修"一次（日志里那串 Repairing stale hand UI），一边修一边把牌从队列里抢走。
	private static bool HandIsStale(NPlayerHand hand, PlayerCombatState combat)
	{
		IReadOnlyList<CardModel> cards = combat.Hand.Cards;
		foreach (NHandCardHolder holder in ((IEnumerable)((Node)hand.CardHolderContainer).GetChildren(false)).OfType<NHandCardHolder>())
		{
			if (!GodotObject.IsInstanceValid((GodotObject)(object)holder) || hand.IsAwaitingPlay(holder))
			{
				continue;
			}
			CardModel? model = ModelOf((NCardHolder)holder);
			if (model == null || !cards.Contains(model))
			{
				return true;
			}
		}
		foreach (CardModel card in cards)
		{
			if (hand.GetCardHolder(card) == null)
			{
				return true;
			}
		}
		return false;
	}

	private static void DetachPileListeners(NCombatCardPile button)
	{
		object? value = CombatPileField.GetValue(button);
		CardPile val = (CardPile)((value is CardPile) ? value : null);
		if (val != null)
		{
			MethodInfo methodInfo = AccessTools.Method(((object)button).GetType(), "AddCard", (Type[])null, (Type[])null);
			MethodInfo methodInfo2 = AccessTools.Method(((object)button).GetType(), "RemoveCard", (Type[])null, (Type[])null);
			Action action = (Action)methodInfo.CreateDelegate(typeof(Action), button);
			Action action2 = (Action)methodInfo2.CreateDelegate(typeof(Action), button);
			val.CardAddFinished -= action;
			val.CardRemoveFinished -= action2;
		}
	}
}
