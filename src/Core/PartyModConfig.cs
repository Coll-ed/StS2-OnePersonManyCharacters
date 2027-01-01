using System;
using System.Collections.Generic;
using BaseLib.Config;

namespace OnePersonManyCharacters;

/// <summary>
///     BaseLib 可视化模组设置页。由 BaseLib 自动生成标题、滑块、文本框与开关，
///     值保存在 user://mod_configs/OnePersonManyCharacters.cfg（游戏按命名空间自动推出文件名）。
///     旧的 config.ini 只在首次注册时作为种子导入，之后以可视化设置为准。
/// </summary>
[ConfigHoverTipsByDefault]
internal sealed class PartyModConfig : SimpleModConfig
{
    [ConfigSection("Party")]
    [ConfigSlider(2, 6, 1)]
    public static int PartySize { get; set; } = 3;

    /// <summary>逗号分隔的角色 Id / 类型名；留空表示除队长外随机补齐。新局选队时生效。</summary>
    [ConfigTextInput(@"[A-Za-z0-9_,\- ]*", MaxLength = 512)]
    public static string CharacterIds { get; set; } = "";

    [ConfigSection("Controls")]
    public static bool AutoSwitchAfterEndTurn { get; set; } = true;

    [ConfigSection("Interface")]
    public static bool HideTeammateHands { get; set; } = true;

    [ConfigSection("Diagnostics")]
    public static bool TraceActionCancellation { get; set; } = false;

    internal static int EffectivePartySize => Math.Clamp(PartySize, 2, 6);

    internal static IReadOnlyList<string> EffectiveCharacterIds =>
        string.IsNullOrWhiteSpace(CharacterIds)
            ? Array.Empty<string>()
            : CharacterIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
