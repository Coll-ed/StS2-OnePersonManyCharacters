using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(GameActionPlayerChoiceContext), "SignalPlayerChoiceEnded")]
internal static class ActionChoiceCompletionOwnerPatch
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
			if (player != null)
			{
				PartyController.SwitchTo(player, refreshCombatUi: false, showMessage: false);
			}
		}
	}

	[HarmonyPostfix]
	private static void Postfix(GameActionPlayerChoiceContext __instance, ref Task __result)
	{
		if (PartyController.Active)
		{
			RunState? runState = PartyController.RunState;
			Player val = ((runState != null) ? runState.GetPlayer(__instance.Action.OwnerId) : null);
			if (val != null)
			{
				__result = CompleteAndRefresh(__result, val);
			}
		}
	}

	private static async Task CompleteAndRefresh(Task completion, Player owner)
	{
		try
		{
			await completion;
		}
		finally
		{
			PartyController.SwitchTo(owner, refreshCombatUi: true, showMessage: false);
		}
	}
}
