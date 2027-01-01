using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 自动接手（**事件驱动，不轮询**）：当前操控者已经没有待做的决定 → 把操控权交给下一位还有决定的人。
//
// 依据（都不是自创时机，全部是游戏/框架公开的钩子）：
//   · 官方文档 RitsuLib「Lifecycle Events」（https://sts2-ritsulib.ritsukage.com/guide/lifecycle-events）
//     明确写："Use lifecycle events when a mod needs game timing but does not need to own a Harmony patch."
//     —— 时机要靠事件拿，不要靠每帧轮询。
//   · 各同步器自己的 C# 事件（0.114 反编译）：
//       RestSiteSynchronizer.AfterPlayerOptionChosen   (Action<RestSiteOption, bool, ulong>)
//       EventSynchronizer.PlayerVoteChanged            (Action<Player>)
//       TreasureRoomRelicSynchronizer.VotesChanged     (Action)
//     奖励/换幕没有公开事件，用它们自己的方法钩子（NRewardsScreen.RewardCollectedFrom /
//     ActChangeSynchronizer.SetLocalPlayerReady 的 postfix，见各自文件），也是"事件"不是轮询。
//
// 判定规则只有一条：**这个人还有没有未完成的决定**（事件未结束 / 火堆还有选项 / 奖励栈非空）。
// 有事的留下，没事的让位。
internal static class PartyAutoAdvance
{
	private static Action<RestSiteOption, bool, ulong>? _restHandler;

	private static Action<Player>? _voteHandler;

	private static Action? _treasureHandler;

	private static RestSiteSynchronizer? _rest;

	private static EventSynchronizer? _events;

	private static TreasureRoomRelicSynchronizer? _treasure;

	/// <summary>
	/// 挂到各同步器自己的事件上。**必须等 RunManager 把同步器建好以后再调**：
	/// <see cref="PartyController.SetRun"/> 在 <c>RunManager.Launch</c> 之后跑，正好；
	/// 而 <c>RunState.CreateForNewRun</c>（<see cref="PartyController.ArmForRun"/> 的位置）跑在
	/// <c>InitializeShared/InitializeRunLobby</c> 之前，那时三个同步器都还是 null ——
	/// v0.23.0 就是这样"挂空"的，日志写着 `Auto-advance hooked: rest=False, events=False, treasure=False`，
	/// 于是事件/火堆/宝箱一个都不会自动接手。
	/// </summary>
	internal static void Hook(RunManager? runManager = null)
	{
		Unhook();
		runManager ??= RunManager.Instance;
		if (runManager == null)
		{
			return;
		}
		try
		{
			_rest = runManager.RestSiteSynchronizer;
			_events = runManager.EventSynchronizer;
			_treasure = runManager.TreasureRoomRelicSynchronizer;
			if (_rest == null && _events == null && _treasure == null)
			{
				// 还没有任何同步器 = 这一局还没真正建立起来。别谎报"已挂上"，等 SetRun 再来一次。
				ModLog.Info("Auto-advance: the run's synchronizers do not exist yet — will hook again once the run is launched.", 1);
				return;
			}
			if (_rest != null)
			{
				_restHandler = delegate { Evaluate("rest-site option chosen"); };
				_rest.AfterPlayerOptionChosen += _restHandler;
			}
			if (_events != null)
			{
				_voteHandler = delegate { Evaluate("event vote changed"); };
				_events.PlayerVoteChanged += _voteHandler;
			}
			if (_treasure != null)
			{
				_treasureHandler = delegate { Evaluate("treasure vote changed"); };
				_treasure.VotesChanged += _treasureHandler;
			}
			ModLog.Info($"Auto-advance hooked: rest={_rest != null}, events={_events != null}, treasure={_treasure != null}.", 1);
		}
		catch (Exception ex)
		{
			ModLog.Warn("Auto-advance hook failed: " + ex.Message, 1);
		}
	}

	internal static void Unhook()
	{
		try
		{
			if (_rest != null && _restHandler != null)
			{
				_rest.AfterPlayerOptionChosen -= _restHandler;
			}
			if (_events != null && _voteHandler != null)
			{
				_events.PlayerVoteChanged -= _voteHandler;
			}
			if (_treasure != null && _treasureHandler != null)
			{
				_treasure.VotesChanged -= _treasureHandler;
			}
		}
		catch
		{
		}
		_rest = null;
		_events = null;
		_treasure = null;
		_restHandler = null;
		_voteHandler = null;
		_treasureHandler = null;
	}

