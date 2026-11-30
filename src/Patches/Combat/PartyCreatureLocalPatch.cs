using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 队员不是"远端玩家"。
//
// 原版 NCreature._Ready（0.114 反编译，MegaCrit.Sts2.Core.Nodes.Combat.NCreature）：
//
//     bool flag  = Entity.PetOwner != null && !LocalContext.IsMe(Entity.PetOwner);
//     bool flag2 = Entity.IsPlayer && !LocalContext.IsMe(Entity);
//     _isRemotePlayerOrPet = flag2 || flag;
//     if (_isRemotePlayerOrPet) { _stateDisplay.HideImmediately(); }   // 血条直接藏起来
//
// 联机时这是对的：别人的血条不该常驻，悬停/头像条上看就行。而且 OnFocus 里还有一句
//     NCombatRoom.Instance?.GetCreatureNode(me?.Creature)?.SetRemotePlayerFocused(remotePlayerFocused: true)
// → SetRemotePlayerFocused(true) 做的是 _stateDisplay.AnimateOut()，也就是**把本机玩家的血条藏掉**
// （原版靠这个保证屏幕上同一时刻只有一条血条）。
//
// 我们是"一个人操控全队"，队员从来不是别人。上面两段就变成用户实测到的两件事：
//   · P2 的血条被藏起来，鼠标晃过去才回来；
//   · 悬停 P2 时，反而是 P1（本机）的血条消失。
//
// 处理：对局内所有队员（以及队员的宠物）的 creature 节点都按"本机玩家"对待 ——
// 清掉 _isRemotePlayerOrPet，让 _Ready 末尾那条 AnimateIn 生效。之后 OnFocus/OnUnfocus、
// StartReviveAnim、AnimateInStateDisplayForCombatStart 全部自动走本机分支，不需要逐个方法改。
internal static class PartyCreatureLocal
{
	private static readonly FieldInfo RemotePlayerOrPetField = AccessTools.Field(typeof(NCreature), "_isRemotePlayerOrPet")
		?? throw new MissingFieldException(typeof(NCreature).FullName, "_isRemotePlayerOrPet");

	// UpdateInteractability 用到的两个私有状态；原版就在这个类里，没有公开出口。
	private static readonly FieldInfo InteractionAllowedField = AccessTools.Field(typeof(NCreature), "_interactionAllowed")
		?? throw new MissingFieldException(typeof(NCreature).FullName, "_interactionAllowed");

	private static readonly FieldInfo InteractionAllowedBecauseAliveField = AccessTools.Field(typeof(NCreature), "_interactionAllowedBecauseAlive")
		?? throw new MissingFieldException(typeof(NCreature).FullName, "_interactionAllowedBecauseAlive");

	private static readonly MethodInfo SetIsInteractableInternalMethod = AccessTools.Method(typeof(NCreature), "SetIsInteractableInternal", new Type[2]
	{
		typeof(bool),
		typeof(bool)
	}) ?? throw new MissingMethodException(typeof(NCreature).FullName, "SetIsInteractableInternal");

	internal static bool IsPartyMember(Player? player)
	{
		if (player == null || !PartyController.Active)
		{
			return false;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null)
		{
			return false;
		}
		IReadOnlyList<Player> players = runState.Players;
		for (int i = 0; i < players.Count; i++)
		{
			if (ReferenceEquals(players[i], player))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 队员本人，或队员的宠物（宠物在界面上也属于"我"：血条、可选中、悬停说明）。
	/// </summary>
	internal static bool IsPartyMember(Creature? creature)
	{
		if (creature == null)
		{
			return false;
		}
		return IsPartyMember(creature.Player) || IsPartyMember(creature.PetOwner);
	}

	internal static void MakeLocal(NCreature node)
	{
		if (node == null || !GodotObject.IsInstanceValid(node))
		{
			return;
		}
		if (!IsPartyMember(node.Entity))
		{
			return;
		}
		try
		{
			RemotePlayerOrPetField.SetValue(node, false);
			if (!node.Entity.IsDead)
			{
				// 原版刚刚 HideImmediately() 过，这里补上"本地玩家"那次入场动画。
				node.AnimateInStateDisplayForCombatStart();
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Failed to treat a party creature as the local player: {ex.Message}", 1);
		}
	}

	/// <summary>
	/// 返回 true = 交回原版；false = 已经按"队员的宠物也算本机宠物"处理过了。
	/// 原版条件（逐字）：
	///   if (Entity.Monster != null &amp;&amp; !Entity.Monster.IsInteractable)      → 关
	///   else if (Entity.IsPet &amp;&amp; !LocalContext.IsMe(Entity.PetOwner))       → 关   ← 这一条对队员的宠物永远成立
	///   else if (!_interactionAllowed || !_interactionAllowedBecauseAlive)  → 关
	///   else                                                              → 开
	/// 只放宽第二条：主人是不是"本机"不影响我们（全队都由本机操控）。
	/// </summary>
	internal static bool OverrideInteractability(NCreature node, bool changeVisibilityImmediately)
	{
		if (node == null || !GodotObject.IsInstanceValid(node))
		{
			return true;
		}
		Creature entity = node.Entity;
		if (entity == null || entity.Player != null || !IsPartyMember(entity.PetOwner))
		{
			return true;
		}
		try
		{
			MonsterModel? monster = entity.Monster;
			bool monsterBlocks = monster != null && !monster.IsInteractable;
			bool allowed = (bool)(InteractionAllowedField.GetValue(node) ?? false);
			bool alive = (bool)(InteractionAllowedBecauseAliveField.GetValue(node) ?? false);
			SetIsInteractableInternalMethod.Invoke(node, new object[2]
			{
				!monsterBlocks && allowed && alive,
				changeVisibilityImmediately
			});
			return false;
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Failed to keep a party pet interactable: {ex.Message}", 1);
			return true;
		}
	}
}

[HarmonyPatch(typeof(NCreature), "_Ready")]
internal static class LocalPartyCreatureLocalPatch
{
	[HarmonyPostfix]
	private static void Postfix(NCreature __instance)
	{
		PartyCreatureLocal.MakeLocal(__instance);
	}
}

[HarmonyPatch(typeof(NCreature), "UpdateInteractability")]
internal static class LocalPartyPetInteractablePatch
{
	[HarmonyPrefix]
	private static bool Prefix(NCreature __instance, bool changeVisibilityImmediately)
	{
		return PartyCreatureLocal.OverrideInteractability(__instance, changeVisibilityImmediately);
	}
}
