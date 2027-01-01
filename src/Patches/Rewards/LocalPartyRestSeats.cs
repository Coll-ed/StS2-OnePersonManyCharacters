using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace OnePersonManyCharacters;

// 原版 _Ready 只准备四个锚点，却遍历所有队员。第五、六人沿用同侧的原版角色场景。
[HarmonyPatch(typeof(NRestSiteRoom), nameof(NRestSiteRoom._Ready))]
internal static class LocalPartyRestSeats
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var indexer = AccessTools.PropertyGetter(typeof(List<Control>), "Item");
        foreach (var ins in instructions)
        {
            if (ins.Calls(indexer))
                yield return CodeInstruction.Call(typeof(LocalPartyRestSeats), nameof(Seat)).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
            else yield return ins;
        }
    }

    private static Control Seat(List<Control> seats, int index)
    {
        if (PartyController.Active && index >= 4 && index == seats.Count && index < LocalPartyVanillaHostPatch.MaxPlayers)
        {
            var template = seats[index % 2 + 2];
            var extra = new Control
            {
                Name = $"Character_{index + 1}",
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Position = template.Position + new Vector2(index % 2 == 0 ? -245 : 245, -40),
                Scale = template.Scale * 0.90f,
                Size = template.Size
            };
            template.GetParent().AddChild(extra);
            seats.Add(extra);
        }
        return seats[index];
    }
}
