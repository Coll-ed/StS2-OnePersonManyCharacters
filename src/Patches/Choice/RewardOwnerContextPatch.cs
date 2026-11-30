using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rewards;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RewardsSetSynchronizer), "SelectLocalReward")]
internal static class RewardOwnerContextPatch
{
	private static readonly FieldInfo LocalPlayerIdField = AccessTools.Field(typeof(RewardsSetSynchronizer), "_localPlayerId");

	[HarmonyPrefix]
	private static void Prefix(RewardsSetSynchronizer __instance, Reward reward)
	{
		if (PartyController.Active)
		{
			PartyController.SwitchTo(reward.Player, refreshCombatUi: false, showMessage: false);
			LocalPlayerIdField.SetValue(__instance, reward.Player.NetId);
		}
	}
}
