using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(OneOffSynchronizer), "DoLocalTreasureRoomRewards")]
internal static class LocalPartyTreasureRewardsPatch
{
	private static readonly MethodInfo DoTreasureRoomRewardsMethod = AccessTools.Method(typeof(OneOffSynchronizer), "DoTreasureRoomRewards", new Type[1] { typeof(Player) }, (Type[])null);

	[HarmonyPrefix]
	private static bool Prefix(OneOffSynchronizer __instance, ref Task<int> __result)
	{
		RunState runState;
		int num;
		if (PartyController.Active)
		{
			runState = PartyController.RunState;
			if (runState != null)
			{
				IReadOnlyList<Player> players = runState.Players;
				if (players != null)
				{
					num = ((players.Count > 1) ? 1 : 0);
					goto IL_0027;
				}
			}
			num = 0;
			goto IL_0027;
		}
		goto IL_0031;
		IL_0031:
		return true;
		IL_0027:
		if (num != 0)
		{
			__result = RewardEveryMember(__instance, runState.Players);
			return false;
		}
		goto IL_0031;
	}

	private static async Task<int> RewardEveryMember(OneOffSynchronizer synchronizer, IReadOnlyList<Player> players)
	{
		int totalGold = 0;
		try
		{
			foreach (Player player in players)
			{
				PartyController.SwitchTo(player, refreshCombatUi: false, showMessage: false);
				Task<int> rewardTask = (Task<int>)DoTreasureRoomRewardsMethod.Invoke(synchronizer, new object[1] { player });
				int num = totalGold;
				totalGold = num + await rewardTask;
			}
			return totalGold;
		}
		finally
		{
			PartyController.SwitchTo(players[0], refreshCombatUi: false, showMessage: false);
		}
	}
}
