using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RestSiteSynchronizer), "ChooseLocalOption")]
internal static class SequentialRestSiteChoicePatch
{
	private static readonly FieldInfo LocalPlayerIdField = AccessTools.Field(typeof(RestSiteSynchronizer), "_localPlayerId");

	[HarmonyPrefix]
	private static void Prefix(RestSiteSynchronizer __instance, out Player? __state)
	{
		RestSiteSynchronizer __instance2 = __instance;
		__state = null;
		if (!PartyController.Active)
		{
			return;
		}
		RunState runState = PartyController.RunState;
		if (runState != null)
		{
			__state = ((IEnumerable<Player>)runState.Players).FirstOrDefault((Func<Player, bool>)((Player player) => player.NetId == (ulong)LocalPlayerIdField.GetValue(__instance2)));
		}
	}

	[HarmonyPostfix]
	private static void Postfix(RestSiteSynchronizer __instance, Player? __state, ref Task<bool> __result)
	{
		if (PartyController.Active && __state != null)
		{
			__result = ContinueWithNextPlayer(__instance, __state, __result);
		}
	}

	private static async Task<bool> ContinueWithNextPlayer(RestSiteSynchronizer synchronizer, Player current, Task<bool> resultTask)
	{
		bool success = await resultTask;
		RunState state = default(RunState);
		int num;
		if (success)
		{
			state = PartyController.RunState;
			num = ((state == null) ? 1 : 0);
		}
		else
		{
			num = 1;
		}
		if (num != 0)
		{
			return success;
		}
		if (synchronizer.GetOptionsForPlayer(current).Count > 0)
		{
			return true;
		}
		int currentIndex = state.Players.ToList().IndexOf(current);
		for (int offset = 1; offset <= state.Players.Count; offset++)
		{
			Player candidate = state.Players[(currentIndex + offset) % state.Players.Count];
			if (synchronizer.GetOptionsForPlayer(candidate).Count != 0)
			{
				PartyController.SwitchTo(candidate, refreshCombatUi: false, showMessage: true);
				LocalPlayerIdField.SetValue(synchronizer, candidate.NetId);
				return true;
			}
		}
		// 全员都选完了：别再把人切回固定第 0 号（队长 = 当前操控者），房间自己会推进。
		return true;
	}
}
