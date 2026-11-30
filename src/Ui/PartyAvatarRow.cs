using System;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 原版多人顶栏的「队友头像条」= 我们现成的切人 UI，不画任何新东西。
//
// 依据（0.114）：
//   NGlobalUi.Initialize → MultiplayerPlayerContainer.Initialize(runState)
//     · runState.Players.Count <= 1 就直接返回（单人局没有这一条）
//     · 否则先给 LocalContext.GetMe(runState) 建一格，再给其余玩家各建一格
//   NMultiplayerPlayerState.Hitbox（NButton）已由原版连了 Released；OnCreatureHovered/Unhovered
//   是它自己的高亮状态（不是一次性动画），所以"让当前操控者一直处于 hover 高亮"就是最贴原版的指示。
//
// 于是这一格做三件事：
//   1) 队伍 >1 人但头像条没建出来（单人局常见）→ 调一次原版 Initialize
//   2) 点头像（左键）→ 切到这个角色
//   3) 当前操控者保持高亮，其余取消
internal static class PartyAvatarRow
{
	private const string BoundMeta = "OPMCAvatarBound";

	private static ulong? _currentNetId;

	internal static void Ensure(RunState? runState)
	{
		if (runState == null)
		{
			return;
		}
		NMultiplayerPlayerStateContainer? container = Container();
		if (container == null || !GodotObject.IsInstanceValid(container))
		{
			return;
		}
		try
		{
			if (container.GetChildCount(false) == 0)
			{
				if (runState.Players.Count <= 1)
				{
					return;
				}
				container.Initialize(runState);
				// 新格子默认全是可见的，必须让下一轮 SetCurrent 重新按人设一次
				_currentNetId = null;
			}
			BindRows(container);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Party avatar row setup failed: {ex.Message}", 1);
		}
	}

	private static void BindRows(NMultiplayerPlayerStateContainer container)
	{
		foreach (Node child in container.GetChildren(false))
		{
			if (child is not NMultiplayerPlayerState state || !GodotObject.IsInstanceValid(state))
			{
				continue;
			}
			if (child.HasMeta(BoundMeta))
			{
				continue;
			}
			child.SetMeta(BoundMeta, Variant.From(true));
			NMultiplayerPlayerState captured = state;
			state.Hitbox.Released += delegate
			{
				Player? player = captured.Player;
				if (player != null)
				{
					PartyController.TrySwitchByUser(player, showMessage: true);
				}
			};
			((Control)state).TooltipText = "点击操控这名角色";
		}
	}

	internal static void SetCurrent(Player? current)
	{
		if (current == null)
		{
			return;
		}
		if (_currentNetId == current.NetId)
		{
			return; // 每帧都调，没换人就别去动高亮状态
		}
		NMultiplayerPlayerStateContainer? container = Container();
		if (container == null || !GodotObject.IsInstanceValid(container))
		{
			return;
		}
		try
		{
			_currentNetId = current.NetId;
			foreach (Node child in container.GetChildren(false))
			{
				if (child is not NMultiplayerPlayerState state || !GodotObject.IsInstanceValid(state))
				{
					continue;
				}
				// A 方案：只把"当前操控者"点亮，不再对别人调 OnCreatureUnhovered。
				// 原版 UpdateHighlightedState 是 flag = _isMouseOver || _isCreatureHovered，未命中就 FadeOutHpLabel；
				// 我们主动把别人按成"未悬停"，等于把他们的血条数字压掉（用户看到"P2 血条有时候消失，晃一下就回来"）。
				// 别人的行交还给原版的悬停逻辑。
				//
				// 另外：整条头像条只显示"当前操控者"那一格（用户要求"操控哪个角色，哪个框就显示"）。
				// 原版 NMultiplayerPlayerStateContainer 是竖排容器，隐藏的格子不占位，露出来的就是这一格。
				bool isCurrent = state.Player == current;
				((CanvasItem)state).Visible = isCurrent;
				if (isCurrent)
				{
					state.OnCreatureHovered();
				}
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Party avatar highlight failed: {ex.Message}", 1);
		}
	}

	private static NMultiplayerPlayerStateContainer? Container()
	{
		try
		{
			return NRun.Instance?.GlobalUi?.MultiplayerPlayerContainer;
		}
		catch
		{
			return null;
		}
	}
}
