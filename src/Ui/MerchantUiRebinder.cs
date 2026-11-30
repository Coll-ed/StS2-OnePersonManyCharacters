using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

internal static class MerchantUiRebinder
{
	private const string MerchantRoomNodeTypeName = "MegaCrit.Sts2.Core.Nodes.Rooms.NMerchantRoom";

	internal static void Rebind(Player player)
	{
		if (!PartyController.Active)
		{
			return;
		}
		AbstractRoom currentRoom = player.RunState.CurrentRoom;
		MerchantRoom val = (MerchantRoom)(object)((currentRoom is MerchantRoom) ? currentRoom : null);
		if (val == null)
		{
			return;
		}
		int playerSlotIndex = ((IPlayerCollection)player.RunState).GetPlayerSlotIndex(player);
		// 0.114：商人物品栏不再挂在 MerchantRoom.Inventories 上，改由 MerchantSynchronizer 按玩家取。
		MerchantInventory val3 = RunManager.Instance.MerchantSynchronizer.GetInventoryFor(player);
		if (playerSlotIndex < 0 || val3 == null)
		{
			return;
		}
		try
		{
			object obj = typeof(MerchantRoom).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Rooms.NMerchantRoom", throwOnError: false)?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
			if (obj == null)
			{
				return;
			}
			PropertyInfo propertyInfo = RequireProperty(obj.GetType(), "Inventory");
			object value = propertyInfo.GetValue(obj);
			if (value == null)
			{
				return;
			}
			PropertyInfo propertyInfo2 = RequireProperty(value.GetType(), "Inventory");
			object? value2 = propertyInfo2.GetValue(value);
			MerchantInventory val2 = (MerchantInventory)((value2 is MerchantInventory) ? value2 : null);
			if (val2 == val3)
			{
				UpdateMerchantButton(obj, player);
				return;
			}
			List<object> slots = GetSlots(value);
			if (val2 != null)
			{
				DetachInventoryHandlers(value, val2);
				foreach (object item in slots)
				{
					DetachSlotHandlers(item, val2.Player);
				}
			}
			MethodInfo methodInfo = propertyInfo2.SetMethod ?? throw new MissingMethodException(value.GetType().FullName, "set_Inventory");
			methodInfo.Invoke(value, new object[1] { val3 });
			BindSlots(slots, val3);
			RequireMethod(value.GetType(), "SubscribeToEntries").Invoke(value, null);
			RequireMethod(value.GetType(), "UpdateNavigation").Invoke(value, null);
			UpdateMerchantButton(obj, player);
			if (((bool?)RequireProperty(value.GetType(), "IsOpen").GetValue(value)).GetValueOrDefault())
			{
				foreach (object item2 in slots.Where((object slot) => slot.GetType().Name == "NMerchantCard"))
				{
					RequireMethod(item2.GetType(), "OnInventoryOpened").Invoke(item2, null);
				}
			}
			ModLog.Info($"Merchant inventory switched to local party member {player.NetId}.", 1);
		}
		catch (Exception value3)
		{
			ModLog.Error($"Failed to switch local party merchant inventory: {value3}", 1);
		}
	}

	private static List<object> GetSlots(object rug)
	{
		object obj = RequireMethod(rug.GetType(), "GetAllSlots").Invoke(rug, null);
		if (!(obj is IEnumerable source))
		{
			throw new InvalidOperationException("Merchant GetAllSlots did not return an enumerable.");
		}
		return source.Cast<object>().ToList();
	}

	private static void DetachInventoryHandlers(object rug, MerchantInventory inventory)
	{
		MethodInfo methodInfo = RequireMethod(rug.GetType(), "OnPurchaseCompleted");
		Action<PurchaseStatus, MerchantEntry> action = (Action<PurchaseStatus, MerchantEntry>)methodInfo.CreateDelegate(typeof(Action<PurchaseStatus, MerchantEntry>), rug);
		FieldInfo fieldInfo = RequireField(rug.GetType(), "_merchantDialogue");
		object obj = fieldInfo.GetValue(rug) ?? throw new InvalidOperationException("Merchant dialogue is unavailable.");
		MethodInfo methodInfo2 = RequireMethod(obj.GetType(), "ShowForPurchaseAttempt");
		Action<PurchaseStatus> action2 = (Action<PurchaseStatus>)methodInfo2.CreateDelegate(typeof(Action<PurchaseStatus>), obj);
		foreach (MerchantEntry allEntry in inventory.AllEntries)
		{
			allEntry.PurchaseCompleted -= action;
			allEntry.PurchaseFailed -= action2;
		}
	}

	private static void DetachSlotHandlers(object slot, Player previousPlayer)
	{
		PropertyInfo propertyInfo = RequireProperty(slot.GetType(), "Entry");
		object? value = propertyInfo.GetValue(slot);
		MerchantEntry val = (MerchantEntry)((value is MerchantEntry) ? value : null);
		MethodInfo methodInfo = RequireMethod(slot.GetType(), "UpdateVisual");
		Action action = (Action)methodInfo.CreateDelegate(typeof(Action), slot);
		previousPlayer.GoldChanged -= action;
		if (val != null)
		{
			Type type = FindBaseType(slot.GetType(), "NMerchantSlot");
			MethodInfo methodInfo2 = RequireMethod(type, "OnPurchaseFailed");
			Action<PurchaseStatus> action2 = (Action<PurchaseStatus>)methodInfo2.CreateDelegate(typeof(Action<PurchaseStatus>), slot);
			val.EntryUpdated -= action;
			val.PurchaseFailed -= action2;
			MethodInfo methodInfo3 = AccessTools.Method(slot.GetType(), "OnSuccessfulPurchase", (Type[])null, (Type[])null);
			if (methodInfo3 != null)
			{
				Action<PurchaseStatus, MerchantEntry> action3 = (Action<PurchaseStatus, MerchantEntry>)methodInfo3.CreateDelegate(typeof(Action<PurchaseStatus, MerchantEntry>), slot);
				val.PurchaseCompleted -= action3;
			}
		}
	}

