using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 事件：**每人自己做自己的决策**，不再"队长替全队选"。
//
// 原版（0.114 反编译 EventSynchronizer）分两种事件：
//   · 非共享（IsShared == false）：`ChooseLocalOption(i)` → `ChooseOptionForEvent(LocalPlayer, i)`
//     —— 只作用在"本机"那一份 EventModel 上；每个玩家各有一份（`_events`）。
//   · 共享（IsShared）：`ChooseLocalOption(i)` 是**投票**（`_playerVotes[slot]`），
//     `_playerVotes.All(...)` 之后 host 才 `ChooseSharedEventOption()`（随机取一个票）→ 对该页所有人生效。
//
// 旧实现为了"一个人选完全队生效"，把队长的选择串行地套到每个队员身上（ApplyChoiceSequentially），
// 这把共享事件原本的投票语义、以及非共享事件每人各一份的语义都掐掉了 —— 也就是用户说的"同一性"。
//
// 现在的分工：
//   · 非共享：拦下原版（它只会作用在本机那份事件上），先给**事件真正的主人**执行这次选择，
//     再把操控权/事件房间交给下一位还没做完的队员（每位队员轮流决策）。
//   · 共享：完全交回原版投票；本机投完只看还有谁没投，把本机换成他（不做任何"代投"）。
//
// ⚠ [HarmonyPatch] 是必须的：Harmony 的 PatchAll() 只认带这个特性的类。
// v0.23.0 里它被漏掉了，结果这个类里所有代码**一次都没执行过**（日志里既没有
// "Event: showing …" 也没有失败告警），赐福/事件就退回原版"只有本机那一份事件"的行为。
[HarmonyPatch(typeof(EventSynchronizer), "ChooseLocalOption")]
internal static class LeaderEventChoicePatch
{
	private static int _choiceSequenceInProgress;

	private static readonly MethodInfo ChooseOptionForEventMethod = AccessTools.Method(typeof(EventSynchronizer), "ChooseOptionForEvent", new Type[2]
	{
		typeof(Player),
		typeof(int)
	});

	private static readonly FieldInfo PendingOptionTasksField = AccessTools.Field(typeof(EventSynchronizer), "_pendingOptionTasks");

	private static readonly FieldInfo PlayerVotesField = AccessTools.Field(typeof(EventSynchronizer), "_playerVotes");

	private static readonly FieldInfo EventSynchronizerLocalPlayerIdField = AccessTools.Field(typeof(EventSynchronizer), "_localPlayerId");

	private static readonly FieldInfo EventRoomModelField = AccessTools.Field(typeof(NEventRoom), "_event");

	private static readonly FieldInfo ConnectedOptionsField = AccessTools.Field(typeof(NEventRoom), "_connectedOptions");

	private static readonly FieldInfo EventLayoutModelField = AccessTools.Field(typeof(NEventLayout), "_event");

	private static readonly MethodInfo RefreshEventStateMethod = AccessTools.Method(typeof(NEventRoom), "RefreshEventState", (Type[])null, (Type[])null);

	private static readonly MethodInfo OnEnteringEventCombatMethod = AccessTools.Method(typeof(NEventRoom), "OnEnteringEventCombat", (Type[])null, (Type[])null);

	private static readonly MethodInfo BeforeOptionChosenMethod = AccessTools.Method(typeof(NEventRoom), "BeforeOptionChosen", (Type[])null, (Type[])null);

	private static readonly MethodInfo SetTitleMethod = AccessTools.Method(typeof(NEventRoom), "SetTitle", (Type[])null, (Type[])null);

	private static readonly MethodInfo SetDescriptionMethod = AccessTools.Method(typeof(NEventRoom), "SetDescription", (Type[])null, (Type[])null);

	private static readonly MethodInfo GetDescriptionOrFallbackMethod = AccessTools.Method(typeof(NEventRoom), "GetDescriptionOrFallback", (Type[])null, (Type[])null);

	private static readonly MethodInfo SetOptionsMethod = AccessTools.Method(typeof(NEventRoom), "SetOptions", (Type[])null, (Type[])null);

	internal static void ResetTransientState()
	{
		Volatile.Write(ref _choiceSequenceInProgress, 0);
	}

	[HarmonyPrefix]
	private static bool Prefix(EventSynchronizer __instance, int index)
	{
		if (!PartyController.Active)
		{
			return true;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null || runState.Players.Count < 2)
		{
			return true;
		}
		// 共享事件交回原版投票（原版自己会等所有人的票）；不在这里替任何人做决定。
		if (__instance.IsShared)
		{
			return true;
		}
		NEventRoom? eventRoom = NEventRoom.Instance;
		EventModel displayedEvent = ((eventRoom == null) ? __instance.GetLocalEvent() : (EventModel?)EventRoomModelField.GetValue(eventRoom)) ?? __instance.GetLocalEvent();
		return BeginIndependentChoice(__instance, runState.Players, displayedEvent, eventRoom, index);
	}

