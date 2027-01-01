using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
/// 奖励界面是"每个玩家各一份"的：原版靠 <c>LocalContext.IsMe(Player)</c> 决定弹给谁
/// （<c>RewardsSet.Offer</c> / <c>CardReward.OnSelect</c> 都是这样）。
/// 一个人控 N 个角色时，切人以后界面还挂在被切走的那位身上 ——
/// 于是"切到 P2 还停在 P1 的奖励界面、替 P1 选奖励"。
///
/// 这里只做两件事，全部复用原版节点与原版数据：
///   1) 切人时：把不属于新操控者的界面收掉（未完成的选牌按"没选"结束），再把新操控者尚未确认的那一份弹出来；
///   2) 有人在"结算奖励"界面上按「继续」时：如果还有队员没按过「继续」，先切过去，不退出房间。
///      **全员都按过**才把退出请求放给原版（<c>RunManager.ProceedFromTerminalRewardsScreen</c>）。
/// 后端数据始终是 <c>RewardsSetSynchronizer</c> 的奖励栈，我们不自己记账。
///
/// 2026-12-02 修的两个洞（用户「2 个人击败敌人、双双跳过拿取卡牌」那一局）：
///
///   A) **"他还欠一次继续"不能拿 <c>RewardsSet.AllRewardsSuccessfullySelected</c> 来推。**
///      玩家在卡牌界面点「跳过」时 <c>CardReward.OnSelect</c> 返回 false，
///      原版不会把这张 reward 标记成 <c>SuccessfullySelected</c>（<c>Reward.SelectUnsynchronized</c> 只在成功领取时置位），
///      于是那份 set 永远 <c>AllRewardsSuccessfullySelected == false</c> —— 两个人各跳过一张牌，
///      就会互相认为"对方还有奖励没领"，按一次「继续」来回切一次，永远退不了房。
///      现在改成显式记账：**谁的界面按过「继续」就记谁**（<see cref="MarkConfirmed"/>），
///      与"领没领到东西"彻底解耦。原版自己判定 set 完成的权威仍是 synchronizer 的 completedRewards 表。
///
///   B) **退房只会结算"当前本地玩家"那一份 set**（<c>RewardsSetSynchronizer.BeforeLeavingRoom</c> 里
///      <c>GetRewardStateForPlayer(LocalPlayer)</c>）。一个人控多人时，LocalContext 在切人后会变，
///      其他队员的 set 就一直挂在栈上：<c>RewardsSet.Offer</c> 的 await 永不完成（卡住），
///      而切人时又会被 <see cref="ShowPendingFor"/> 当成"待领"弹出来 ——
///      用户看到的"奖励没在原房间结束、跑到新房间结算"就是它。
///      现在退房前把**所有队员**的残留 set 一并按原版 skip 语义结算掉（<see cref="CloseSets"/>）。
/// </summary>
internal static class PartyRewardsFlow
{
	private static readonly FieldInfo RewardsSetField = AccessTools.Field(typeof(NRewardsScreen), "_rewardsSet");

	private static readonly FieldInfo RewardStatesField = AccessTools.Field(typeof(RewardsSetSynchronizer), "_rewardStates");

	private static readonly Type? PlayerRewardStateType = typeof(RewardsSetSynchronizer).GetNestedType("PlayerRewardState", BindingFlags.NonPublic);

	private static readonly Type? RewardsSetStateType = typeof(RewardsSetSynchronizer).GetNestedType("RewardsSetState", BindingFlags.NonPublic);

	private static readonly FieldInfo? RewardsStackField = (PlayerRewardStateType != null) ? AccessTools.Field(PlayerRewardStateType, "rewardsStack") : null;

	private static readonly FieldInfo? StackSetField = (RewardsSetStateType != null) ? AccessTools.Field(RewardsSetStateType, "set") : null;

	// private RewardsSetState SkipRewardsSetOnStackTopForPlayer(Player player)
	// 退房/清理时用它把某位队员栈顶的 set 按原版语义结算掉（会走 SkipRewardsSet → CompleteRewardsSet，
	// 释放 completionSource，所以不会留下"永远等不到完成的 await"）。
	private static readonly MethodInfo? SkipTopMethod = AccessTools.Method(
		typeof(RewardsSetSynchronizer),
		"SkipRewardsSetOnStackTopForPlayer",
		new[] { typeof(Player) });

	/// <summary>
	/// 已经按过「继续」（或「跳过」整份奖励）的 set。按引用记账，随 set 一起被 GC。
	/// 这是"他还欠不欠一次继续"的唯一判据 —— 不看奖励领没领到。
	/// </summary>
	private static ConditionalWeakTable<RewardsSet, object> ConfirmedSets = new ConditionalWeakTable<RewardsSet, object>();

