using System;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(CombatManager), "HandlePlayerDeath")]
internal static class HandleLocalPartyPlayerDeathPatch
{
	[HarmonyPostfix]
	private static void Postfix(CombatManager __instance, Player player, ref Task __result)
	{
		if (PartyController.Active)
		{
			__result = FinishPlayerDeath(__result, __instance, player);
		}
	}

	private static async Task FinishPlayerDeath(Task original, CombatManager combat, Player player)
	{
		await original;
		if (PartyController.Active && combat.IsInProgress)
		{
			if (!combat.IsPlayerReadyToEndTurn(player))
			{
				combat.SetReadyToEndTurn(player, false, (Func<Task>)null);
			}
			PartyController.OnPlayerDied(player);
		}
	}
}
