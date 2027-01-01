using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using Timer = Godot.Timer;

namespace OnePersonManyCharacters;

internal static class PartyRuntimePoller
{
	private const string NodeName = "OPMCRuntimePoller";

	private static readonly Key[] WatchedKeys;

	private static readonly HashSet<Key> PressedKeys;

	private static Timer? _timer;

	private static Button? _switchButton;

	internal static void EnsureInstalled()
	{
		NGame instance = NGame.Instance;
		if (instance != null && GodotObject.IsInstanceValid((GodotObject)(object)instance) && (_timer == null || !GodotObject.IsInstanceValid((GodotObject)(object)_timer)))
		{
			_timer = new Timer
			{
				Name = "OPMCRuntimePoller",
				ProcessMode = (ProcessModeEnum)3,
				WaitTime = 0.033,
				OneShot = false,
				Autostart = true
			};
			_timer.Timeout += Poll;
			((Node)instance).AddChild((Node)(object)_timer, false, (InternalMode)0);
		}
	}

	private static void Poll()
	{
		UpdateSwitchButton();
		if (!PartyController.Active)
		{
			PressedKeys.Clear();
			return;
		}
		Key[] watchedKeys = WatchedKeys;
		foreach (Key val in watchedKeys)
		{
			if (!Input.IsKeyPressed(val))
			{
				PressedKeys.Remove(val);
				continue;
			}
			if (!PressedKeys.Add(val))
			{
				continue;
			}
			// F1–F6 直接切到第 1–6 号位；Tab 循环到下一名可操作队员。
			if (val >= Key.F1 && val <= Key.F6)
			{
				PartyController.SwitchToSlot((int)(val - Key.F1), showMessage: true);
			}
			else if (val == Key.Tab)
			{
				PartyController.SwitchToNextAvailable(showMessage: true);
			}
		}
		// 注意：结束回合后的自动换人**不在这里**。
		// 轮询里"他还准备着就切走"会一直生效，于是玩家按 F1 切回刚结束回合的人，
		// 33ms 后又被踢回去 —— 看起来就是"切换后切不回去了"。
		// 自动换人只挂在原版 CombatManager.PlayerEndedTurn 事件上（每人每回合只触发一次）。
		EnsurePassiveUiFollowsLocalPlayer();
		// 模组怪物若复用原版 SwipePower / %StolenCardPos 在自己招式中偷牌，不会经过
		// ThievingHopper.ThieveryMove 的 postfix；轮询按 power 数据做廉价指纹兜底刷新。
		PartyStolenCardViews.Sync(LocalContext.NetId);
		// 切人时正赶上出牌/选牌 → 那次 UI 重绑被推迟，这里在它结束后补上（不能让切人白切）
		CombatUiRebinder.RetryPendingRebind();
		CombatUiRebinder.RefreshIfDesynchronized();
		// 用户实测"切一次人就回来了"：把切人时的重排改成自动的，并记下是哪张牌被推出去
		CombatUiRebinder.GuardHandLayout();
		GuardRestSiteExit();
		EnsureAvatarRow();
		// 卡牌投影：其他队员的手牌缩成小牌，贴在头像条下面（只在战斗里显示）
		PartyHandProjection.Sync(PartyController.RunState);
		// 注意：自动接手**不在轮询里**。它挂在各同步器自己的事件上（PartyAutoAdvance.Hook），
		// 依据是官方文档 RitsuLib「Lifecycle Events」：时机用事件拿，不要每帧轮询。
	}

	// 原版多人头像条：建出来 + 接"点头像=切人" + 当前操控者保持高亮（这是"我切到了谁"的唯一可见依据）
	private static void EnsureAvatarRow()
	{
		RunState? runState = PartyController.RunState;
		if (runState == null || runState.Players.Count <= 1)
		{
			return;
		}
		PartyAvatarRow.Ensure(runState);
		if (LocalContext.NetId.HasValue)
		{
			PartyAvatarRow.SetCurrent(runState.GetPlayer(LocalContext.NetId.Value));
		}
	}

