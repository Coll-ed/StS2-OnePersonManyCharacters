using System;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace OnePersonManyCharacters;

internal static class MainMenuIntegration
{
	private static bool _installed;

	internal static void Initialize()
	{
		if (_installed)
		{
			return;
		}
		NGame instance = NGame.Instance;
		if (instance == null || !GodotObject.IsInstanceValid((GodotObject)(object)instance) || instance.RootSceneContainer == null)
		{
			ModLog.Error("Could not install the Local Party menu observer: NGame was unavailable.", 1);
			return;
		}
		_installed = true;
		NSceneContainer rootSceneContainer = instance.RootSceneContainer;
		((Node)rootSceneContainer).ChildEnteredTree += OnRootSceneChildEntered;
		NMainMenu mainMenu = instance.MainMenu;
		if (mainMenu != null)
		{
			QueueInjection(mainMenu);
		}
	}

	private static void OnRootSceneChildEntered(Node node)
	{
		NMainMenu val = (NMainMenu)(object)((node is NMainMenu) ? node : null);
		if (val != null)
		{
			QueueInjection(val);
		}
	}

	private static void QueueInjection(NMainMenu mainMenu)
	{
		NMainMenu mainMenu2 = mainMenu;
		Callable val = Callable.From((Action)delegate
		{
			InjectButton(mainMenu2);
		});
		val.CallDeferred();
	}

	private static void InjectButton(NMainMenu mainMenu)
	{
		NMainMenu mainMenu2 = mainMenu;
		try
		{
			if (!GodotObject.IsInstanceValid((GodotObject)(object)mainMenu2) || !((Node)mainMenu2).IsInsideTree())
			{
				return;
			}
			ModEntry.InstallGameplayPatches();
			if (((Node)mainMenu2).GetNodeOrNull<NMainMenuTextButton>("MainMenuTextButtons/OPMCButton") != null)
			{
				return;
			}
			NMainMenuTextButton singleplayer = ((Node)mainMenu2).GetNodeOrNull<NMainMenuTextButton>("MainMenuTextButtons/SingleplayerButton");
			if (singleplayer == null)
			{
				ModLog.Error("Could not find the main-menu SingleplayerButton.", 1);
				return;
			}
			NMainMenuTextButton button = (NMainMenuTextButton)((Node)singleplayer).Duplicate(6);
			((Node)button).Name = "OPMCButton";
			((Control)button).CustomMinimumSize = new Vector2(360f, ((Control)button).CustomMinimumSize.Y);
			((Control)button).FocusNeighborLeft = new NodePath(".");
			((Control)button).FocusNeighborRight = new NodePath(".");
			((CanvasItem)button).Visible = ((CanvasItem)singleplayer).Visible;
			((GodotObject)singleplayer).Connect(CanvasItem.SignalName.VisibilityChanged, Callable.From((Action)delegate
			{
				if (GodotObject.IsInstanceValid((GodotObject)(object)button))
				{
					((CanvasItem)button).Visible = ((CanvasItem)singleplayer).Visible;
				}
			}), 0u);
			((GodotObject)button).Connect(NClickableControl.SignalName.Released, Callable.From<NButton>((Action<NButton>)delegate
			{
				AccessTools.Field(typeof(NMainMenu), "_lastHitButton")?.SetValue(mainMenu2, button);
				OpenSoloPartySubmenu(mainMenu2);
			}), 0u);
			((GodotObject)button).Connect(NClickableControl.SignalName.Focused, Callable.From<NMainMenuTextButton>((Action<NMainMenuTextButton>)delegate(NMainMenuTextButton focused)
			{
				NMainMenuTextButton focused2 = focused;
				Callable val = Callable.From<Variant>((Func<Variant>)(() => ((GodotObject)mainMenu2).Call("MainMenuButtonFocused", (Variant[])(object)new Variant[1] { Variant.From((GodotObject)(object)focused2) })));
				val.CallDeferred();
			}), 0u);
			((GodotObject)button).Connect(NClickableControl.SignalName.Unfocused, Callable.From<NMainMenuTextButton>((Action<NMainMenuTextButton>)delegate(NMainMenuTextButton unfocused)
			{
				((GodotObject)mainMenu2).Call("MainMenuButtonUnfocused", (Variant[])(object)new Variant[1] { Variant.From((GodotObject)(object)unfocused) });
			}), 0u);
			((Node)singleplayer).AddSibling((Node)(object)button, false);
			button.SetLocalization("ONEPERSONMANYCHARACTERS-SOLO_PARTY");
			ModLog.Info("Added Solo Party button after main-menu initialization.", 1);
		}
		catch (Exception value)
		{
			ModLog.Error($"Failed to inject Solo Party into the main menu: {value}", 1);
		}
	}

	private static void OpenSoloPartySubmenu(NMainMenu mainMenu)
	{
		// 完全走原版多人流程：这里推的就是原版"多人模式选择"那张界面（五张模式卡），
		// 只是 StartHostAsync 被 LocalPartyVanillaHostPatch 换成 ENet 本地房（不走 Steam）。
		NMainMenuSubmenuStack submenuStack = mainMenu.SubmenuStack;
		NMultiplayerHostSubmenu host = ((Node)submenuStack).GetNodeOrNull<NMultiplayerHostSubmenu>("VanillaHostSubmenu");
		if (host == null)
		{
			NMultiplayerHostSubmenu created = NMultiplayerHostSubmenu.Create();
			if (created == null)
			{
				ModLog.Error("Could not create the vanilla multiplayer host submenu.", 1);
				return;
			}
			((Node)created).Name = "VanillaHostSubmenu";
			((CanvasItem)created).Visible = false;
			host = created;
			((Node)submenuStack).AddChild((Node)(object)host, false, (InternalMode)0);
		}
		// 记下我们自己这张实例：房主补丁据此区分「单人小队」与「原版多人游戏」。
		LocalPartyRoom.SoloHostSubmenu = host;
		((NSubmenuStack)submenuStack).Push((NSubmenu)(object)host);
	}
}
