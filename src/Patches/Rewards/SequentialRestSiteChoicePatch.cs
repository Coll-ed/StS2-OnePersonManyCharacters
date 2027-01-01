using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.ChooseLocalOption))]
internal static class SequentialRestSiteChoicePatch
{
    // 原版在 AfterPlayerOptionChosen 之后才清除选项。等待 ChooseLocalOption 完成再交接。
    private static void Prefix(RestSiteSynchronizer __instance, ulong ____localPlayerId, out Player? __state)
    {
        __state = PartyController.Active && ReferenceEquals(__instance, RunManager.Instance.RestSiteSynchronizer)
            ? PartyController.RunState?.GetPlayer(____localPlayerId) : null;
    }

    private static void Postfix(RestSiteSynchronizer __instance, Player? __state, ref Task<bool> __result)
    {
        if (__state != null) __result = ContinueWithNextPlayer(__instance, __state, __result);
    }

    private static async Task<bool> ContinueWithNextPlayer(RestSiteSynchronizer sync, Player current, Task<bool> pending)
    {
        if (!await pending) return false;
        var state = PartyController.RunState;
        if (!PartyController.Active || state?.CurrentRoom is not RestSiteRoom ||
            !ReferenceEquals(current.RunState, state) || !ReferenceEquals(sync, RunManager.Instance.RestSiteSynchronizer) ||
            LocalContext.NetId != current.NetId || HasChoice(sync, current)) return true;

        var start = state.GetPlayerSlotIndex(current);
        for (var i = 1; i < state.Players.Count; i++)
        {
            var next = state.Players[(start + i) % state.Players.Count];
            if (!HasChoice(sync, next)) continue;
            PartyController.SwitchTo(next, refreshCombatUi: false, showMessage: true);
            break;
        }
        return true;
    }

    internal static bool HasChoice(RestSiteSynchronizer sync, Player player) =>
        !player.Creature.IsDead && sync.GetOptionsForPlayer(player).Any(option => option.IsEnabled);

    // 手动切换只重新绑定已生成的选项。再次调用 Generate 会消费随机数并重复触发遗物。
    internal static void Rebind(Player player)
    {
        if (PartyController.RunState?.CurrentRoom is not RestSiteRoom ||
            NRestSiteRoom.Instance is not { } room || !GodotObject.IsInstanceValid(room) || !room.IsInsideTree()) return;

        room.DisableOptions();
        Callable.From(() =>
        {
            if (!PartyController.Active || LocalContext.NetId != player.NetId ||
                !GodotObject.IsInstanceValid(room) || !room.IsInsideTree() ||
                !ReferenceEquals(room, NRestSiteRoom.Instance)) return;
            try
            {
                // Resolve the native rebuild hooks before detaching the old buttons. If the
                // game changed, keep the disabled-but-still-present old options recoverable.
                var update = AccessTools.Method(typeof(NRestSiteRoom), "UpdateRestSiteOptions");
                var container = room.GetNodeOrNull<Control>("%ChoicesContainer");
                if (update == null || container == null)
                {
                    ModLog.Error($"Rest site refresh failed: native rebuild members unavailable (method={update != null}, container={container != null}).", 1);
                    ReenableOptionsAfterFailure(room);
                    return;
                }
                var sync = RunManager.Instance.RestSiteSynchronizer;
                sync.LocalOptionHovered(null);
                // Native UpdateRestSiteOptions queues old nodes until the end of the frame.
                // Detach them before rebuilding so disabling/enabling cannot re-focus a stale option.
                foreach (var child in container.GetChildren().ToArray())
                {
                    container.RemoveChild(child);
                    if (GodotObject.IsInstanceValid(child) && !child.IsQueuedForDeletion()) child.QueueFree();
                }
                update.Invoke(room, null);
                if (room.Options.Count > 0 && room.GetNodeOrNull<Control>("%ChoicesScreen") is { } choices)
                    choices.Modulate = Colors.White;
                room.EnableOptions();
            }
            catch (Exception ex)
            {
                ModLog.Error($"Rest site refresh failed: {ex.GetBaseException().Message}", 1);
                ReenableOptionsAfterFailure(room);
            }
        }).CallDeferred();
    }

    private static void ReenableOptionsAfterFailure(NRestSiteRoom room)
    {
        try
        {
            if (!PartyController.Active || !GodotObject.IsInstanceValid(room) || !room.IsInsideTree() ||
                !ReferenceEquals(room, NRestSiteRoom.Instance)) return;
            // Safe recovery only: do not regenerate options or touch the rest-site RNG again.
            room.EnableOptions();
            ModLog.Info("Rest site options re-enabled after a failed refresh.", 1);
        }
        catch (Exception ex)
        {
            ModLog.Error($"Rest site recovery could not re-enable options: {ex.GetBaseException().Message}", 1);
        }
    }
}

// 原版在把火堆移出房间栈后通知本机跳过。此时本地队友没有独立客户端可以再发送
// 跳过消息，必须结清所有尚未完成的等待。仍在房间内时保留可选的操作。
[HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.BeforeLocalRestSiteExited))]
internal static class PartyFinishRestSitePatch
{
    private static void Postfix(RestSiteSynchronizer __instance)
    {
        if (!PartyController.Active || PartyController.RunState is not { } state ||
            !ReferenceEquals(__instance, RunManager.Instance.RestSiteSynchronizer)) return;
        foreach (var player in state.Players)
        {
            if (state.CurrentRoom is RestSiteRoom && SequentialRestSiteChoicePatch.HasChoice(__instance, player)) continue;
            try
            {
                AccessTools.Method(typeof(RestSiteSynchronizer), "HandleRestSiteSkippedMessage")?
                    .Invoke(__instance, new object[] { default(RestSiteSkippedMessage), player.NetId });
            }
            catch (Exception ex)
            {
                ModLog.Warn($"Rest site skip for {player.NetId} failed: {ex.GetBaseException().Message}", 1);
            }
        }
    }
}


// Stale focus events can still arrive from other UI mods; never encode an absent option as uint(-1).
[HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.LocalOptionHovered))]
internal static class LocalPartyRestHoverInputGuard
{
    private static void Prefix(RestSiteSynchronizer __instance, ref RestSiteOption? option)
    {
        if (!PartyController.Active || !ReferenceEquals(__instance, RunManager.Instance.RestSiteSynchronizer) || option == null)
            return;
        if (!__instance.GetLocalOptions().Contains(option)) option = null;
    }
}

[HarmonyPatch(typeof(NRestSiteRoom), "OnPlayerChangedHoveredRestSiteOption")]
internal static class LocalPartyRestHoverDisplayGuard
{
    private static bool Prefix(NRestSiteRoom __instance, ulong playerId)
    {
        if (!PartyController.Active || !ReferenceEquals(__instance, NRestSiteRoom.Instance)) return true;
        var sync = RunManager.Instance.RestSiteSynchronizer;
        var character = __instance.Characters.FirstOrDefault(c => c.Player.NetId == playerId);
        if (character == null) return false;
        var index = sync.GetHoveredOptionIndex(playerId);
        if (index is int i && (i < 0 || i >= sync.GetOptionsForPlayer(playerId).Count))
        {
            character.ShowHoveredRestSiteOption(null);
            return false;
        }
        return true;
    }
}
