using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RunManager), "CleanUp")]
internal static class ResetLocalPartyAfterRunPatch
{
	[HarmonyPostfix]
	private static void Postfix()
	{
		LocalPartyRoom.EndSession();
		PartyController.ResetAfterRun();
	}
}
