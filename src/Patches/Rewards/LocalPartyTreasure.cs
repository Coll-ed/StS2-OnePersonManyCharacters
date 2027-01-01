using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 本地切换角色会再次触发 StateAdded。Initialize 已为所有队员创建手势。
[HarmonyPatch(typeof(NHandImageCollection), "OnInputStateAdded")]
internal static class LocalPartyTreasureHands
{
    private static bool Prefix(NHandImageCollection __instance, ulong playerId)
        => !PartyController.Active || __instance.GetHand(playerId) == null;
}

// 原版只有 1～8 件的布局。疾速五人和六人分别需要 10 和 12 件。
[HarmonyPatch(typeof(NTreasureRoomRelicCollection), nameof(NTreasureRoomRelicCollection.InitializeRelics))]
internal static class LocalPartyTreasureLayout
{
    private static void Prefix(List<Control> ____holderLayouts)
    {
        if (!PartyController.Active || ____holderLayouts.Count == 0) return;
        int count = RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics?.Count ?? 0;
        if (count <= ____holderLayouts.Count || count > LocalPartyVanillaHostPatch.MaxPlayers * 2) return;

        var template = ____holderLayouts[^1];
        var holder = template.GetChildren().OfType<NTreasureRoomRelicHolder>().First();
        for (int n = ____holderLayouts.Count + 1; n <= count; n++)
        {
            var layout = new Control
            {
                Name = $"LocalPartyLayout{n}", Visible = false,
                Position = template.Position, Size = template.Size,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            template.GetParent().AddChild(layout);
            ____holderLayouts.Add(layout);
            int columns = (n + 1) / 2;
            for (int i = 0; i < n; i++)
            {
                var item = (NTreasureRoomRelicHolder)holder.Duplicate((int)(Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation));
                layout.AddChild(item);
                int row = i / columns;
                int rowSize = row == 0 ? columns : n - columns;
                float center = (layout.Size.X - item.Size.X) / 2;
                item.Position = new Vector2(center + (i % columns - (rowSize - 1) / 2f) * 200f, 113 + row * 220);
            }
        }
    }
}
