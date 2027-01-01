using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.Dread;
using MegaCrit.Sts2.Core.Nodes.Screens.Blitz;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

namespace OnePersonManyCharacters;

/// <summary>
/// 选人屏幕的共用部分。
///
/// 原版有四个屏幕摆的是同一套角色网格（<c>NCharacterSelectScreen</c> / <c>NDreadScreen</c> /
/// <c>NBlitzScreen</c> / <c>NCustomRunScreen</c>）。自定义的网格嵌套在 LeftContainer，
/// 确认按钮名为 _confirmButton。按实例字段读取，避免依赖某一张界面的节点路径。
/// 所以这里统一按 **Node + 反射** 取，不再按具体类写死 —— 之前只挂了 <c>NCharacterSelectScreen</c>，
/// 结果**恐惧模式（Dread）选人界面**里点角色卡不会指派给"当前编辑对象"、
/// 点了准备之后网格还被原来的逻辑锁死，表现就是"切不了玩家"。
/// </summary>
internal static class PartyCharSelect
{
	private static FieldInfo? Field(object? screen, string name)
	{
		return (screen == null) ? null : AccessTools.Field(screen.GetType(), name);
	}

	internal static IEnumerable<MethodBase> AdditionalScreens(string method)
	{
		foreach (var screen in new[] { typeof(NDreadScreen), typeof(NBlitzScreen), typeof(NCustomRunScreen) })
			yield return AccessTools.Method(screen, method);
	}

	internal static NRemoteLobbyPlayerContainer? PlayerRows(Node? screen)
	{
		if (screen == null || !GodotObject.IsInstanceValid(screen)) return null;
		return Field(screen, "_remotePlayerContainer")?.GetValue(screen) as NRemoteLobbyPlayerContainer;
	}

	internal static bool OwnsScreen(Node screen) =>
		LocalPartyRoom.IsActive && ReferenceEquals(Field(screen, "_lobby")?.GetValue(screen), LocalPartyRoom.Lobby);

	internal static Control? Container(Node? screen)
	{
		if (screen is MegaCrit.Sts2.Core.Nodes.Screens.DailyRun.NDailyRunScreen) return null;
		return Field(screen, "_charButtonContainer")?.GetValue(screen) as Control;
	}

	internal static IEnumerable<NCharacterSelectButton> Buttons(Node? screen)
	{
		Control? container = Container(screen);
		if (container == null || !GodotObject.IsInstanceValid(container))
		{
			yield break;
		}
		foreach (Node child in container.GetChildren(false))
		{
			if (child is NCharacterSelectButton button && GodotObject.IsInstanceValid(button))
			{
				yield return button;
			}
		}
	}

	/// <summary>
	/// 原版 <c>OnEmbarkPressed</c> 跑完会把角色网格、返回键都 Disable，只留「取消准备」。
	/// 本地小队是"一块屏给多个角色准备"，禁用了就没法接着选下一个人 —— 所以原版跑完立刻恢复。
	/// </summary>
	internal static void RestoreAfterReady(Node? screen)
	{
		if (screen == null || !GodotObject.IsInstanceValid(screen))
		{
			return;
		}
		StartRunLobby? lobby = LocalPartyRoom.Lobby;
		if (lobby == null)
		{
			return;
		}
		try
		{
			if (lobby.IsAboutToBeginGame())
			{
				return;
			}
			foreach (NCharacterSelectButton button in Buttons(screen))
			{
				if (!button.IsLocked)
				{
					button.Enable();
				}
			}
			if (Field(screen, "_backButton")?.GetValue(screen) is NButton back)
			{
				back.Enable();
			}
			if (Field(screen, "_readyAndWaitingContainer")?.GetValue(screen) is Control waiting)
			{
				waiting.Visible = false;
			}
			if (Field(screen, "_unreadyButton")?.GetValue(screen) is NButton unready)
			{
				unready.Disable();
			}
			LocalPartyEmbarkPatch.RefreshEmbarkState(screen);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not restore the character grid after ready: {ex.Message}", 1);
		}
	}
}

/// <summary>
/// 「点角色卡 = 把这张卡指派给当前编辑对象」的共用实现，屏幕类型无关。
///
/// 原版 <c>SelectCharacter</c> 结尾是 <c>_lobby.SetLocalCharacter(character)</c>，只认本机玩家。
/// 做法：让原版照常跑（面板/背景动画都在），跑完把这张卡写给"编辑对象"，再把本机玩家改回去。
/// </summary>
internal static class PartyCharacterAssign
{
	/// <summary>程序化选卡（<see cref="LocalPartyRoom.SelectCharacterButton"/>）时挡住"我们的写入"。</summary>
	internal static bool Suppress;