	private static readonly object ConfirmedMarker = new object();
    private static readonly Dictionary<RewardsSet, NRewardsScreen> Suspended = new();
    private static NRewardsScreen? _suspending;
    private static readonly object SelectionGate = new();
    private static int _rewardSelections;
    private static int _selectionEpoch;
    private static readonly MethodInfo? BeforeRoomExitMethod = AccessTools.Method(typeof(NRewardsScreen), "BeforeRoomExit");

    internal static bool CanSwitchTo(Player player)
    {
        if (!PartyController.Active || LocalContext.NetId == player.NetId) return true;
        var open = FindOpenRewardsScreen();
        var stack = NOverlayStack.Instance;
        // Do not cancel an in-flight selection or move its player context underneath another mod.
        if (Volatile.Read(ref _rewardSelections) > 0 ||
            (open != null && (stack?.Peek() != open || BeforeRoomExitMethod == null ||
                RewardsSetField?.GetValue(open) is not RewardsSet)))
        {
            PartyController.ShowPartyNotice("请先完成当前奖励选择 / Finish the current reward selection");
            return false;
        }
        return true;
    }

    internal static int BeginRewardSelection()
    {
        if (!PartyController.Active) return -1;
        lock (SelectionGate)
        {
            _rewardSelections++;
            return _selectionEpoch;
        }
    }

    internal static async Task AwaitRewardSelection(Task task, int epoch)
    {
        try { await task; }
        finally
        {
            lock (SelectionGate)
                if (epoch == _selectionEpoch && _rewardSelections > 0) _rewardSelections--;
        }
    }

    internal static async Task<bool> AwaitRewardSelection(Task<bool> task, int epoch)
    {
        try { return await task; }
        finally
        {
            lock (SelectionGate)
                if (epoch == _selectionEpoch && _rewardSelections > 0) _rewardSelections--;
        }
    }

    private static void FreeSuspended(bool all)
    {
        foreach (var pair in Suspended.ToArray())
        {
            if (!all && !IsConfirmed(pair.Key)) continue;
            Suspended.Remove(pair.Key);
            if (GodotObject.IsInstanceValid(pair.Value) && !pair.Value.IsQueuedForDeletion())
                pair.Value.QueueFree();
        }
    }

    private static bool Suspend(NOverlayStack stack, NRewardsScreen screen, RewardsSet set)
    {
        if (BeforeRoomExitMethod == null || stack.Peek() != screen ||
            !GodotObject.IsInstanceValid(screen) || screen.IsQueuedForDeletion()) return false;
        _suspending = screen;
        try
        {
            // Native Remove still manages backstop, focus and overlay stack notifications.
            // The scoped close hook only suppresses QueueFree for this exact screen.
            stack.Remove(screen);
            if (screen.IsQueuedForDeletion()) return false;
            if (ReferenceEquals(screen.GetParent(), stack)) stack.RemoveChild(screen);
            Suspended[set] = screen;
            return true;
        }
        finally { _suspending = null; }
    }

    internal static bool TrySuspendNativeClose(NRewardsScreen screen)
    {
        if (!ReferenceEquals(screen, _suspending) || BeforeRoomExitMethod == null) return false;
        // Match native close's event unsubscription. On re-push AfterOverlayOpened subscribes again.
        if (RunManager.Instance?.RewardsSetSynchronizer is { } sync)
        {
            var callback = (Action)BeforeRoomExitMethod.CreateDelegate(typeof(Action), screen);
            sync.RewardsSkippedDuringRoomExit -= callback;
        }
        return true;
    }

    internal static List<Reward> GetDisplayRewards(IEnumerable<Reward> rewards) =>
        PartyController.Active ? rewards.Where(r => !r.SuccessfullySelected).ToList() : rewards.ToList();

    internal static bool AllowRoomExit()
    {
        if (!PartyController.Active || PartyController.RunState is not { } run) return true;
        var current = run.GetPlayer(LocalContext.NetId.GetValueOrDefault());
        var next = run.Players.FirstOrDefault(p => !p.Creature.IsDead && PendingSetFor(p) != null);
        if (next == null) return true;
        if (next == current)
        {
            if (FindOpenRewardsScreen() == null) ShowPendingFor(next);
        }
        else PartyController.SwitchTo(next, false, true);
        return false;
    }

