using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RunManager), "Launch")]
internal static class DetectLoadedPartyRunPatch
{
	[HarmonyPrefix]
	private static void Prefix()
	{
		PartyController.ResetTransientFlowState();
	}

	[HarmonyPostfix]
	private static void Postfix(RunState __result)
	{
		bool active = PartyController.IsSavedLocalPartyRun(__result);
		PartyController.SetRun(__result, active);
	}
}
