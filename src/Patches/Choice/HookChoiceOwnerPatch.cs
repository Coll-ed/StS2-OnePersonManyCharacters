using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(HookPlayerChoiceContext), "SignalPlayerChoiceBegun")]
internal static class HookChoiceOwnerPatch
{
	private static readonly SemaphoreSlim ChoiceGate = new SemaphoreSlim(1, 1);

	private static readonly HashSet<HookPlayerChoiceContext> GatedContexts = new HashSet<HookPlayerChoiceContext>();

	private static readonly object GateStateLock = new object();

	private static readonly FieldInfo LocalPlayerIdField = AccessTools.Field(typeof(HookPlayerChoiceContext), "_localPlayerId");

	internal static void ResetTransientState()
	{
		lock (GateStateLock)
		{
			GatedContexts.Clear();
			if (ChoiceGate.CurrentCount == 0)
			{
				ChoiceGate.Release();
			}
		}
	}

	[HarmonyPrefix]
	private static void Prefix(HookPlayerChoiceContext __instance)
	{
		if (PartyController.Active)
		{
			Player owner = __instance.Owner;
			if (owner != null)
			{
				LocalPlayerIdField.SetValue(__instance, owner.NetId);
			}
		}
	}

	[HarmonyPostfix]
	private static void Postfix(HookPlayerChoiceContext __instance, ref Task __result)
	{
		if (PartyController.Active)
		{
			Player owner = __instance.Owner;
			if (owner != null && !LocalPartyTreasureCoordinator.InProgress)
			{
				__result = WaitForChoiceTurn(__result, __instance, owner);
			}
		}
	}

	private static async Task WaitForChoiceTurn(Task signal, HookPlayerChoiceContext context, Player owner)
	{
		await signal;
		await ChoiceGate.WaitAsync();
		lock (GateStateLock)
		{
			GatedContexts.Add(context);
		}
		try
		{
			for (int frame = 0; frame < 600; frame++)
			{
				NCombatRoom instance = NCombatRoom.Instance;
				NCombatUi ui = ((instance != null) ? instance.Ui : null);
				if (ui == null || (!ui.Hand.InCardPlay && !ui.Hand.IsInCardSelection))
				{
					PartyController.SwitchTo(owner, refreshCombatUi: true, showMessage: false);
					return;
				}
				NGame instance2 = NGame.Instance;
				SceneTree tree = ((instance2 != null) ? ((Node)instance2).GetTree() : null);
				if (tree != null)
				{
					await ((GodotObject)NGame.Instance).ToSignal((GodotObject)(object)tree, SceneTree.SignalName.ProcessFrame);
				}
				else
				{
					await Task.Yield();
				}
			}
			throw new TimeoutException($"Timed out waiting to show a hook card choice for player {owner.NetId}.");
		}
		catch
		{
			ReleaseChoiceTurn(context);
			throw;
		}
	}

	internal static void ReleaseChoiceTurn(HookPlayerChoiceContext context)
	{
		bool flag;
		lock (GateStateLock)
		{
			flag = GatedContexts.Remove(context);
		}
		if (flag)
		{
			ChoiceGate.Release();
		}
	}
}
