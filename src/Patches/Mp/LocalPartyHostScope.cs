using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 原版 ENetHost 在所有网卡监听。只对本模组创建的服务实例改成回环地址。
[HarmonyPatch(typeof(ENetHost), nameof(ENetHost.StartHost))]
internal static class LocalPartyLoopbackPatch
{
    private static string AddressFor(object handler) =>
        ReferenceEquals(handler, LocalPartyRoom.OwnedHost) ? "127.0.0.1" : "0.0.0.0";

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var ins in instructions)
        {
            if (ins.opcode == OpCodes.Ldstr && Equals(ins.operand, "0.0.0.0"))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
                yield return CodeInstruction.LoadField(typeof(NetHost), "_handler");
                yield return CodeInstruction.Call(typeof(LocalPartyLoopbackPatch), nameof(AddressFor));
            }
            else yield return ins;
        }
    }
}

// 每日挑战的原版入口不接收人数参数，在创建本地房对象时对齐其它模式的上限。
[HarmonyPatch(typeof(StartRunLobby), MethodType.Constructor, new[] { typeof(GameMode), typeof(bool),
    typeof(INetGameService), typeof(IStartRunLobbyListener), typeof(int) })]
internal static class LocalPartyLobbyCapacityPatch
{
    private static void Prefix(INetGameService netService, ref int maxPlayers)
    {
        if (maxPlayers > 0 && LocalPartyRoom.IsLocalRoom && ReferenceEquals(netService, LocalPartyRoom.OwnedHost))
            maxPlayers = LocalPartyVanillaHostPatch.MaxPlayers;
    }
}