	private static bool BeginIndependentChoice(EventSynchronizer synchronizer, IReadOnlyList<Player> players, EventModel displayedEvent, NEventRoom? eventRoom, int index)
	{
		if (eventRoom == null)
		{
			ModLog.Warn("Independent party event choice had no active event room; falling back to the native choice handler.", 1);
			return true;
		}
		if (displayedEvent.IsFinished || displayedEvent.Owner == null || index < 0 || index >= displayedEvent.CurrentOptions.Count)
		{
			return true;
		}
		if (Interlocked.CompareExchange(ref _choiceSequenceInProgress, 1, 0) != 0)
		{
			return false;
		}
		try
		{
			DetachRoomBindings(eventRoom, displayedEvent);
			List<Task>? pending = (List<Task>?)PendingOptionTasksField.GetValue(synchronizer);
			if (pending == null)
			{
				Volatile.Write(ref _choiceSequenceInProgress, 0);
				return true;
			}
			Task item = TaskHelper.RunSafely(ApplyIndependentChoice(synchronizer, players, displayedEvent.Owner, index, eventRoom, pending));
			pending.Add(item);
		}
		catch (Exception value)
		{
			ModLog.Error($"Failed to begin sequential independent event choice: {value}", 1);
			RebindIndependentRoom(eventRoom, displayedEvent);
			Volatile.Write(ref _choiceSequenceInProgress, 0);
		}
		return false;
	}

	private static async Task ApplyIndependentChoice(EventSynchronizer synchronizer, IReadOnlyList<Player> players, Player currentPlayer, int optionIndex, NEventRoom eventRoom, List<Task> pending)
	{
		try
		{
			PartyController.SwitchTo(currentPlayer, refreshCombatUi: false, showMessage: false);
			int previousTaskCount = pending.Count;
			ChooseOptionForEventMethod.Invoke(synchronizer, new object[2] { currentPlayer, optionIndex });
			if (pending.Count > previousTaskCount)
			{
				await pending[pending.Count - 1];
			}
			EventModel currentEvent = synchronizer.GetEventForPlayer(currentPlayer);
			Player nextPlayer = ((!currentEvent.IsFinished) ? currentPlayer : (FindNextUnfinishedPlayer(synchronizer, players, currentPlayer) ?? players[0]));
			EventModel nextEvent = synchronizer.GetEventForPlayer(nextPlayer);
			PartyController.SwitchTo(nextPlayer, refreshCombatUi: false, showMessage: false);
			RebindIndependentRoom(eventRoom, nextEvent);
			if (!nextEvent.IsFinished)
			{
				ModLog.Info($"{displayedEventName(nextEvent)} choice passed to local party member {nextPlayer.NetId}.", 1);
			}
		}
		catch (Exception ex2)
		{
			ModLog.Error($"Sequential independent event choice failed: {ex2}", 1);
			RebindIndependentRoom(eventRoom, synchronizer.GetEventForPlayer(currentPlayer));
		}
		finally
		{
			Volatile.Write(ref _choiceSequenceInProgress, 0);
		}
	}

	private static Player? FindNextUnfinishedPlayer(EventSynchronizer synchronizer, IReadOnlyList<Player> players, Player currentPlayer)
	{
		int num = players.ToList().FindIndex((Player player) => player == currentPlayer);
		for (int i = 1; i <= players.Count; i++)
		{
			Player val = players[(num + i) % players.Count];
			if (!val.Creature.IsDead && !synchronizer.GetEventForPlayer(val).IsFinished)
			{
				return val;
			}
		}
		return null;
	}

	/// <summary>
	/// 切人时调用：如果当前事件房间里显示的是**别人**那一份事件，换成新操控者自己的。
	/// 非共享事件每人一份 EventModel（<c>EventSynchronizer.GetEventForPlayer</c>），
	/// 房间节点是进房那一刻绑死的，所以只能就地重绑（标题/描述/选项/信号）。
	/// </summary>
	internal static void ShowEventFor(Player player)
	{
		if (!PartyController.Active)
		{
			return;
		}
		try
		{
			RunState? runState = PartyController.RunState;
			if (runState == null || runState.CurrentRoom is not EventRoom)
			{
				return;
			}
			NEventRoom? eventRoom = NEventRoom.Instance;
			EventSynchronizer? synchronizer = RunManager.Instance?.EventSynchronizer;
			if (eventRoom == null || synchronizer == null || !GodotObject.IsInstanceValid(eventRoom))
			{
				return;
			}
			if (Volatile.Read(ref _choiceSequenceInProgress) != 0)
			{
				return;
			}
			// Shared voting owns one native layout and its in-flight animation for the whole party.
            // Rebinding a clone here destroys the vote container still used by the native tween.
            if (synchronizer.IsShared) return;
            EventModel target = synchronizer.GetEventForPlayer(player);
			if (target == null || EventRoomModelField.GetValue(eventRoom) == target)
			{
				return;
			}
			RebindIndependentRoom(eventRoom, target);
			ModLog.Info($"Event: showing {displayedEventName(target)} for member {player.NetId}.", 1);
		}
		catch (Exception ex)
		{
			ModLog.Warn("Event: could not show the new member's own event: " + ex.Message, 1);
		}
	}

