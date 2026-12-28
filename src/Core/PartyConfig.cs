using System;
using System.Collections.Generic;
using System.IO;

namespace OnePersonManyCharacters;

internal sealed class PartyConfig
{
	public int PartySize { get; private set; } = 3;


	public bool AutoSwitchAfterEndTurn { get; private set; } = true;

	// 默认隐藏旁侧队友手牌投影，避免挡住主要画面；想恢复显示可在 config.ini 的 [ui] 中设为 false。
	public bool HideTeammateHands { get; private set; } = true;


	public IReadOnlyList<string> CharacterIds { get; private set; } = Array.Empty<string>();


	public static PartyConfig Load(string modDirectory)
	{
		PartyConfig partyConfig = new PartyConfig();
		string path = Path.Combine(modDirectory, "config.ini");
		if (!File.Exists(path))
		{
			return partyConfig;
		}
		string text = "";
		string[] array = File.ReadAllLines(path);
		foreach (string text2 in array)
		{
			string text3 = text2.Trim();
			if (text3.Length == 0 || text3.StartsWith('#') || text3.StartsWith(';'))
			{
				continue;
			}
			if (text3.StartsWith('[') && text3.EndsWith(']'))
			{
				string text4 = text3;
				text = text4.Substring(1, text4.Length - 1 - 1).Trim();
				continue;
			}
			int num = text3.IndexOf('=');
			if (num >= 0)
			{
				string text5 = text3.Substring(0, num).Trim();
				string text4 = text3;
				int num2 = num + 1;
				string text6 = text4.Substring(num2, text4.Length - num2).Trim();
				bool result2;
				if (text.Equals("party", StringComparison.OrdinalIgnoreCase) && text5.Equals("size", StringComparison.OrdinalIgnoreCase) && int.TryParse(text6, out var result))
				{
					partyConfig.PartySize = Math.Clamp(result, 2, 6);
				}
				else if (text.Equals("party", StringComparison.OrdinalIgnoreCase) && text5.Equals("characters", StringComparison.OrdinalIgnoreCase))
				{
					partyConfig.CharacterIds = text6.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				}
				else if (text.Equals("controls", StringComparison.OrdinalIgnoreCase) && text5.Equals("auto_switch_after_end_turn", StringComparison.OrdinalIgnoreCase) && bool.TryParse(text6, out result2))
				{
					partyConfig.AutoSwitchAfterEndTurn = result2;
				}
				else if (text.Equals("ui", StringComparison.OrdinalIgnoreCase) && text5.Equals("hide_teammate_hands", StringComparison.OrdinalIgnoreCase) && bool.TryParse(text6, out result2))
				{
					partyConfig.HideTeammateHands = result2;
				}
			}
		}
		return partyConfig;
	}
}
