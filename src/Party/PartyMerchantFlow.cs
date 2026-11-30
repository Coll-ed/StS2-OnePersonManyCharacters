using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
/// 商店："一个人买完就轮到下一个"。
/// 原版 <c>NMerchantRoom.OnProceedButtonReleased</c> 直接 <c>RunManager.Proceed()</c>（离开商店）。
/// 一个人在控 N 个角色时，那一下应该是"我买完了，换下一个买"，
/// 全员都按过才算逛完、才真的走原版离开。
/// 库存/金币的界面切换本来就在 <see cref="MerchantUiRebinder"/> 里（切人时自动换）。
/// </summary>
internal static class PartyMerchantFlow
{
	private static readonly HashSet<ulong> Shopped = new HashSet<ulong>();

	private static MerchantRoom? _room;

	internal static void Reset()
	{
		Shopped.Clear();
		_room = null;
	}

	/// <summary>
	/// 返回 true 表示"我们处理了这次「继续」"（别离开商店），false 表示放给原版。
	/// </summary>
	internal static bool TryAdvance()
	{
		if (!PartyController.Active)
		{
			return false;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null || runState.CurrentRoom is not MerchantRoom room)
		{
			// 取证：这条日志能回答"补丁到底有没有进到商店分支"
			ModLog.Info($"Merchant: proceed pressed but not in a shop (active={PartyController.Active}, room={runState?.CurrentRoom?.GetType().Name ?? "null"}).", 1);
			return false;
		}
		if (!ReferenceEquals(room, _room))
		{
			_room = room;
			Shopped.Clear();
		}
		Shopped.Add(LocalContext.NetId.GetValueOrDefault());
		Player? next = runState.Players.FirstOrDefault((Player p) => !p.Creature.IsDead && !Shopped.Contains(p.NetId));
		ModLog.Info($"Merchant: proceed by {LocalContext.NetId.GetValueOrDefault()}, shopped=[{string.Join(",", Shopped)}], next={next?.NetId.ToString() ?? "none"}.", 1);
		if (next == null)
		{
			// 全员买完：交回原版，让 RunManager.Proceed() 正常离开
			Reset();
			return false;
		}
		PartyController.SwitchTo(next, false, true);
		if (LocalContext.NetId != next.NetId)
		{
			ModLog.Warn($"Could not switch to member {next.NetId} at the merchant; letting the room proceed.", 1);
			return false;
		}
		// 横幅只留 SwitchTo 里那一条：这里再补一条会让玩家看到 "P1: P1" 连弹两次
		// （用户 2026-11-30 02:05 日志 13006/13007 就是这么两行）。
		ModLog.Info($"Merchant: member {next.NetId} is next in the shop.", 1);
		return true;
	}
}

[HarmonyPatch(typeof(NMerchantRoom), "OnProceedButtonReleased")]
internal static class LocalPartyMerchantProceedPatch
{
	[HarmonyPrefix]
	private static bool Prefix()
	{
		return !PartyMerchantFlow.TryAdvance();
	}
}
