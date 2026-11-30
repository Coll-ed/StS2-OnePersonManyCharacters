using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 宝箱：完全走原版流程，只把"谁在挑"这一件事按人轮换。
//
// 原版（0.114 反编译 TreasureRoomRelicSynchronizer）的流程是：
//   BeginRelicPicking()  → 生成 _currentRelics（每人一件）+ 清空 _votes
//                        → VoteForDummyPlayers()（只在 IsSingleplayerOrFakeMultiplayer 时，给"非本机"的假玩家随机投票）
//   PickRelicLocally(i)  → 入队 PickRelicAction(LocalPlayer, i, _currentRound)
//   OnPicked(p, i, r)    → 记这一票；_votes 全部 voteReceived 时 → AwardRelics() → _currentRound++ → 到 _rounds 就 EndRelicVoting()
//   AwardRelics()        → 按票分配：唯一投票者直接拿；多人投同一件 → 原版"抢遗物"小游戏；没人投的 → 安慰奖
//
// 旧实现（自己维护轮次、自己调 OnPicked、自己改 _localPlayerId）绕开了这套生命周期：
// 一旦某个回合没走到 AwardRelics，_currentRelics 就不会被 EndRelicVoting 清空，
// 下一间宝箱的 BeginRelicPicking 直接抛 "Attempted to start new relic picking session…"。
//
// 现在只做两件事，其它全交原版：
//   1) 屏蔽 VoteForDummyPlayers —— 我们的队员不是"假玩家"，他们要自己挑；
//   2) 某人投完票（但还没集齐）→ 把"本机是谁"换成下一位还没投票的队员，并把操控权交给他。
// 所以始终是原版的一轮投票：集的齐 → AwardRelics → EndRelicVoting，session 必然被清掉。
internal static class LocalPartyTreasureCoordinator
{
	private static int _patchesInstalled;

