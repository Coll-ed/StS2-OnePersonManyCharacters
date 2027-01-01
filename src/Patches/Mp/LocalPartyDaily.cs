using HarmonyLib;
using MegaCrit.Sts2.Core.Daily;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.DailyRun;
using MegaCrit.Sts2.Core.Random;

namespace OnePersonManyCharacters;

// 原版每日挑战由每个客户端用同一日期抽取各自的角色。本地队友没有客户端，
// 需要在原版挑选修饰符之前补齐队员。房主仍由原版处理。增减人数时重新按顺序分配。
[HarmonyPatch(typeof(NDailyRunScreen), "SetupLobbyParams")]
internal static class LocalPartyDailyRoles
{
    private static void Prefix(StartRunLobby lobby)
    {
        if (!LocalPartyRoom.IsLocalRoom || !ReferenceEquals(lobby.NetService, LocalPartyRoom.OwnedHost)) return;
        // Daily initialization is asynchronous: bind its exact owned lobby before the native rows initialize.
        if (!ReferenceEquals(LocalPartyRoom.Lobby, lobby))
            LocalPartyRoom.Bind(lobby);
        if (lobby.LobbyListener is NDailyRunScreen screen)
            LocalPartyRoom.BindScreen(screen);
        if (lobby.DailyTime is not { } clock || lobby.Players.Count < 2) return;

        var date = clock.serverTime + (DateTimeOffset.UtcNow - clock.localReceivedTime);
        var seed = DailyRunUtility.GetDailySeedDate(date);
        var daily = new Rng(StringHelper.GetDeterministicHashCode(seed));
        var roles = new Rng(daily.NextUnsignedLong());
        for (int i = 0; i < lobby.Players.Count; ++i)
        {
            var player = lobby.Players[i];
            var role = roles.NextItem(ModelDb.AllCharacters);
            if (player.id == lobby.LocalPlayer.id || role == null || role.Id == player.character.Id) continue;
            // 位置变化导致职业改变，不能沿用旧角色的准备确认。
            if (player.isReady)
            {
                player.isReady = false;
                lobby.Players[i] = player;
            }
            LocalPartyRoom.ChangeCharacter(lobby, player.id, role);
        }
    }
}

// 每日挑战没有角色选择网格，原版左列也默认隐藏房主。必须保留切回房主的入口。
[HarmonyPatch(typeof(NRemoteLobbyPlayerContainer), nameof(NRemoteLobbyPlayerContainer.Initialize))]
internal static class LocalPartyDailyRows
{
    private static void Prefix(StartRunLobby lobby, ref bool displayLocalPlayer)
    {
        if (lobby.LobbyListener is not Godot.Node screen || !LocalPartyRoom.IsLocalRoom ||
            !ReferenceEquals(lobby.NetService, LocalPartyRoom.OwnedHost)) return;
        if (!ReferenceEquals(LocalPartyRoom.Lobby, lobby)) LocalPartyRoom.Bind(lobby);
        displayLocalPlayer = true;
        LocalPartyRoom.BindScreen(screen);
    }
}

[HarmonyPatch(typeof(NDailyRunScreen), "OnEmbarkPressed")]
internal static class LocalPartyDailyReady
{
    private static void Postfix(NDailyRunScreen __instance)
    {
        if (PartyCharSelect.OwnsScreen(__instance)) PartyCharSelect.RestoreAfterReady(__instance);
    }
}
