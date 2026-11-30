using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(GameActionPlayerChoiceContext), "SignalPlayerChoiceBegun")]
internal static class ActionChoiceOwnerPatch
{
	[HarmonyPrefix]
	private static void Prefix(GameActionPlayerChoiceContext __instance)
	{
		if (!PartyController.Active)
		{
			return;
		}
		RunState runState = PartyController.RunState;
		if (runState != null)
		{
			Player player = runState.GetPlayer(__instance.Action.OwnerId);
			if (player != null && !LocalPartyTreasureCoordinator.InProgress)
			{
				PartyController.SwitchTo(player, refreshCombatUi: true, showMessage: false);
			}
		}
	}
}