	/// <summary>
	/// 共享事件：本机投完票之后，把"本机"换成下一位还没投票的队员（不代投、不改票）。
	/// 原版在所有人投完之后自己选票并作用于全队。
	/// </summary>
	internal static void AfterSharedVote(EventSynchronizer synchronizer)
	{
		if (!PartyController.Active)
		{
			return;
		}
		try
		{
			if (!synchronizer.IsShared)
			{
				return;
			}
			RunState? runState = PartyController.RunState;
			if (runState == null || PlayerVotesField.GetValue(synchronizer) is not IList votes)
			{
				return;
			}
			Player? next = null;
			for (int i = 0; i < runState.Players.Count && i < votes.Count; i++)
			{
				Player player = runState.Players[i];
				if (player.Creature.IsDead || player.NetId == LocalContext.NetId.GetValueOrDefault())
				{
					continue;
				}
				if (votes[i] == null)
				{
					next = player;
					break;
				}
			}
			if (next == null)
			{
				return; // 全队都投过了，交给原版
			}
			// Local player ids are rewritten only after SwitchTo accepts the hand-off.
			ModLog.Info($"Event: shared vote handed to member {next.NetId}.", 1);
			PartyController.SwitchTo(next, refreshCombatUi: false, showMessage: true);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Event: could not hand the shared vote over: {ex.Message}", 1);
		}
	}

	private static void DetachRoomBindings(NEventRoom eventRoom, EventModel eventModel)
	{
		eventModel.StateChanged -= CreateStateChangedHandler(eventRoom);
		eventModel.EnteringEventCombat -= CreateEnteringCombatHandler(eventRoom);
		DetachOptionBindings(eventRoom);
	}

	private static void DetachOptionBindings(NEventRoom eventRoom)
	{
		List<EventOption>? list = (List<EventOption>?)ConnectedOptionsField.GetValue(eventRoom);
		if (list == null)
		{
			return;
		}
		Func<EventOption, Task> func = CreateBeforeChosenHandler(eventRoom);
		foreach (EventOption item in list)
		{
			item.BeforeChosen -= func;
		}
		list.Clear();
	}

	private static void RebindIndependentRoom(NEventRoom eventRoom, EventModel eventModel)
	{
		if (EventRoomModelField.GetValue(eventRoom) is EventModel previous)
		{
			DetachRoomBindings(eventRoom, previous);
		}
		NEventLayout? layout = eventRoom.Layout;
		if (layout == null)
		{
			throw new InvalidOperationException("Ancient event room has no event layout.");
		}
		EventRoomModelField.SetValue(eventRoom, eventModel);
		EventLayoutModelField.SetValue(layout, eventModel);
		eventModel.StateChanged += CreateStateChangedHandler(eventRoom);
		eventModel.EnteringEventCombat += CreateEnteringCombatHandler(eventRoom);
		SetTitleMethod.Invoke(eventRoom, new object[1] { eventModel.Title });
		object? description = GetDescriptionOrFallbackMethod.Invoke(eventRoom, null);
		SetDescriptionMethod.Invoke(eventRoom, new object?[1] { description });
		if (layout is NAncientEventLayout ancientLayout)
		{
			ancientLayout.ClearDialogue();
		}
		SetOptionsMethod.Invoke(eventRoom, new object[1] { eventModel });
	}

	private static string displayedEventName(EventModel eventModel)
	{
		return ((object)eventModel).GetType().Name;
	}

	private static Action<EventModel> CreateStateChangedHandler(NEventRoom eventRoom)
	{
		return (Action<EventModel>)RefreshEventStateMethod.CreateDelegate(typeof(Action<EventModel>), eventRoom);
	}

	private static Action CreateEnteringCombatHandler(NEventRoom eventRoom)
	{
		return (Action)OnEnteringEventCombatMethod.CreateDelegate(typeof(Action), eventRoom);
	}

	private static Func<EventOption, Task> CreateBeforeChosenHandler(NEventRoom eventRoom)
	{
		return (Func<EventOption, Task>)BeforeOptionChosenMethod.CreateDelegate(typeof(Func<EventOption, Task>), eventRoom);
	}
}

/// <summary>
/// 共享事件投票之后：把本机换成下一位还没投票的队员（原版在全票后自己结算）。
/// </summary>
[HarmonyPatch(typeof(EventSynchronizer), "ChooseLocalOption")]
internal static class LocalPartySharedEventVotePatch
{
	[HarmonyPostfix]
	private static void Postfix(EventSynchronizer __instance)
	{
		LeaderEventChoicePatch.AfterSharedVote(__instance);
	}
}