	/// <summary>
	/// 由"某人刚做完一个决定"的时机调用（同步器事件 / 原版方法钩子）。
	/// 战斗里不做（战斗由结束回合事件驱动，见 <see cref="PartyController.OnPlayerEndedTurn"/>）。
	/// </summary>
	internal static void Evaluate(string reason)
	{
		if (!PartyController.Active)
		{
			return;
		}
		if (CombatManager.Instance.IsInProgress)
		{
			return;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null)
		{
			return;
		}
		try
		{
			Player current = PartyController.CurrentPlayer;
			if (HasPendingDecision(runState, current))
			{
				return;
			}
			Player? next = FirstWithPendingDecision(runState, current);
			if (next == null)
			{
				return;
			}
			ModLog.Info($"Auto-advance ({reason}): member {current.NetId} is done here — handing control to member {next.NetId}.", 1);
			PartyController.SwitchTo(next, refreshCombatUi: false, showMessage: true);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Auto-advance ({reason}) failed: {ex.Message}", 1);
		}
	}

	private static bool HasPendingDecision(RunState runState, Player player)
	{
		AbstractRoom? room = runState.CurrentRoom;
		if (room is EventRoom)
		{
			EventSynchronizer? events = RunManager.Instance?.EventSynchronizer;
			if (events == null)
			{
				return true;
			}
			// 共享事件是投票：投过就算做完；各自的事件看这一份是否已经结束
			if (events.GetPlayerVote(player).HasValue)
			{
				return false;
			}
			return !events.GetEventForPlayer(player).IsFinished;
		}
		if (room is RestSiteRoom)
		{
			RestSiteSynchronizer? rest = RunManager.Instance?.RestSiteSynchronizer;
			return rest != null && SequentialRestSiteChoicePatch.HasChoice(rest, player);
		}
		return PartyRewardsFlow.PendingSetFor(player) != null;
	}

	private static Player? FirstWithPendingDecision(RunState runState, Player current)
	{
		List<Player> players = new List<Player>(runState.Players);
		int start = players.IndexOf(current);
		for (int i = 1; i <= players.Count; i++)
		{
			Player candidate = players[(start + i) % players.Count];
			if (candidate.NetId != current.NetId && !candidate.Creature.IsDead && HasPendingDecision(runState, candidate))
			{
				return candidate;
			}
		}
		return null;
	}

	/// <summary>
	/// 离开当前房间之前的闸门（<see cref="RunManager.Proceed"/>）：只要还有**别的**队员
	/// 没做完这里的决定，就不放行 —— 先把操控权交给他，让他自己做完，再由他决定走不走。
	///
	/// 为什么需要它：原版联机里"谁没做完"是靠**地图投票**卡住的
	/// （<c>MapSelectionSynchronizer.PlayerVotedForMapCoord</c> 要 <c>_votes.All(...)</c> 才移动），
	/// 而本模组按用户要求让地图节点不等待票数（<c>LeaderOnlyMapSelectionPatch</c> 把当前操控者的票复刻给其他人）。
	/// 少掉那道闸以后，"P1 选完赐福 → 点继续 → 开地图 → 进下个房间"会把 P2 的整段流程一起带过去。
	/// 所以把同一条语义补在更该在的位置：**离开房间之前**。
	///
	/// 返回 true = 放行；false = 已经拦下，并且控制权已经交给那位还没做完的队员。
	/// 绝不拦当前操控者自己（他点「继续」就是他的决定），切不过去也放行 —— 不然会把人锁死在房间里。
	/// </summary>
	internal static bool AllowRoomExit(string source)
	{
		if (!PartyController.Active)
		{
			return true;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null)
		{
			return true;
		}
		try
		{
			ulong me = LocalContext.NetId.GetValueOrDefault();
			foreach (Player player in runState.Players)
			{
				if (player.NetId == me || player.Creature.IsDead)
				{
					continue;
				}
				if (!HasUnmadeRoomDecision(runState, player))
				{
					continue;
				}
				ModLog.Info($"Room exit held ({source}): member {player.NetId} has not finished here yet — handing control over before leaving.", 1);
				PartyController.SwitchTo(player, refreshCombatUi: false, showMessage: true);
				if (LocalContext.NetId != player.NetId)
				{
					ModLog.Warn($"Room exit held ({source}) but the switch to member {player.NetId} failed; letting the exit through.", 1);
					return true;
				}
				return false;
			}
			return true;
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Room exit gate ({source}) failed: {ex.Message}", 1);
			return true;
		}
	}

	/// <summary>
	/// 这位队员在这间房里还有没有"明确没做完"的决定。只认事件：
	/// 火堆原版允许"跳过剩余选项"（<c>RestSiteSynchronizer.BeforeLocalRestSiteExited</c> 会清掉），
	/// 奖励有自己的界面闸门（<see cref="PartyRewardsFlow.TryAdvanceToNextMember"/>），
	/// 都在各自该在的位置处理，这里不重复 —— 否则会把"我就想跳过"的人关在房间里。
	/// </summary>
	private static bool HasUnmadeRoomDecision(RunState runState, Player player)
	{
		if (runState.CurrentRoom is not EventRoom)
		{
			return false;
		}
		EventSynchronizer? events = RunManager.Instance?.EventSynchronizer;
		return events != null && !events.GetEventForPlayer(player).IsFinished;
	}
}
