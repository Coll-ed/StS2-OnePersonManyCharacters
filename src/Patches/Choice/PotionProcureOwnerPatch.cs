using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch]
internal static class PotionProcureOwnerPatch
{
	private static MethodBase TargetMethod()
	{
		return AccessTools.Method(typeof(PotionCmd), "TryToProcure", new Type[3]
		{
			typeof(PotionModel),
			typeof(Player),
			typeof(int)
		}, (Type[])null);
	}

	[HarmonyPrefix]
	private static void Prefix(Player player)
	{
		PrepareAcquisitionUi(player);
	}

	private static void PrepareAcquisitionUi(Player player)
	{
		if (PartyController.Active)
		{
			RunState runState = PartyController.RunState;
			if (runState != null && !LocalPartyTreasureCoordinator.InProgress)
			{
				bool force = LocalContext.NetId == player.NetId;
				PartyController.SwitchTo(player, refreshCombatUi: false, showMessage: false);
				PassiveUiRebinder.Rebind(runState, player, force);
			}
		}
	}
}