	private static void BindSlots(IReadOnlyList<object> slots, MerchantInventory inventory)
	{
		List<object> list = SlotsOfType(slots, "NMerchantCard");
		List<MerchantCardEntry> list2 = inventory.CardEntries.ToList();
		EnsureMatchingCounts("card", list.Count, list2.Count);
		for (int i = 0; i < list.Count; i++)
		{
			BindSlot(list[i], (MerchantEntry)(object)list2[i], inventory.Player);
		}
		List<object> list3 = SlotsOfType(slots, "NMerchantRelic");
		EnsureMatchingCounts("relic", list3.Count, inventory.RelicEntries.Count);
		for (int j = 0; j < list3.Count; j++)
		{
			BindSlot(list3[j], (MerchantEntry)(object)inventory.RelicEntries[j], inventory.Player);
		}
		List<object> list4 = SlotsOfType(slots, "NMerchantPotion");
		EnsureMatchingCounts("potion", list4.Count, inventory.PotionEntries.Count);
		for (int k = 0; k < list4.Count; k++)
		{
			BindSlot(list4[k], (MerchantEntry)(object)inventory.PotionEntries[k], inventory.Player);
		}
		object obj = SlotsOfType(slots, "NMerchantCardRemoval").SingleOrDefault();
		if (obj != null && inventory.CardRemovalEntry != null)
		{
			BindSlot(obj, (MerchantEntry)(object)inventory.CardRemovalEntry, inventory.Player);
		}
	}

	private static void BindSlot(object slot, MerchantEntry entry, Player player)
	{
		ResetSlotPresentation(slot);
		MethodInfo methodInfo = slot.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).Single((MethodInfo method) => method.Name == "FillSlot" && method.GetParameters().Length == 1);
		methodInfo.Invoke(slot, new object[1] { entry });
		MethodInfo methodInfo2 = RequireMethod(slot.GetType(), "UpdateVisual");
		Action action = (Action)methodInfo2.CreateDelegate(typeof(Action), slot);
		player.GoldChanged += action;
	}

	private static void ResetSlotPresentation(object slot)
	{
		Control val = (Control)((slot is Control) ? slot : null);
		if (val != null)
		{
			((CanvasItem)val).Visible = true;
			val.MouseFilter = (MouseFilterEnum)0;
			val.FocusMode = (FocusModeEnum)2;
			if (slot.GetType().Name == "NMerchantCardRemoval")
			{
				ResetCardRemovalPresentation(slot, val);
			}
		}
	}

	private static void ResetCardRemovalPresentation(object slot, Control control)
	{
		RequireField(slot.GetType(), "_isUnavailable").SetValue(slot, false);
		Type type = FindBaseType(slot.GetType(), "NMerchantSlot");
		object? value = RequireProperty(type, "Hitbox").GetValue(slot);
		Control val = (Control)((value is Control) ? value : null);
		if (val != null)
		{
			((CanvasItem)val).Visible = true;
			val.MouseFilter = (MouseFilterEnum)0;
			val.FocusMode = (FocusModeEnum)2;
		}
		object? value2 = RequireField(slot.GetType(), "_costContainer").GetValue(slot);
		Control val2 = (Control)((value2 is Control) ? value2 : null);
		if (val2 != null)
		{
			((CanvasItem)val2).Visible = true;
		}
		object? value3 = RequireField(slot.GetType(), "_animator").GetValue(slot);
		AnimationPlayer val3 = (AnimationPlayer)((value3 is AnimationPlayer) ? value3 : null);
		if (val3 != null)
		{
			val3.Stop(false);
			if (((AnimationMixer)val3).HasAnimation("RESET"))
			{
				val3.Play("RESET", -1.0, 1f, false);
				((AnimationMixer)val3).Advance(0.0);
				val3.Stop(false);
			}
		}
		((CanvasItem)control).QueueRedraw();
	}

	private static List<object> SlotsOfType(IReadOnlyList<object> slots, string typeName)
	{
		string typeName2 = typeName;
		return slots.Where((object slot) => slot.GetType().Name == typeName2).ToList();
	}

	private static void UpdateMerchantButton(object roomNode, Player player)
	{
		object value = RequireProperty(roomNode.GetType(), "MerchantButton").GetValue(roomNode);
		if (value != null)
		{
			RequireProperty(value.GetType(), "IsLocalPlayerDead").SetValue(value, player.Creature.IsDead);
		}
	}

	private static Type FindBaseType(Type type, string typeName)
	{
		Type type2 = type;
		while (type2 != null)
		{
			if (type2.Name == typeName)
			{
				return type2;
			}
			type2 = type2.BaseType;
		}
		throw new TypeLoadException($"Could not find base type {typeName} for {type.FullName}.");
	}

	private static PropertyInfo RequireProperty(Type type, string name)
	{
		return AccessTools.Property(type, name) ?? throw new MissingMemberException(type.FullName, name);
	}

	private static MethodInfo RequireMethod(Type type, string name)
	{
		return AccessTools.Method(type, name, (Type[])null, (Type[])null) ?? throw new MissingMethodException(type.FullName, name);
	}

	private static FieldInfo RequireField(Type type, string name)
	{
		return AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
	}

	private static void EnsureMatchingCounts(string entryType, int slotCount, int entryCount)
	{
		if (slotCount != entryCount)
		{
			throw new InvalidOperationException($"Merchant {entryType} slot count {slotCount} does not match inventory entry count {entryCount}.");
		}
	}
}