	private static readonly FieldInfo LocalPlayerIdField = AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "_localPlayerId");

	private static readonly FieldInfo VotesField = AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "_votes");

	private static readonly FieldInfo VotesChangedField = AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "VotesChanged");

	private static readonly FieldInfo CurrentRelicsField = AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "_currentRelics");

	// 原版在一次投票"飞行中"用的本地预判票：
	//   PickRelicLocally(i) → _predictedVote = {i, received}
	//   GetPlayerVote(player) → player == LocalPlayer && _predictedVote != null ? _predictedVote : _votes[slot]
	// 也就是说**谁被当成 LocalPlayer，谁的图标就显示这张预判票**。
	// 用户实测（04:53 截图）：队长选完遗物后，遗物右下角出现**所有**队员的图标 ——
	// 因为我们紧接着把 LocalPlayer 换成下一位队员，预判票就跟着挂到他头上；
	// 等他自己选时预判票被覆盖，图标才"走回"自己那一件。交接时必须先把它清掉（真票已由 OnPicked 记下）。
	private static readonly FieldInfo PredictedVoteField = AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "_predictedVote");

	private static readonly MethodInfo EndVotingMethod = AccessTools.Method(typeof(TreasureRoomRelicSynchronizer), "EndRelicVoting", (Type[])null, (Type[])null);

	internal static bool InProgress => false;

	internal static void InstallPatches()
	{
		if (Interlocked.CompareExchange(ref _patchesInstalled, 1, 0) != 0)
		{
			return;
		}
		try
		{
			Harmony val = new Harmony("OnePersonManyCharacters.TreasureRuntime");
			val.Patch((MethodBase)AccessTools.Method(typeof(TreasureRoomRelicSynchronizer), "BeginRelicPicking", (Type[])null, (Type[])null), new HarmonyMethod(AccessTools.Method(typeof(BeginLocalPartyTreasurePatch), "Prefix", (Type[])null, (Type[])null)), new HarmonyMethod(AccessTools.Method(typeof(BeginLocalPartyTreasurePatch), "Postfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null);
			// 我们的队员不是假玩家：别让原版替他们随机投票（否则轮不到本人挑，session 也会立刻结算）
			val.Patch((MethodBase)AccessTools.Method(typeof(TreasureRoomRelicSynchronizer), "VoteForDummyPlayers", (Type[])null, (Type[])null), new HarmonyMethod(AccessTools.Method(typeof(SkipDummyTreasureVotesPatch), "Prefix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
			// 一个人投完 → 轮到下一位还没投的
			val.Patch((MethodBase)AccessTools.Method(typeof(TreasureRoomRelicSynchronizer), "OnPicked", (Type[])null, (Type[])null), (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(HandOverTreasureVotePatch), "Postfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null);
			val.Patch((MethodBase)AccessTools.Method(typeof(TreasureRoomRelicSynchronizer), "OnRoomExited", (Type[])null, (Type[])null), (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(ExitLocalPartyTreasurePatch), "Postfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null);
			val.Patch((MethodBase)AccessTools.Method(typeof(TreasureRoomRelicSynchronizer), "CompleteWithNoRelics", (Type[])null, (Type[])null), (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(EmptyLocalPartyTreasurePatch), "Postfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null);
			ModLog.Info("Installed delayed local-party treasure patches (vanilla relic-picking round, per-member hand-over).", 1);
		}
		catch
		{
			Volatile.Write(ref _patchesInstalled, 0);
			throw;
		}
	}

	internal static void Prepare(TreasureRoomRelicSynchronizer synchronizer)
	{
		if (!PartyController.Active)
		{
			return;
		}
		try
		{
			// 原版 LocalPlayer 就是"正在挑遗物的人"：进宝箱时让它指向当前操控者。
			Player current = PartyController.CurrentPlayer;
			LocalPlayerIdField?.SetValue(synchronizer, current.NetId);
			ClearPredictedVote(synchronizer, "entering the treasure");
		}
		catch (Exception ex)
		{
			ModLog.Warn("Treasure: could not point the synchronizer at the current member: " + ex.Message, 1);
		}
	}

	internal static void Begin(TreasureRoomRelicSynchronizer synchronizer)
	{
		if (!PartyController.Active)
		{
			return;
		}
		// 让界面按"当前操控者"重画一次投票状态
		RaiseVotesChanged(synchronizer);
	}

	/// <summary>
	/// 某个人投完票（但还没集齐）之后调用：把本机换成下一位还没投票、还活着的队员。
	/// 全部投完时原版已经自己走 AwardRelics + EndRelicVoting，这里什么都不做。
	/// </summary>
	internal static void AfterPicked(TreasureRoomRelicSynchronizer synchronizer)
	{
		if (!PartyController.Active)
		{
			return;
		}
		if (CurrentRelicsField?.GetValue(synchronizer) == null)
		{
			return; // 原版这一轮已经结算完（EndRelicVoting 走过了）
		}
		try
		{
			RunState? runState = PartyController.RunState;
			if (runState == null || VotesField?.GetValue(synchronizer) is not IList votes)
			{
				return;
			}
			Player? next = null;
			for (int i = 0; i < runState.Players.Count && i < votes.Count; i++)
			{
				Player player = runState.Players[i];
				if (player.Creature.IsDead || player.NetId == LocalContext.NetId.GetValueOrDefault())
				{
					continue;
				}
				TreasureRoomRelicSynchronizer.PlayerVote? vote = votes[i] as TreasureRoomRelicSynchronizer.PlayerVote;
				if (vote != null && !vote.voteReceived)
				{
					next = player;
					break;
				}
			}
			if (next == null)
			{
				return;
			}
			// 交接之前先清掉上一位的预判票：不清的话它会跟着"本机是谁"挂到下一个队员头上，
			// 界面上表现为"这件遗物上出现了所有队员的图标"。
			ClearPredictedVote(synchronizer, $"handing over to member {next.NetId}");
			LocalPlayerIdField?.SetValue(synchronizer, next.NetId);
			ModLog.Info($"Treasure: handing the relic pick over to member {next.NetId}.", 1);
			PartyController.SwitchTo(next, false, true);
			RaiseVotesChanged(synchronizer);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Treasure: could not hand the relic pick over: {ex.Message}", 1);
		}
	}

	/// <summary>
	/// 清掉原版那张"本地预判票"（<c>_predictedVote</c>）。真正的票已经由 <c>OnPicked</c> 记进 <c>_votes</c>，
	/// 预判票只在"本地点击 → 动作回包"这段空隙里有意义；跨人交接时留着就会冒充下一位队员的票。
	/// </summary>
	private static void ClearPredictedVote(TreasureRoomRelicSynchronizer synchronizer, string reason)
	{
		try
		{
			if (PredictedVoteField == null || PredictedVoteField.GetValue(synchronizer) == null)
			{
				return;
			}
			PredictedVoteField.SetValue(synchronizer, null);
			ModLog.Info($"Treasure: cleared the previous member's in-flight vote before {reason}.", 1);
		}
		catch (Exception ex)
		{
			ModLog.Warn("Treasure: could not clear the predicted vote: " + ex.Message, 1);
		}
	}

	private static void RaiseVotesChanged(TreasureRoomRelicSynchronizer synchronizer)
	{
		try
		{
			(VotesChangedField?.GetValue(synchronizer) as Action)?.Invoke();
		}
		catch (Exception ex)
		{
			ModLog.Warn("Treasure: could not refresh the relic votes display: " + ex.Message, 1);
		}
	}

	/// <summary>
	/// 进入宝箱房前自愈：上一间房残留的 relic picking session 会让原版 BeginRelicPicking 直接抛。
	/// 走原版流程以后正常不会出现；留着是为了玩家中途离开宝箱时不把后面所有宝箱打死。
	/// </summary>
	internal static void ClearStaleSession(TreasureRoomRelicSynchronizer synchronizer)
	{
		if (synchronizer == null || CurrentRelicsField == null || EndVotingMethod == null)
		{
			return;
		}
		try
		{
			if (CurrentRelicsField.GetValue(synchronizer) == null)
			{
				return;
			}
			ModLog.Warn("Treasure: cleared a relic picking session left over from the previous room (the next treasure would have thrown).", 1);
			EndVotingMethod.Invoke(synchronizer, null);
		}
		catch (Exception ex)
		{
			ModLog.Warn("Treasure: could not clear the stale relic picking session: " + ex.Message, 1);
		}
	}

	internal static void Reset()
	{
	}
}
