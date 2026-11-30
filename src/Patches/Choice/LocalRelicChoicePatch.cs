using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RelicSelectCmd), "ShouldSelectLocalRelic")]
internal static class LocalRelicChoicePatch
{
	[HarmonyPrefix]
	private static bool Prefix(Player player, ref bool __result)
	{
		if (!PartyController.Active)
		{
			return true;
		}
		if (!LocalPartyTreasureCoordinator.InProgress)
		{
			PartyController.SwitchTo(player, refreshCombatUi: true, showMessage: false);
		}
		__result = true;
		return false;
	}
}
