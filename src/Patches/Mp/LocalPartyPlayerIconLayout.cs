using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace OnePersonManyCharacters;

// 原版角色卡上的"谁选了这个角色"图标位（`%PlayerIconContainer`，普通 Control）
// 只按人数增删子节点、不做排布 —— 它假设同一职业不会被两个人选（原版多人禁止重复职业）。
// 本地小队允许同职业，于是两张图标会叠在同一个点上。
//
// 这里只做一件事：子节点多于 1 个时横向摊开一点。不改原版逻辑、不新增控件。
[HarmonyPatch(typeof(NCharacterSelectButton), "RefreshPlayerIcons")]
internal static class LocalPartyPlayerIconLayoutPatch
{
	private const float Spacing = 14f;
	private const float IconScale = 0.7f;

	[HarmonyPostfix]
	private static void Postfix(NCharacterSelectButton __instance)
	{
		if (!LocalPartyRoom.IsLocalRoom || !GodotObject.IsInstanceValid(__instance))
		{
			return;
		}
		try
		{
			Control? container = __instance.GetNodeOrNull<Control>("%PlayerIconContainer");
			if (container == null)
			{
				return;
			}
			int count = container.GetChildCount(false);
			if (count <= 1)
			{
				return;
			}
			float startX = -((count - 1) * Spacing) * 0.5f;
			for (int i = 0; i < count; i++)
			{
				if (container.GetChild(i, false) is not Control icon || !GodotObject.IsInstanceValid(icon))
				{
					continue;
				}
				icon.Position = new Vector2(startX + i * Spacing, icon.Position.Y);
				icon.Scale = new Vector2(IconScale, IconScale);
				icon.PivotOffset = icon.Size * 0.5f;
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not lay out the player icons on a character card: {ex.Message}", 1);
		}
	}
}
