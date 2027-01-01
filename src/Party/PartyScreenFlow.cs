using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace OnePersonManyCharacters;

// 界面必须"按人独立"，不能谁开了就跟着谁走。
//
// 原版联机里每个玩家各有一块屏幕：A 打开地图不影响 B 的界面。我们是单进程，
// 只有一套屏幕栈（<c>NMapScreen.Instance</c> 这类全局单例），于是"谁开的界面"这件事
// 本来没有记录 —— 切到另一个人，他会直接继承上一个人的界面：
//   · P2 打开地图 → 切到 P1，P1 也在地图上；P1 关掉，P2 那边就没了；
//   · 更糟的是地图投票：<c>MapSelectionSynchronizer.PlayerVotedForMapCoord</c> 要求
//     <c>_votes.All(p => p.HasValue)</c> 才会 MoveToMapCoord —— 谁的界面被吞掉、
//     谁的票没投出去，整队就卡着不动（用户实测"P2 卡在…"）。
//
// 处理：按玩家记账"他名下的哪个界面是开着的"，切人时把不属于新操控者的界面收掉、
// 属于他的补回来。不伪造任何界面状态，只调用原版公开的 Open/Close。
internal static class PartyScreenFlow
{
	private static readonly HashSet<ulong> MapOpenFor = new HashSet<ulong>();

	private static bool _moving;

	internal static void Reset()
	{
		MapOpenFor.Clear();
		_moving = false;
	}

	/// <summary>
	/// 原版 <c>NMapScreen.Open</c> 之后调用：这张地图记在当前操控者名下。
	/// </summary>
	internal static void MapOpened()
	{
		if (!PartyController.Active || _moving)
		{
			return;
		}
		if (LocalContext.NetId.HasValue)
		{
			MapOpenFor.Add(LocalContext.NetId.Value);
		}
	}

	/// <summary>
	/// 原版 <c>NMapScreen.Close</c> 之后调用：关掉的是哪个人的地图。
	/// 用"当前操控者"而不是"最后一次打开的人"：切人时我们会主动关掉上一个人的地图，
	/// 那时 LocalContext 已经是新操控者了 —— 所以关的时候按 <see cref="ClosingFor"/> 记账。
	/// </summary>
	internal static void MapClosed()
	{
		if (!PartyController.Active || _moving)
		{
			return;
		}
		ulong? owner = ClosingFor ?? LocalContext.NetId;
		if (owner.HasValue)
		{
			MapOpenFor.Remove(owner.Value);
		}
	}

	/// <summary>
	/// 我们主动替某个人关地图时先写在这里，Close 的 postfix 就能记到正确的人头上。
	/// </summary>
	private static ulong? ClosingFor { get; set; }

	internal static void OnLocalPlayerChanged(Player next)
	{
		if (!PartyController.Active)
		{
			return;
		}
		try
		{
			SyncMapScreen(next);
			// 事件房间是进房时绑死一份 EventModel 的：切到别人要换成他自己那一份，
			// 否则"P1 看到的是 P1 的事件，切到 P2 还是 P1 的"。
			LeaderEventChoicePatch.ShowEventFor(next);
			// 牌库/抽牌堆/弃牌堆这类"看牌"界面是 capstone 全屏页，打开时按当前本机的牌堆取内容。
			// 换人后还留着就等于替别人看牌（同一性）：直接按原版 Back 键的同一条路径关掉。
			CloseCapstoneScreen();
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not move the open screen over to the new member: {ex.Message}", 1);
		}
	}

	private static void SyncMapScreen(Player next)
	{
		NMapScreen? map = NMapScreen.Instance;
		if (map == null || !GodotObject.IsInstanceValid(map))
		{
			return;
		}
        // A retained map flag must never cover a member's still-unconfirmed reward screen.
        if (PartyRewardsFlow.PendingSetFor(next) != null)
        {
            MapOpenFor.Remove(next.NetId);
            if (map.IsOpen) map.Close();
            return;
        }
        bool belongsToNext = MapOpenFor.Contains(next.NetId);
		if (map.IsOpen && !belongsToNext)
		{
			// 这是上一个人的地图：收掉。收的时候不能让它落到新操控者名下。
			ClosingFor = FindOwnerOfOpenMap(next.NetId);
			try
			{
				map.Close();
			}
			finally
			{
				ClosingFor = null;
			}
			ModLog.Info($"Screen: closed the map that belonged to another member before handing control to {next.NetId}.", 1);
		}
		else if (!map.IsOpen && belongsToNext)
		{
			_moving = true;
			try
			{
				map.Open(isOpenedFromTopBar: true);
			}
			finally
			{
				_moving = false;
			}
			ModLog.Info($"Screen: reopened member {next.NetId}'s own map screen.", 1);
		}
	}

	private static ulong? FindOwnerOfOpenMap(ulong except)
	{
		foreach (ulong id in MapOpenFor)
		{
			if (id != except)
			{
				return id;
			}
		}
		return null;
	}

	/// <summary>
	/// 牌库 / 抽牌堆 / 弃牌堆 / 消耗堆这类"看牌"界面是 capstone 全屏页
	/// （<c>NCardsViewScreen : ICapstoneScreen</c>），打开时按当时"本机是谁"的牌堆取内容。
	/// 换人后还开着就等于替别人看牌，所以按原版返回键的同一条路径（<c>NCapstoneContainer.Close()</c>）关掉。
	/// </summary>
	private static void CloseCapstoneScreen()
	{
		try
		{
			NCapstoneContainer? container = NCapstoneContainer.Instance;
			if (container == null || !GodotObject.IsInstanceValid(container) || !container.InUse)
			{
				return;
			}
			container.Close();
			ModLog.Info("Screen: closed the open card-view screen so it doesn't show another member's cards.", 1);
		}
		catch (Exception ex)
		{
			ModLog.Warn("Screen: could not close the open card-view screen: " + ex.Message, 1);
		}
	}
}

// 地图界面的开关记到"当前操控者"名下：原版这两个方法本身不带玩家信息，
// 我们只在它们之后补一条归属记录，不改原版行为。
[HarmonyPatch(typeof(NMapScreen), "Open")]
internal static class LocalPartyMapScreenOpenPatch
{
	[HarmonyPostfix]
	private static void Postfix()
	{
		PartyScreenFlow.MapOpened();
	}
}

[HarmonyPatch(typeof(NMapScreen), "Close")]
internal static class LocalPartyMapScreenClosePatch
{
	[HarmonyPostfix]
	private static void Postfix()
	{
		PartyScreenFlow.MapClosed();
	}
}
