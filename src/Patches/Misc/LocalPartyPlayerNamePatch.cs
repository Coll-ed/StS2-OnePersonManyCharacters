using HarmonyLib;
using MegaCrit.Sts2.Core.Platform;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(PlatformUtil), "GetPlayerNameRaw")]
internal static class LocalPartyPlayerNamePatch
{
	[HarmonyPrefix]
	private static bool Prefix(ulong playerId, ref string __result)
	{
		if (!PartyController.TryGetCustomPlayerName(playerId, out string name))
		{
			return true;
		}
		__result = name;
		return false;
	}
}