    internal static void ConfirmFor(Player player)
    {
        var shown = FindOpenRewardsScreen();
        if (shown != null && RewardsSetField?.GetValue(shown) is RewardsSet set && set.Player == player)
            MarkConfirmed(set);
        // Never mark an unshown set confirmed merely because it exists in the backend.
    }

	internal static void Reset()
	{
		FreeSuspended(true);
        lock (SelectionGate) { _selectionEpoch++; _rewardSelections = 0; }
        ConfirmedSets = new ConditionalWeakTable<RewardsSet, object>();
		_advancing = false;
	}

	/// <summary>
	/// 切换了"我"是谁之后调用（<see cref="PartyController.SwitchTo"/> 内部）。
	/// 有别人的界面就收掉，有自己没确认的就弹出来。
	/// </summary>
	internal static void OnLocalPlayerChanged(Player player)
	{
		if (!PartyController.Active)
		{
			return;
		}
		try
		{
			// Ongoing reward selections are guarded before changing player context.
			NRewardsScreen? open = FindOpenRewardsScreen();
			RewardsSet? shown = (open != null) ? RewardsSetField?.GetValue(open) as RewardsSet : null;
			if (shown != null && shown.Player == player)
			{
				return;
			}
            if (open != null && NOverlayStack.Instance is { } stack)
            {
                if (shown != null && !IsConfirmed(shown) && BelongsToCurrentRoom(shown))
                {
                    if (!Suspend(stack, open, shown))
                        throw new InvalidOperationException("Cannot suspend active reward screen safely.");
                }
                else stack.Remove(open);
            }
			if (ShowPendingFor(player))
			{
				return;
			}
			// 这位已经按过「继续」了。别拦着他看别人，但要说清楚剩下谁还没按
			RunState? runState = PartyController.RunState;
			Player? pending = runState?.Players.FirstOrDefault((Player p) => p.NetId != player.NetId && !p.Creature.IsDead && PendingSetFor(p) != null);
			if (pending != null && runState != null)
			{
				PartyController.ShowPartyNotice($"P{runState.Players.ToList().IndexOf(pending) + 1} 还有奖励没领 / rewards left");
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not move the reward screen over to the new member: {ex.Message}", 1);
		}
	}

	/// <summary>
	/// 原版在"结算奖励"界面上按「继续」时会走这里。还有队员没按过「继续」→ 切过去并拦下退出。
	/// 返回 true 表示"我们处理了，别退出房间"。
	/// </summary>
	internal static bool TryAdvanceToNextMember(string reason = "proceed")
	{
		if (!PartyController.Active)
		{
			return false;
		}
		// 防重入（v0.23.5 就有）：本函数会在 "RewardCollectedFrom → IsComplete" 的链条里被调，
		// 而它自己又会 SwitchTo → OnLocalPlayerChanged → ShowPendingFor → HideAlreadyTaken → RewardCollectedFrom。
		if (_advancing)
		{
			return true;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null)
		{
			return false;
		}
		_advancing = true;
		try
		{
			ulong me = LocalContext.NetId.GetValueOrDefault();
			// 按「继续」就是"我这份处理完了"的唯一权威信号 —— 先记账，再找别人。
			Player? mePlayer = runState.GetPlayer(me);
			if (mePlayer != null)
			{
				ConfirmFor(mePlayer);
                if (PendingSetFor(mePlayer) != null)
                {
                    if (FindOpenRewardsScreen() == null) ShowPendingFor(mePlayer);
                    return true;
                }
            }
			foreach (Player player in runState.Players)
			{
				if (player.NetId == me || player.Creature.IsDead)
				{
					continue;
				}
				if (PendingSetFor(player) == null)
				{
					// 要么没有奖励，要么他已经按过「继续」了。
					// **这里不能再拿"奖励领没领到"来判断**：跳过卡牌的人永远不算领到（见类注释 A）。
					continue;
				}
				PartyController.SwitchTo(player, false, true);
				if (LocalContext.NetId != player.NetId)
				{
					// 切不过去就别拦着退房，否则玩家会卡在一张已经点过「继续」的界面上
					ModLog.Warn($"Could not switch to member {player.NetId}; keeping rewards pending.", 1);
					return true;
				}
				ModLog.Info($"Rewards ({reason}): member {player.NetId} has not confirmed their rewards yet — showing theirs before leaving the room.", 1);
				return true;
			}
			// 全员都按过「继续」了：把还留在栈上的那些 set 一起结算掉。
			// 原版只在退房时结算 local 那一份，剩下的会挂到下一个房间（见类注释 B）。
			CloseSets("everyone confirmed", includeUnconfirmed: false);
			return false;
		}
		finally
		{
			_advancing = false;
		}
	}

	private static bool _advancing;

	/// <summary>
	/// 把某个玩家"后端还有、界面上没弹出来"的那一份奖励弹出来。没有就返回 false。
	/// </summary>
	internal static bool ShowPendingFor(Player player)
	{
		RewardsSet? set = PendingSetFor(player);
		if (set == null)
		{
			return false;
		}
		if (!BelongsToCurrentRoom(set))
		{
			// 防御：上一间房的 set 不该在新房间里结算（清不掉时至少别弹出来）
			ModLog.Warn($"Rewards: member {player.NetId}'s pending set belongs to a room we already left — not showing it.", 1);
			return false;
		}
		bool isTerminal = set.Room is CombatRoom;
		if (Suspended.TryGetValue(set, out var existing))
        {
            if (!GodotObject.IsInstanceValid(existing) || existing.IsQueuedForDeletion())
                throw new InvalidOperationException("A suspended reward screen was unexpectedly disposed.");
            NOverlayStack.Instance.Push(existing);
            Suspended.Remove(set);
        }
        else NRewardsScreen.ShowScreen(set, isTerminal, player.RunState);
		ModLog.Info($"Rewards: showing rewards for member {player.NetId} ({set.Rewards.Count} entries, terminal={isTerminal}).", 1);
		return true;
	}

	private static NRewardsScreen? FindOpenRewardsScreen()
	{
		NOverlayStack? stack = NOverlayStack.Instance;
		if (stack == null)
		{
			return null;
		}
		return ((IEnumerable)((Node)stack).GetChildren()).OfType<NRewardsScreen>().LastOrDefault(s => GodotObject.IsInstanceValid(s) && !s.IsQueuedForDeletion());
	}

	/// <summary>
	/// 该玩家后端仍然挂着、而且他还没按过「继续」的那一份奖励。没有就是 null。
	/// </summary>
	internal static RewardsSet? PendingSetFor(Player player)
	{
        // The backend can complete a set before the terminal screen has been explicitly confirmed.
        var displayed = FindOpenRewardsScreen();
        if (displayed != null && RewardsSetField?.GetValue(displayed) is RewardsSet current &&
            current.Player == player && !IsConfirmed(current) && BelongsToCurrentRoom(current)) return current;
        RewardsSet? set = StackedSetFor(player);
        if (set != null && !IsConfirmed(set) && BelongsToCurrentRoom(set)) return set;
        foreach (var suspended in Suspended.Keys)
            if (suspended.Player == player && !IsConfirmed(suspended) && BelongsToCurrentRoom(suspended)) return suspended;
        return null;
	}

	/// <summary>
	/// 该玩家奖励栈的栈顶（= 原版还没结算的那一份）。没有就是 null。
	/// 不用 <c>AllRewardsSuccessfullySelected</c> 判断：跳过卡牌的人永远不算"成功领取"，
	/// 那份 set 明明已经处理完却会被永久当成未完成（见类注释 A）。
	/// </summary>
	internal static RewardsSet? StackedSetFor(Player player)
	{
		RewardsSetSynchronizer? sync = RunManager.Instance?.RewardsSetSynchronizer;
		if (sync == null || RewardStatesField == null || RewardsStackField == null || StackSetField == null)
		{
			return null;
		}
		if (RewardStatesField.GetValue(sync) is not IList states)
		{
			return null;
		}
		foreach (object state in states)
		{
			if (state == null || RewardsStackField.GetValue(state) is not IList stack || stack.Count == 0)
			{
				continue;
			}
			object top = stack[stack.Count - 1];
			if (StackSetField.GetValue(top) is RewardsSet set && set.Player == player)
			{
				return set;
			}
		}
		return null;
	}

	/// <summary>
	/// 这份 set 的主人已经按过「继续」（或整份跳过）。之后不再把它当成"待领"。
	/// </summary>
	private static bool IsConfirmed(RewardsSet? set)
	{
		return set != null && ConfirmedSets.TryGetValue(set, out _);
	}

	internal static void MarkConfirmed(RewardsSet? set)
	{
		if (set == null)
		{
			return;
		}
		try
		{
			ConfirmedSets.AddOrUpdate(set, ConfirmedMarker);
		}
		catch
		{
		}
	}

	/// <summary>
	/// 结算"已经按过继续"却还挂在奖励栈上的 set（<paramref name="includeUnconfirmed"/> = true 时连没确认的一起结算，
	/// 用于真正离开房间的时候 —— 原版语义就是"离开房间丢弃剩余奖励"）。
	///
	/// 为什么要自己结算：<c>RewardsSetSynchronizer.BeforeLeavingRoom</c> 只处理 <c>LocalPlayer</c> 那一份，
	/// 而本模组的 LocalContext 会被切来切去，其他队员的 set 就永远留在栈上（类注释 B）。
	/// 调用的是原版自己的 <c>SkipRewardsSetOnStackTopForPlayer</c>，走同一条 Skip → Complete 路径，
	/// <c>RewardsSet.Offer</c> 的 await 因此能正常完成。
	/// </summary>
	internal static int CloseSets(string reason, bool includeUnconfirmed, bool skipCurrentPlayer = false)
	{
		if (!PartyController.Active)
		{
			return 0;
		}
		RunState? runState = PartyController.RunState;
		RewardsSetSynchronizer? sync = RunManager.Instance?.RewardsSetSynchronizer;
		if (runState == null || sync == null || SkipTopMethod == null)
		{
			return 0;
		}
		int closed = 0;
		ulong current = LocalContext.NetId.GetValueOrDefault();
		foreach (Player player in runState.Players)
		{
			// 退房时把当前本地玩家留给原版 BeforeLeavingRoom 自己处理：它会发
			// RewardSetSkippedMessage 并触发 RewardsSkippedDuringRoomExit（奖励界面靠它清按钮）。
			// 我们只补上"原版不会管"的其他队员。
			if (skipCurrentPlayer && player.NetId == current)
			{
				continue;
			}
			// 栈最多几层（遗物/事件会叠），给个上限防止反射失败时死循环
			for (int guard = 0; guard < 8; guard++)
			{
				RewardsSet? set = StackedSetFor(player);
				if (set == null)
				{
					break;
				}
				if (!includeUnconfirmed && !IsConfirmed(set))
				{
					break;
				}
				try
				{
					SkipTopMethod.Invoke(sync, new object[1] { player });
					closed++;
				}
				catch (Exception ex)
				{
					ModLog.Warn($"Rewards: could not settle member {player.NetId}'s reward set: {ex.Message}", 1);
					break;
				}
			}
		}
		if (closed > 0)
		{
			ModLog.Info($"Rewards: settled {closed} left-over reward set(s) ({reason}).", 1);
		}
		FreeSuspended(includeUnconfirmed);
		return closed;
	}

	/// <summary>
	/// 这份 set 是不是当前房间发的。跨房间弹旧界面会让玩家在新房间里结算上一场战斗的奖励。
	/// <c>Room == null</c>（事件/遗物给的额外奖励）不拦。
	/// </summary>
	private static bool BelongsToCurrentRoom(RewardsSet set)
	{
		AbstractRoom? room = PartyController.RunState?.CurrentRoom;
		if (set.Room == null || room == null)
		{
			return true;
		}
		return ReferenceEquals(set.Room, room);
	}
}


[HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen.AfterOverlayClosed))]
internal static class PartyRewardScreenSuspendPatch
{
    private static bool Prefix(NRewardsScreen __instance) => !PartyRewardsFlow.TrySuspendNativeClose(__instance);
}

