using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(HookPlayerChoiceContext), "SignalPlayerChoiceEnded")]
internal static class HookChoiceCompletionOwnerPatch
{
	[HarmonyPostfix]
	private static void Postfix(HookPlayerChoiceContext __instance, ref Task __result)
	{
		if (PartyController.Active)
		{
			Player owner = __instance.Owner;
			if (owner != null)
			{
				__result = CompleteAndRelease(__result, __instance, owner);
			}
		}
	}

	private static async Task CompleteAndRelease(Task completion, HookPlayerChoiceContext context, Player owner)
	{
		try
		{
			await completion;
			PartyController.SwitchTo(owner, refreshCombatUi: false, showMessage: false);
		}
		finally
		{
			HookChoiceOwnerPatch.ReleaseChoiceTurn(context);
		}
	}
}