	private static CharacterModel? _savedLocalCharacter;

	internal static void BeforeAssign()
	{
		_savedLocalCharacter = LocalPartyRoom.Lobby?.LocalPlayer.character;
	}

	internal static void AfterAssign(Node screen, NCharacterSelectButton charSelectButton)
	{
		if (!LocalPartyRoom.IsActive)
		{
			return;
		}
		StartRunLobby? lobby = LocalPartyRoom.Lobby;
		if (lobby == null)
		{
			return;
		}
		CharacterModel? savedLocalCharacter = _savedLocalCharacter;
		// Suppress 只挡"我们的写入"，挡不住原版：程序化选卡时原版照样会改本机玩家，必须改回来
		if (Suppress || charSelectButton.Character == null || charSelectButton.IsLocked)
		{
			if (savedLocalCharacter != null)
			{
				LocalPartyRoom.ChangeCharacter(lobby, lobby.LocalPlayer.id, savedLocalCharacter);
			}
			return;
		}
		StartRunLobbyPlayer? target = LocalPartyRoom.GetEditTarget(lobby);
		if (target == null || target.Value.id == lobby.LocalPlayer.id)
		{
			return;
		}
		CharacterModel character = charSelectButton.Character;
		LocalPartyRoom.ChangeCharacter(lobby, target.Value.id, character);
		if (savedLocalCharacter != null)
		{
			LocalPartyRoom.ChangeCharacter(lobby, lobby.LocalPlayer.id, savedLocalCharacter);
		}
		// 原版把"本机选了哪张卡"记在按钮自己的 _isSelected 上（只由 Select/Deselect 改、从不回读 lobby），
		// 我们把本机职业改回原样后那张卡仍是 true —— 于是同时画出"我(金色) + 被指派的人(蓝色)"。
		LocalPartyCharacterIcons.SyncSelection(screen, lobby);
		// 改职业会触发原版 0.4s 抖动（每帧按快照写 Position，抖完不复位）—— 立刻停掉并重排
		LocalPartyRoom.CancelRowShakes();
		LocalPartyRoom.RequestRowRelayoutFromScreen("a character was assigned");
		ModLog.Info($"Assigned {character.Id.Entry} to local party member id={target.Value.id}.", 1);
	}
}

// 恐惧、疾速、自定义各有独立的选人、准备与界面生命周期。

[HarmonyPatch]
internal static class PartyModeCharacterAssignPatch
{
	private static IEnumerable<MethodBase> TargetMethods() => PartyCharSelect.AdditionalScreens("SelectCharacter");

	[HarmonyPrefix]
	private static void Prefix(Node __instance, NCharacterSelectButton charSelectButton)
	{
		if (PartyCharSelect.OwnsScreen(__instance))
		{
			PartyCharacterAssign.BeforeAssign();
		}
	}

	[HarmonyPostfix]
	private static void Postfix(Node __instance, NCharacterSelectButton charSelectButton)
	{
		if (PartyCharSelect.OwnsScreen(__instance))
		{
			PartyCharacterAssign.AfterAssign(__instance, charSelectButton);
		}
	}
}

[HarmonyPatch]
internal static class PartyModeScreenBindPatch
{
	private static IEnumerable<MethodBase> TargetMethods() => PartyCharSelect.AdditionalScreens("OnSubmenuOpened");

	[HarmonyPostfix]
	private static void Postfix(Node __instance)
	{
		if (!LocalPartyRoom.IsLocalRoom)
		{
			return;
		}
		if (AccessTools.Field(__instance.GetType(), "_lobby")?.GetValue(__instance) is not StartRunLobby lobby ||
			!ReferenceEquals(lobby.NetService, LocalPartyRoom.OwnedHost)) return;
		if (LocalPartyRoom.Lobby == null) LocalPartyRoom.Bind(lobby);
		LocalPartyRoom.BindScreen(__instance);
	}
}

[HarmonyPatch]
internal static class PartyModeEmbarkPatch
{
	private static IEnumerable<MethodBase> TargetMethods() => PartyCharSelect.AdditionalScreens("OnEmbarkPressed");

	[HarmonyPostfix]
	private static void Postfix(Node __instance)
	{
		if (PartyCharSelect.OwnsScreen(__instance))
		{
			PartyCharSelect.RestoreAfterReady(__instance);
		}
	}
}
