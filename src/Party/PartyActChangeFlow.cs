using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 升幕（进入下一幕）不是"队长说了算"。
//
// 原版 ActChangeSynchronizer：
//   SetLocalPlayerReady() → 入队 VoteToMoveToNextActAction → OnPlayerReady 把 _readyPlayers[slot] = true
//   _readyPlayers.All(x => x) 才 MoveToNextAct()（换幕 + EnterNextAct）
// boss 奖励界面按「继续」走的就是这条（NRewardsScreen.OnProceedButtonPressed 的 flag2 分支），
// 而且按完会把按钮禁用、必要时显示"等待其他玩家"。
//
// 旧实现让队长一个人替全队就绪 —— 那样**别的队员的 boss 奖励根本没机会领**。
// 现在的做法和联机一致：每个人自己确认；本机确认后自动切到下一位还没确认的队员，
// 让他领完自己的奖励再按「继续」。死掉的队员没法操作，替他确认，否则整队永远等在那里。
internal static class PartyActChangeFlow
{
	private static readonly System.Reflection.FieldInfo ReadyPlayersField = AccessTools.Field(typeof(ActChangeSynchronizer), "_readyPlayers")
		?? throw new MissingFieldException(typeof(ActChangeSynchronizer).FullName, "_readyPlayers");

	internal static void AfterLocalReady(ActChangeSynchronizer synchronizer)
	{
		if (!PartyController.Active)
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
			int actIndex = runState.CurrentActIndex;
			ulong me = LocalContext.NetId.GetValueOrDefault();
			// 升幕的「继续」等价于"我这份奖励处理完了"：先记账，再看别人。
			Player? mePlayer = runState.GetPlayer(me);
			if (mePlayer != null)
			{
				PartyRewardsFlow.MarkConfirmed(PartyRewardsFlow.StackedSetFor(mePlayer));
			}
			// 回滚到 v0.23.5 的"兜底升幕"（用户 06:05 拍板）：
			//   ① 还有队员没按过「继续」（PendingSetFor 的判据是"栈上未完成且未确认"，
			//      不再看奖励领没领到 —— 跳过卡牌的人也必须能自己按继续）→ 交给他自己；
			//   ② 剩下的人没有待确认的东西（或已经死了）→ 替他确认。
			// 为什么需要 ②：原版"确认升幕"的唯一入口是奖励界面上的「继续」，
			// 而我们的奖励界面按人独立、切人时会收掉上一位的界面 —— 不代确认就会永远缺一票，
			// 整队卡在 BOSS 房间出不了幕（用户 05:30 的日志就是这么卡住的，v0.23.5 靠这条兜底越过去了）。
			Player? needsRewards = null;
			foreach (Player player in runState.Players)
			{
				if (player.NetId == me || player.Creature.IsDead)
				{
					continue;
				}
				if (PartyRewardsFlow.PendingSetFor(player) != null)
				{
					needsRewards = player;
					break;
				}
			}
			if (needsRewards != null)
			{
				PartyController.SwitchTo(needsRewards, false, true);
				if (LocalContext.NetId == needsRewards.NetId)
				{
					ModLog.Info($"Act change: member {needsRewards.NetId} has not confirmed their rewards yet — handing control over so they can confirm.", 1);
					return;
				}
				ModLog.Warn($"Act change: could not switch to member {needsRewards.NetId} for their rewards; confirming on their behalf.", 1);
			}
			int confirmed = 0;
			foreach (Player player in runState.Players)
			{
				if (player.NetId == me || IsAlreadyReady(synchronizer, runState, player))
				{
					continue;
				}
				synchronizer.OnPlayerReady(player, actIndex);
				confirmed++;
			}
			// 全员都确认了：把栈上"已处理完但没退房"的 set 一起结算掉，
			// 否则升幕后它们还挂着（原版只在退房时结算 local 那一份）。
			PartyRewardsFlow.CloseSets("act change confirmed", includeUnconfirmed: false);
			ModLog.Info($"Act change: every controllable member is ready ({confirmed} member(s) confirmed automatically — they had no rewards left to claim).", 1);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Act change hand-over failed: {ex.Message}", 1);
		}
	}

	private static bool IsAlreadyReady(ActChangeSynchronizer synchronizer, RunState runState, Player player)
	{
		if (ReadyPlayersField.GetValue(synchronizer) is not System.Collections.IList ready)
		{
			return false;
		}
		int slot = runState.GetPlayerSlotIndex(player);
		return slot >= 0 && slot < ready.Count && ready[slot] is true;
	}
}

[HarmonyPatch(typeof(ActChangeSynchronizer), "SetLocalPlayerReady")]
internal static class LocalPartyActChangeHandOverPatch
{
	[HarmonyPostfix]
	private static void Postfix(ActChangeSynchronizer __instance)
	{
		PartyActChangeFlow.AfterLocalReady(__instance);
	}
}
