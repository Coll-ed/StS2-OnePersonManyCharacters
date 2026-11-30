using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

internal static class PassiveUiRebinder
{
	private static readonly FieldInfo PotionPlayerField = AccessTools.Field(typeof(NPotionContainer), "_player");

	private static readonly FieldInfo PotionHoldersField = AccessTools.Field(typeof(NPotionContainer), "_holders");

	private static readonly FieldInfo RelicPlayerField = AccessTools.Field(typeof(NRelicInventory), "_player");

	private static readonly FieldInfo RelicNodesField = AccessTools.Field(typeof(NRelicInventory), "_relicNodes");

	// 上一次真正绑定到的玩家与内容指纹：内容没变就不再重建，避免每次切人都把整条顶栏拆了重画（观感抽搐）。
	internal static ulong? BoundNetId { get; private set; }

	private static string _boundRelicSignature = "";

	private static string _boundPotionSignature = "";

	private static ulong? _boundIdentityNetId;

	internal static void ResetBinding()
	{
		BoundNetId = null;
		_boundIdentityNetId = null;
		_boundRelicSignature = "";
		_boundPotionSignature = "";
	}

	public static void Rebind(RunState state, Player player, bool force = false)
	{
		try
		{
			NRun instance = NRun.Instance;
			NGlobalUi val = ((instance != null) ? instance.GlobalUi : null);
			if (val != null)
			{
				// 身份区（血量/立绘/金币/牌库）只在换人或强制时重建
				if (force || _boundIdentityNetId != player.NetId)
				{
					RebindIdentity(val.TopBar, player);
					RebindGold(val.TopBar, player);
					RebindDeck(val.TopBar, player);
					_boundIdentityNetId = player.NetId;
				}
				// 遗物/药水按内容比对：同一套就不动它（切人后内容一样时尤其明显）
				string relicSignature = Signature(player.Relics.Select((RelicModel r) => ((AbstractModel)r).Id.Entry));
				if (force || relicSignature != _boundRelicSignature)
				{
					RebindRelics(val.RelicInventory, state, player, force);
					_boundRelicSignature = relicSignature;
				}
				string potionSignature = Signature(player.Potions.Select((PotionModel p) => ((AbstractModel)p).Id.Entry));
				if (force || potionSignature != _boundPotionSignature)
				{
					RebindPotions(val.TopBar.PotionContainer, state, player, force);
					_boundPotionSignature = potionSignature;
				}
				BoundNetId = player.NetId;
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not rebind passive UI to player {player.NetId}: {ex.Message}", 1);
		}
	}

	private static string Signature(IEnumerable<string> entries)
	{
		return string.Join("|", entries.ToArray());
	}

	private static void RebindIdentity(object topBar, Player player)
	{
		RebindHp(topBar, player);
		RebindPortrait(topBar, player);
	}

	private static void RebindHp(object topBar, Player player)
	{
		object obj = AccessTools.Property(topBar.GetType(), "Hp")?.GetValue(topBar);
		if (obj == null)
		{
			return;
		}
		Type type = obj.GetType();
		FieldInfo fieldInfo = AccessTools.Field(type, "_player") ?? throw new MissingFieldException(type.FullName, "_player");
		object? value = fieldInfo.GetValue(obj);
		Player val = (Player)((value is Player) ? value : null);
		if (val != player)
		{
			MethodInfo methodInfo = AccessTools.Method(type, "UpdateHealth", (Type[])null, (Type[])null) ?? throw new MissingMethodException(type.FullName, "UpdateHealth");
			Action<int, int> action = (Action<int, int>)methodInfo.CreateDelegate(typeof(Action<int, int>), obj);
			if (val != null)
			{
				val.Creature.CurrentHpChanged -= action;
				val.Creature.MaxHpChanged -= action;
			}
			MethodInfo methodInfo2 = type.GetMethod("Initialize", BindingFlags.Instance | BindingFlags.Public, null, new Type[1] { typeof(Player) }, null) ?? throw new MissingMethodException(type.FullName, "Initialize");
			methodInfo2.Invoke(obj, new object[1] { player });
		}
	}

	private static void RebindPortrait(object topBar, Player player)
	{
		object obj = AccessTools.Property(topBar.GetType(), "Portrait")?.GetValue(topBar);
		Control val = (Control)((obj is Control) ? obj : null);
		if (val == null)
		{
			return;
		}
		foreach (Node child in ((Node)val).GetChildren(false))
		{
			((Node)val).RemoveChild(child);
			child.QueueFree();
		}
		MethodInfo methodInfo = obj.GetType().GetMethod("Initialize", BindingFlags.Instance | BindingFlags.Public, null, new Type[1] { typeof(Player) }, null) ?? throw new MissingMethodException(obj.GetType().FullName, "Initialize");
		methodInfo.Invoke(obj, new object[1] { player });
	}

	private static void RebindDeck(object topBar, Player player)
	{
		object obj = AccessTools.Property(topBar.GetType(), "Deck")?.GetValue(topBar);
		if (obj == null)
		{
			return;
		}
		Type type = obj.GetType();
		FieldInfo fieldInfo = AccessTools.Field(type, "_player") ?? throw new MissingFieldException(type.FullName, "_player");
		object? value = fieldInfo.GetValue(obj);
		Player val = (Player)((value is Player) ? value : null);
		if (val != player)
		{
			FieldInfo fieldInfo2 = AccessTools.Field(type, "_pile") ?? throw new MissingFieldException(type.FullName, "_pile");
			object? value2 = fieldInfo2.GetValue(obj);
			CardPile val2 = (CardPile)((value2 is CardPile) ? value2 : null);
			MethodInfo methodInfo = AccessTools.Method(type, "OnPileContentsChanged", (Type[])null, (Type[])null) ?? throw new MissingMethodException(type.FullName, "OnPileContentsChanged");
			Action action = (Action)methodInfo.CreateDelegate(typeof(Action), obj);
			if (val2 != null)
			{
				val2.CardAddFinished -= action;
				val2.CardRemoveFinished -= action;
			}
			MethodInfo methodInfo2 = type.GetMethod("Initialize", BindingFlags.Instance | BindingFlags.Public, null, new Type[1] { typeof(Player) }, null) ?? throw new MissingMethodException(type.FullName, "Initialize");
			methodInfo2.Invoke(obj, new object[1] { player });
		}
	}

	private static void RebindGold(object topBar, Player player)
	{
		object obj = AccessTools.Property(topBar.GetType(), "Gold")?.GetValue(topBar);
		if (obj == null)
		{
			return;
		}
		Type type = obj.GetType();
		FieldInfo fieldInfo = AccessTools.Field(type, "_player") ?? throw new MissingFieldException(type.FullName, "_player");
		object? value = fieldInfo.GetValue(obj);
		Player val = (Player)((value is Player) ? value : null);
		if (val != player)
		{
			MethodInfo methodInfo = AccessTools.Method(type, "UpdateGold", (Type[])null, (Type[])null) ?? throw new MissingMethodException(type.FullName, "UpdateGold");
			Action action = (Action)methodInfo.CreateDelegate(typeof(Action), obj);
			if (val != null)
			{
				val.GoldChanged -= action;
			}
			FieldInfo fieldInfo2 = AccessTools.Field(type, "_animCts");
			if (fieldInfo2?.GetValue(obj) is CancellationTokenSource cancellationTokenSource)
			{
				cancellationTokenSource.Cancel();
				cancellationTokenSource.Dispose();
				fieldInfo2.SetValue(obj, null);
			}
			AccessTools.Field(type, "_alreadyRunning")?.SetValue(obj, false);
			AccessTools.Field(type, "_additionalGold")?.SetValue(obj, 0);
			MethodInfo methodInfo2 = type.GetMethod("Initialize", BindingFlags.Instance | BindingFlags.Public, null, new Type[1] { typeof(Player) }, null) ?? throw new MissingMethodException(type.FullName, "Initialize");
			methodInfo2.Invoke(obj, new object[1] { player });
		}
	}

	private static void RebindRelics(NRelicInventory inventory, RunState state, Player player, bool force)
	{
		if (force || RelicPlayerField.GetValue(inventory) != player)
		{
			IList nodes = (IList)RelicNodesField.GetValue(inventory);
			RemoveVisualNodes(nodes);
			inventory.Initialize(state);
		}
	}

	private static void RebindPotions(NPotionContainer container, RunState state, Player player, bool force)
	{
		if (force || PotionPlayerField.GetValue(container) != player)
		{
			IList nodes = (IList)PotionHoldersField.GetValue(container);
			RemoveVisualNodes(nodes);
			container.Initialize((IRunState)(object)state);
		}
	}

	private static void RemoveVisualNodes(IList nodes)
	{
		foreach (Node item in nodes.Cast<Node>().ToList())
		{
			Node parent = item.GetParent();
			if (parent != null)
			{
				parent.RemoveChild(item);
			}
			item.QueueFree();
		}
		nodes.Clear();
	}
}
