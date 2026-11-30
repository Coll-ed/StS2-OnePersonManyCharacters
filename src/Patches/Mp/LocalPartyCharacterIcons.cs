using System;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace OnePersonManyCharacters;

/// <summary>
/// 选人界面的"谁选了这张卡"图标（`%PlayerIconContainer`）由 <c>NCharacterSelectButton.RefreshPlayerIcons</c> 画：
///   <c>数量 = _remoteSelectedPlayers.Count + (_isSelected ? 1 : 0)</c>，本地那张是金色、别人那张是蓝色。
///
/// 问题出在 <c>_isSelected</c>：它**只由 Select()/Deselect() 改**，原版从不回读 lobby。
/// 而本地小队给"新加入的队员"选人时，走的是原版 <c>SelectCharacter</c>（本机先被改成这张卡，驱动面板/背景动画），
/// 我们的 postfix 紧接着把本机职业改回原来的 —— 数据对了，但那张卡的 <c>_isSelected</c> 还是 true，
/// 于是界面上同时出现"金色(我) + 蓝色(被指派的人)"，看起来就像"房主跟着一起选了"。
///
/// 这里只做一件事：把每张卡的 <c>_isSelected</c> 按 lobby 里的真值同步回来，再让原版自己重画图标。
/// 不伪造任何数据、不改原版逻辑，也不触发 SelectCharacter（那会再跑一遍面板动画）。
/// </summary>
internal static class LocalPartyCharacterIcons
{
	private static readonly FieldInfo SelectedField = AccessTools.Field(typeof(NCharacterSelectButton), "_isSelected");

	// 字段名在所有选人屏幕上一致（标准 / 恐惧 / 疾速 / 自定义），按屏幕实际类型取

	private static readonly MethodInfo RefreshStateMethod = AccessTools.Method(typeof(NCharacterSelectButton), "RefreshState", (Type[])null, (Type[])null);

	internal static void SyncSelection(Node? screen, StartRunLobby lobby)
	{
		if (screen == null || !GodotObject.IsInstanceValid(screen) || SelectedField == null)
		{
			return;
		}
		try
		{
			if (AccessTools.Field(screen.GetType(), "_charButtonContainer")?.GetValue(screen) is not Control container || !GodotObject.IsInstanceValid(container))
			{
				return;
			}
			ModelId localCharacterId = lobby.LocalPlayer.character?.Id ?? ModelId.none;
			int fixedCount = 0;
			foreach (Node child in container.GetChildren(false))
			{
				if (child is not NCharacterSelectButton button || !GodotObject.IsInstanceValid(button))
				{
					continue;
				}
				CharacterModel? character = button.Character;
				bool truth = character != null && localCharacterId != ModelId.none && character.Id == localCharacterId;
				if (button.IsSelected == truth)
				{
					continue;
				}
				// 直接改标记（置 true 时不能走 Select()，那会重新跑 SelectCharacter 把指派目标又改掉）
				SelectedField.SetValue(button, truth);
				fixedCount++;
				// 只重画"变成选中"的那张（本机自己原本职业的卡）。
				// 被点的那张（变成不选中）不需要我们重画：原版 Select() 在 SelectCharacter 返回后
				// 自己会 RefreshState 一次，那时我们的标记已经改好了，画出来就是对的。
				// —— 少一次整卡重绘 = 少一轮第三方 mod 的 per-card 钩子（日志里 necrobinderHpWear
				//    每次重绘要刷十几行、还要读 Spine atlas，一次点击刷两次就是白卡一下）。
				if (truth)
				{
					RefreshStateMethod?.Invoke(button, null);
				}
			}
			if (fixedCount > 0)
			{
				ModLog.Info($"Character select: corrected the \"who picked this card\" icons on {fixedCount} card(s) after assigning {localCharacterId.Entry}.", 1);
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn("Character select: could not correct the player icons: " + ex.Message, 1);
		}
	}
}