[HarmonyPatch(typeof(NRewardButton), "GetReward")]
internal static class PartyRewardSelectionLifetimePatch
{
    private static void Prefix(out int __state) => __state = PartyRewardsFlow.BeginRewardSelection();
    private static void Postfix(int __state, ref Task __result)
    {
        if (__state >= 0) __result = PartyRewardsFlow.AwaitRewardSelection(__result, __state);
    }
}

[HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen._Ready))]
internal static class PartyRewardDisplayFilterPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Enumerable) &&
                method.Name == nameof(Enumerable.ToList) && method.IsGenericMethod &&
                method.GetGenericArguments().SequenceEqual(new[] { typeof(Reward) }))
            {
                yield return new CodeInstruction(OpCodes.Call,
                    AccessTools.Method(typeof(PartyRewardsFlow), nameof(PartyRewardsFlow.GetDisplayRewards)))
                    .MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
            }
            else yield return instruction;
        }
    }
}


[HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SelectLocalReward))]
internal static class PartyRewardBackendSelectionLifetimePatch
{
    private static void Prefix(RewardsSetSynchronizer __instance, out int __state)
    {
        __state = PartyController.Active && ReferenceEquals(__instance, RunManager.Instance.RewardsSetSynchronizer)
            ? PartyRewardsFlow.BeginRewardSelection() : -1;
    }
    private static void Postfix(int __state, ref Task<bool> __result)
    {
        if (__state >= 0) __result = PartyRewardsFlow.AwaitRewardSelection(__result, __state);
    }
}
