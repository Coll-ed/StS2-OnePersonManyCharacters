using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace OnePersonManyCharacters;

// ===== 选人：v0.11.7 的写法（已回退到 2026-11-29 23:42 的状态）=====
// 原版 NCharacterSelectScreen.SelectCharacter 结尾是 _lobby.SetLocalCharacter(character)，
// 只认本机玩家。这里让原版照常跑（面板/背景动画都在），跑完后把这张卡写给"编辑对象"，
// 再把本机玩家改回点击前的角色。
//
// 具体逻辑在 PartyCharacterAssign（屏幕类型无关）：恐惧模式的 NDreadScreen 是同一个界面的复制品，
// 走的是另一套补丁（PartyDreadCharacterAssignPatch），共用同一份实现。
//
// 已知遗留：点卡片的那一瞬本机玩家会被改成这张卡（随后立即改回），
// 表现是"给 P2 选人时 P1 也会跟着闪一下"。这份回退是为了先回到一个干净基线。
[HarmonyPatch(typeof(NCharacterSelectScreen), "SelectCharacter")]
internal static class LocalPartyCharacterAssignPatch
{
	[HarmonyPrefix]
	private static void Prefix(NCharacterSelectScreen __instance, NCharacterSelectButton charSelectButton)
	{
		if (LocalPartyRoom.IsActive)
		{
			PartyCharacterAssign.BeforeAssign();
		}
	}

	[HarmonyPostfix]
	private static void Postfix(NCharacterSelectScreen __instance, NCharacterSelectButton charSelectButton)
	{
		if (LocalPartyRoom.IsActive)
		{
			PartyCharacterAssign.AfterAssign(__instance, charSelectButton);
		}
	}
}

// 房间里的成员行：点一下 = 把这个人设成"正在编辑"。行本身是原版节点，我们只加鼠标输入和高亮。
//
// 绑定放在 Prefix（原版 _Ready 之前）：原版 _Ready 里要读平台昵称/职业标题，
// 万一它对某个"假玩家 id"抛异常，Postfix 就不会执行 —— 那一行会既空白又点不动。
[HarmonyPatch(typeof(NRemoteLobbyPlayer), "_Ready")]
internal static class LocalPartyRowClickPatch
{
	[HarmonyPrefix]
	private static void Prefix(NRemoteLobbyPlayer __instance) => BindRow(__instance);

	internal static void BindRow(NRemoteLobbyPlayer __instance)
	{
		if (!LocalPartyRoom.IsActive || !GodotObject.IsInstanceValid(__instance))
		{
			return;
		}
		Control row = __instance;
		if (row.HasMeta("LocalPartyRowBound"))
		{
			return;
		}
		row.SetMeta("LocalPartyRowBound", Variant.From(true));
		ulong playerId = __instance.PlayerId;
		row.MouseFilter = Control.MouseFilterEnum.Stop;
		row.TooltipText = LocalPartyRoom.Lobby?.LobbyListener is MegaCrit.Sts2.Core.Nodes.Screens.DailyRun.NDailyRunScreen
			? "点击切换准备对象，职业由每日挑战指定" : $"点击：接下来选的角色给 id={playerId}";
		row.GuiInput += delegate (InputEvent evt)
		{
			if (evt is not InputEventMouseButton button || !button.Pressed || button.ButtonIndex != MouseButton.Left)
			{
				return;
			}
			try
			{
				LocalPartyRoom.SetEditTarget(playerId);
				LocalPartyRoom.RefreshRowHighlights(row);
				row.AcceptEvent();
				ModLog.Info($"Edit target → id={playerId}. {LocalPartyRoom.DescribeRows()}", 1);
			}
			catch (Exception ex)
			{
				ModLog.Error($"Switching the edit target failed: {ex}", 1);
			}
		};
		row.Modulate = LocalPartyRoom.EditTargetNetId == playerId
			? LocalPartyRoom.EditTargetTint
			: Colors.White;
	}
}

// 拿到当前的角色选择界面（切换编辑对象时把网格跳到对应职业）
[HarmonyPatch(typeof(NCharacterSelectScreen), "OnSubmenuOpened")]
internal static class LocalPartyScreenBindPatch
{
	[HarmonyPostfix]
	private static void Postfix(NCharacterSelectScreen __instance)
	{
		if (!LocalPartyRoom.IsLocalRoom)
		{
			return;
		}
		LocalPartyRoom.BindScreen(__instance);
	}
}

// 「准备」照原版，只是把"本机玩家"换成当前编辑对象
[HarmonyPatch(typeof(StartRunLobby), "SetReady")]
internal static class LocalPartySetReadyPatch
{
	[HarmonyPrefix]
	private static bool Prefix(StartRunLobby __instance, bool ready)
	{
		if (!LocalPartyRoom.IsActive || !ReferenceEquals(__instance, LocalPartyRoom.Lobby))
		{
			return true;
		}
		StartRunLobbyPlayer? target = LocalPartyRoom.GetEditTarget(__instance);
		if (target == null || target.Value.id == __instance.LocalPlayer.id)
		{
			return true;
		}
		LocalPartyRoom.SetReadyFor(__instance, target.Value.id, ready);
		return false;
	}
}

// 原版 OnEmbarkPressed 点完准备会把角色网格和返回键 Disable、只留「取消准备」。
// 本地小队是一块屏给多个角色准备，禁用了就没法接着选下一个人，所以原版照常跑完后把界面恢复。
// 具体恢复逻辑在 PartyCharSelect.RestoreAfterReady（屏幕类型无关，恐惧模式共用）。
[HarmonyPatch(typeof(NCharacterSelectScreen), "OnEmbarkPressed")]
internal static class LocalPartyEmbarkPatch
{
	// 切换编辑对象后要把「准备(确认)」按钮唤回来：
	// 原版 OnEmbarkPressed 会 Disable() 它，而切到"已经准备好的角色"时
	// SelectCharacterButton → button.Select() 会因为 _isSelected 已经是 true 而直接返回，
	// 于是没人再 Enable 它 —— 表现就是"切回房主后准备按钮不见了，得再点一下角色卡"。
	internal static void RefreshEmbarkState(Node? screen)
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
			var field = screen is MegaCrit.Sts2.Core.Nodes.Screens.CustomRun.NCustomRunScreen
				? "_confirmButton" : "_embarkButton";
			if (AccessTools.Field(screen.GetType(), field)?.GetValue(screen) is not NButton embark)
			{
				return;
			}
			StartRunLobbyPlayer? target = LocalPartyRoom.GetEditTarget(lobby);
			if (target == null)
			{
				return;
			}
			if (LocalPartyRoom.IsReady(lobby, target.Value.id))
			{
				embark.Disable();
			}
			else
			{
				embark.Enable();
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not refresh the ready button: {ex.Message}", 1);
		}
	}

	[HarmonyPostfix]
	private static void Postfix(NCharacterSelectScreen __instance)
	{
		if (LocalPartyRoom.IsActive)
		{
			PartyCharSelect.RestoreAfterReady(__instance);
		}
	}
}