	// 顶栏（遗物/药水/血量/金币/牌库）必须始终显示"本地操控的这个人"。	// 只靠各个调用点自觉 rebind 会漏（奖励、商店、自动切人都有各自路径），
	// 这里每 33ms 兜一次底：发现绑定对象变了就强制重绑，避免出现"切了人遗物栏还是上一个"。
	private static void EnsurePassiveUiFollowsLocalPlayer()
	{
		if (!PartyController.Active)
		{
			return;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null || !LocalContext.NetId.HasValue)
		{
			return;
		}
		if (PassiveUiRebinder.BoundNetId == LocalContext.NetId.Value)
		{
			return;
		}
		Player? player = runState.GetPlayer(LocalContext.NetId.Value);
		if (player != null)
		{
			PassiveUiRebinder.Rebind(runState, player);
		}
	}

	private static void UpdateSwitchButton()
	{
		NRun instance = NRun.Instance;
		if (!PartyController.Active || instance == null || !GodotObject.IsInstanceValid((GodotObject)(object)instance))
		{
			if (_switchButton != null && GodotObject.IsInstanceValid((GodotObject)(object)_switchButton))
			{
				((Node)_switchButton).QueueFree();
			}
			_switchButton = null;
			return;
		}
		if (_switchButton == null || !GodotObject.IsInstanceValid((GodotObject)(object)_switchButton))
		{
			_switchButton = new Button
			{
				Name = "OPMCSwitchMemberButton",
				// 把运行中的版本写进悬停提示：实机出问题时，"这一局到底跑的是哪一版 dll"
				// 光看日志第一行(LocalParty vX.Y.Z bootstrap)能查，但在游戏里悬停一下更快。
				TooltipText = "切换到下一名可操作队员 / Switch to the next available member  ·  OnePersonManyCharacters v" + typeof(PartyRuntimePoller).Assembly.GetName().Version,
				CustomMinimumSize = new Vector2(172f, 52f),
				FocusMode = (FocusModeEnum)2,
				MouseFilter = (MouseFilterEnum)0
			};
			((Control)_switchButton).SetAnchorsPreset((LayoutPreset)6, false);
			((Control)_switchButton).OffsetLeft = -196f;
			((Control)_switchButton).OffsetRight = -24f;
			((Control)_switchButton).OffsetTop = -26f;
			((Control)_switchButton).OffsetBottom = 26f;
			((BaseButton)_switchButton).Pressed += delegate
			{
				PartyController.SwitchToNextAvailable(showMessage: true);
			};
			((Node)instance).AddChild((Node)(object)_switchButton, false, (InternalMode)0);
			((Node)instance).MoveChild((Node)(object)_switchButton, ((Node)instance).GetChildCount(false) - 1);
		}
		RunState? runState = PartyController.RunState;
		int num = ((runState != null) ? runState.Players.Count : 0);
		_switchButton.Text = $"切换队员  {PartyController.ActiveSlot + 1}/{num}\n" + "SWITCH MEMBER";
		int num2;
		if (CombatManager.Instance.IsInProgress)
		{
			NCombatRoom instance2 = NCombatRoom.Instance;
			NCombatUi val = ((instance2 != null) ? instance2.Ui : null);
			if (val != null)
			{
				num2 = ((val.Hand.InCardPlay || val.Hand.IsInCardSelection) ? 1 : 0);
				goto IL_021d;
			}
		}
		num2 = 0;
		goto IL_021d;
		IL_021d:
		bool flag = (byte)num2 != 0;
		((BaseButton)_switchButton).Disabled = num < 2 || flag;
	}

	private static void GuardRestSiteExit()
	{
		NRestSiteRoom instance = NRestSiteRoom.Instance;
		if (instance == null || !GodotObject.IsInstanceValid((GodotObject)(object)instance))
		{
			return;
		}
		RunState runState = PartyController.RunState;
		if (runState == null)
		{
			return;
		}
		RestSiteSynchronizer synchronizer = RunManager.Instance.RestSiteSynchronizer;
		if (synchronizer != null && runState.Players.Any(player => SequentialRestSiteChoicePatch.HasChoice(synchronizer, player)))
		{
			if (((NClickableControl)instance.ProceedButton).IsEnabled)
			{
				((NClickableControl)instance.ProceedButton).Disable();
			}
			NMapScreen instance2 = NMapScreen.Instance;
			if (instance2 != null)
			{
				instance2.SetTravelEnabled(false);
			}
		}
	}

	static PartyRuntimePoller()
	{
		WatchedKeys = new Key[7] { Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.Tab };
		PressedKeys = new HashSet<Key>();
	}
}
