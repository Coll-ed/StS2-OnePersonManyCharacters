using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
///   1) 切人时：把不属于新操控者的界面收掉（未完成的选牌按"没选"结束），再把新操控者后端尚未领取的那一份弹出来；
///   2) 有人在"结算奖励"界面上按「继续」时：如果还有队员没领，先切过去，不退出房间。
///     全部领完之后才把退出请求放给原版（<c>RunManager.ProceedFromTerminalRewardsScreen</c>）。
/// 后端数据始终是 <c>RewardsSetSynchronizer</c> 的奖励栈，我们不自己记账。
/// </summary>
internal static class PartyRewardsFlow
{
	private static readonly FieldInfo RewardsSetField = AccessTools.Field(typeof(NRewardsScreen), "_rewardsSet");

	private static readonly FieldInfo CardCompletionField = AccessTools.Field(typeof(NCardRewardSelectionScreen), "_completionSource");

	private static readonly FieldInfo RewardStatesField = AccessTools.Field(typeof(RewardsSetSynchronizer), "_rewardStates");

	private static readonly Type? PlayerRewardStateType = typeof(RewardsSetSynchronizer).GetNestedType("PlayerRewardState", BindingFlags.NonPublic);

	private static readonly Type? RewardsSetStateType = typeof(RewardsSetSynchronizer).GetNestedType("RewardsSetState", BindingFlags.NonPublic);

	private static readonly FieldInfo? RewardsStackField = (PlayerRewardStateType != null) ? AccessTools.Field(PlayerRewardStateType, "rewardsStack") : null;

	private static readonly FieldInfo? StackSetField = (RewardsSetStateType != null) ? AccessTools.Field(RewardsSetStateType, "set") : null;

	internal static void Reset()
	{
		// 本类不保存跨房间状态；这个入口只为和其它流程保持一致的清理点
	}

	/// <summary>
	/// 切换了"我"是谁之后调用（<see cref="PartyController.SwitchTo"/> 内部）。
	/// 有别人的界面就收掉，有自己没领的就弹出来。
	/// </summary>
	internal static void OnLocalPlayerChanged(Player player)
	{
		if (!PartyController.Active)
		{
			return;
		}
		try
		{
			CancelForeignCardReward();
			NRewardsScreen? open = FindOpenRewardsScreen();
			RewardsSet? shown = (open != null) ? RewardsSetField?.GetValue(open) as RewardsSet : null;
			if (shown != null && shown.Player == player)
			{
				return;
			}
			if (open != null)
			{
				// 只收起界面，不完成它：这份奖励还留在后端栈上，切回这名角色时再弹出来
				NOverlayStack.Instance?.Remove(open);
			}
			if (ShowPendingFor(player))
			{
				return;
			}
			// 这位已经领完了。别拦着他看别人，但要说清楚剩下谁还没领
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
	/// 原版在"结算奖励"界面上按「继续」时会走这里。还有队员没领 → 切过去并拦下退出。
	/// 返回 true 表示"我们处理了，别退出房间"。
	/// </summary>
	internal static bool TryAdvanceToNextMember()
	{
		if (!PartyController.Active)
		{
			return false;
		}
		// 防重入（v0.23.5 就有）：本函数会在 "RewardCollectedFrom → IsComplete" 的链条里被调，
		// 而它自己又会 SwitchTo → OnLocalPlayerChanged → ShowPendingFor → HideAlreadyTaken → RewardCollectedFrom。
		if (_advancing)
		{
			return false;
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
			foreach (Player player in runState.Players)
			{
				if (player.NetId == me || player.Creature.IsDead)
				{
					continue;
				}
				if (PendingSetFor(player) == null)
				{
					continue;
				}
				PartyController.SwitchTo(player, false, true);
				if (LocalContext.NetId != player.NetId)
				{
					// 切不过去就别拦着退房，否则玩家会卡在一张已经点过「继续」的界面上
					ModLog.Warn($"Could not switch to member {player.NetId} for their rewards; letting the room exit proceed.", 1);
					return false;
				}
				ModLog.Info($"Rewards: member {player.NetId} still has unclaimed rewards — showing theirs before leaving the room.", 1);
				return true;
			}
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
		bool isTerminal = set.Room is CombatRoom;
		NRewardsScreen screen = NRewardsScreen.ShowScreen(set, isTerminal, player.RunState);
		HideAlreadyTaken(screen);
		ModLog.Info($"Rewards: showing rewards for member {player.NetId} ({set.Rewards.Count} entries, terminal={isTerminal}).", 1);
		return true;
	}

	// 同一份奖励可能被弹两次（切走再切回来）。原版按钮不知道自己已经领过，
	// 再点一次会重复领取 —— 所以弹出来以后先把"已经领走"的按钮按原版路径收掉。
	private static void HideAlreadyTaken(NRewardsScreen screen)
	{
		Node? container = screen.GetNodeOrNull<Node>("%RewardsContainer");
		if (container == null)
		{
			return;
		}
		foreach (NRewardButton button in ((IEnumerable)container.GetChildren()).OfType<NRewardButton>().ToList())
		{
			if (button.Reward != null && button.Reward.SuccessfullySelected)
			{
				screen.RewardCollectedFrom(button);
			}
		}
	}

	private static NRewardsScreen? FindOpenRewardsScreen()
	{
		NOverlayStack? stack = NOverlayStack.Instance;
		if (stack == null)
		{
			return null;
		}
		return ((IEnumerable)((Node)stack).GetChildren()).OfType<NRewardsScreen>().LastOrDefault();
	}

	/// <summary>
	/// 上一个操控者点了"卡牌奖励"还在选的时候被切走：把选牌按"取消"结束。
	/// 直接 QueueFree 掉界面的话，原版那段 await 会吃到 TaskCanceledException，
	/// 而给它一个 null 结果，原版会自己收起界面、把这张奖励原样留在奖励栏里，切回来还能再选。
	/// </summary>
	private static void CancelForeignCardReward()
	{
		NOverlayStack? stack = NOverlayStack.Instance;
		if (stack == null)
		{
			return;
		}
		foreach (NCardRewardSelectionScreen card in ((IEnumerable)((Node)stack).GetChildren()).OfType<NCardRewardSelectionScreen>().ToList())
		{
			if (CardCompletionField?.GetValue(card) is TaskCompletionSource<int?> source && !source.Task.IsCompleted)
			{
				source.SetResult(null);
				ModLog.Info("Rewards: cancelled the previous member's open card pick (the reward stays in their reward list).", 1);
			}
		}
	}

	/// <summary>
	/// 该玩家后端仍然挂着的那一份奖励（奖励栈顶）。没有就是 null。
	/// </summary>
	internal static RewardsSet? PendingSetFor(Player player)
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
				// 回滚到 v0.23.5：已全部领完、但原版还没来得及把它出栈的那份，不算"待领"。
				// 不排除它，切人时就会被反复当成"他还有奖励没领"，两边来回弹
				// （用户 05:30 日志里升幕时 P1↔P2 连跳四次就是这个）。
				return set.AllRewardsSuccessfullySelected ? null : set;
			}
		}
		return null;
	}
}
