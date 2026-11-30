using System.Collections.Generic;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RunState), "CreateForNewRun")]
internal static class ExpandSinglePlayerRunPatch
{
	[HarmonyPrefix]
	private static void Prefix(ref IReadOnlyList<Player> players)
	{
		if (players.Count == 1 && PartyController.ConsumePendingPartyLaunch())
		{
			players = PartyController.CreateParty(players[0]);
			PartyController.ArmForRun(players);
		}
	}
}
