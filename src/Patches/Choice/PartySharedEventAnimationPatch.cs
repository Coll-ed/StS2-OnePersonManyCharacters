using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.GameActions;

namespace OnePersonManyCharacters;

// The native shared-event scene stays alive until its original animation Task is finished.
[HarmonyPatch(typeof(EventSplitVoteAnimation), nameof(EventSplitVoteAnimation.TryPlay))]
internal static class PartySharedEventAnimationPatch
{
    private static int _active;
    internal static bool IsPlaying => Volatile.Read(ref _active) > 0;
    private static void Prefix(out bool __state)
    {
        __state = PartyController.Active;
        if (__state) Interlocked.Increment(ref _active);
    }
    private static void Postfix(bool __state, ref Task __result)
    {
        if (__state) __result = Wait(__result);
    }
    private static async Task Wait(Task task)
    {
        try { await task; }
        finally { Interlocked.Decrement(ref _active); }
    }
}

[HarmonyPatch(typeof(GameAction), nameof(GameAction.Cancel))]
internal static class PartyPlayCancellationDiagnostics
{
    private static void Prefix(GameAction __instance)
    {
        if (!PartyController.Active || !PartyModConfig.TraceActionCancellation || __instance is not PlayCardAction) return;
        ModLog.Info($"[action cancellation] {__instance} state={__instance.State}\n{new System.Diagnostics.StackTrace(1, false)}", 1);
    }
}
