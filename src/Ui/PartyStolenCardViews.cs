using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace OnePersonManyCharacters;

// View-only adapter for the native stolen-card marker. The original SwipePower owns
// all card data, target ownership and returned rewards; we never modify them.
internal static class PartyStolenCardViews
{
    private const string OwnedMeta = "OPMCStolenCardView";
    private static string _lastFingerprint = string.Empty;

    internal static void Sync(ulong? owner, bool force = false)
    {
        if (!PartyController.Active || owner == null || !CombatManager.Instance.IsInProgress)
        {
            _lastFingerprint = string.Empty;
            return;
        }
        try
        {
            var state = CombatManager.Instance.DebugOnlyGetState();
            var room = NCombatRoom.Instance;
            if (state == null || room == null) return;
            // Modded monsters may reuse the vanilla SwipePower + %StolenCardPos setup without
            // going through ThievingHopper.ThieveryMove. Detect their stolen-card state by power
            // data instead of by monster class, and only refresh when the owner/card set changes.
            var targets = new List<Creature>();
            var fingerprint = new System.Text.StringBuilder();
            fingerprint.Append(owner.Value).Append('|');
            foreach (var enemy in state.Enemies)
            {
                var hasStolen = false;
                foreach (var swipe in enemy.Powers.OfType<SwipePower>())
                {
                    if (swipe.StolenCard == null) continue;
                    hasStolen = true;
                    fingerprint.Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(enemy))
                        .Append(':').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(swipe.StolenCard))
                        .Append(',');
                }
                if (hasStolen) targets.Add(enemy);
            }
            var next = fingerprint.ToString();
            if (!force && next == _lastFingerprint) return;
            _lastFingerprint = next;
            foreach (var enemy in targets) Refresh(enemy, owner, room);
        }
        catch (Exception ex) { ModLog.Warn("Stolen card display refresh failed: " + ex.Message, 1); }
    }

    private static void Refresh(Creature enemy, ulong? owner, NCombatRoom room)
    {
        var node = room.GetCreatureNode(enemy);
        var marker = node?.GetSpecialNode<Marker2D>("%StolenCardPos");
        if (marker == null || !GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree()) return;
        var stolen = enemy.Powers.OfType<SwipePower>().Select(p => p.StolenCard)
            .Where(c => c != null).Cast<CardModel>().ToList();
        var desired = owner == null || enemy.IsDead ? new System.Collections.Generic.List<CardModel>() :
            stolen.Where(c => c.Owner.NetId == owner.Value).ToList();
        var retained = new System.Collections.Generic.List<CardModel>();
        foreach (var card in marker.GetChildren().OfType<NCard>().ToList())
        {
            // Do not touch unrelated children placed by a different mod.
            bool ours = card.HasMeta(OwnedMeta) || (card.Model != null && stolen.Contains(card.Model));
            if (!ours) continue;
            if (card.Model != null && desired.Contains(card.Model) && !retained.Contains(card.Model))
            {
                card.SetMeta(OwnedMeta, true);
                retained.Add(card.Model);
                continue;
            }
            marker.RemoveChild(card);
            if (GodotObject.IsInstanceValid(card) && !card.IsQueuedForDeletion()) card.QueueFree();
        }
        foreach (var model in desired.Where(c => !retained.Contains(c)))
        {
            var card = NCard.Create(model);
            if (card == null) continue;
            card.SetMeta(OwnedMeta, true);
            marker.AddChild(card);
            card.Position = card.Size * 0.5f + new Vector2(32f * retained.Count, 0);
            card.UpdateVisuals(PileType.Deck, CardPreviewMode.Normal);
            retained.Add(model);
        }
        var displayed = marker.GetChildren().OfType<NCard>()
            .Where(n => n.HasMeta(OwnedMeta) && n.Model != null && desired.Contains(n.Model)).ToList();
        for (var i = 0; i < displayed.Count; i++)
            displayed[i].Position = displayed[i].Size * 0.5f + new Vector2(32f * i, 0);
    }

    internal static void Clear(Creature creature)
    {
        try
        {
            if (PartyController.Active && NCombatRoom.Instance is { } room) Refresh(creature, null, room);
        }
        catch (Exception ex) { ModLog.Warn("Stolen card display cleanup failed: " + ex.Message, 1); }
    }
}

[HarmonyPatch(typeof(ThievingHopper), "ThieveryMove")]
internal static class PartyStolenCardMovePatch
{
    private static void Postfix(ref Task __result)
    {
        if (PartyController.Active) __result = RefreshAfter(__result);
    }
    private static async Task RefreshAfter(Task task)
    {
        await task;
        PartyStolenCardViews.Sync(LocalContext.NetId, force: true);
    }
}

[HarmonyPatch(typeof(SwipePower), nameof(SwipePower.BeforeDeath))]
internal static class PartyStolenCardDeathViewPatch
{
    private static void Prefix(SwipePower __instance, Creature target)
    {
        if (PartyController.Active && ReferenceEquals(__instance.Owner, target))
            PartyStolenCardViews.Clear(target);
    }
}
