namespace OnePersonManyCharacters;

/// <summary>
///     本模组所有日志的唯一出口 —— 默认关，按 <see cref="PartySettings.Log" /> 决定要不要说话。
///
/// ## 为什么要这一层
/// 用户口径：「日志默认关闭，防止污染玩家数据」。原实现里 80 多处直接调
/// <c>ModEntry.Logger.Info/Warn</c>，正常游玩时会把组队/换人/界面重绑的每一步都写进
/// <c>godot.log</c> —— 玩家反馈问题时，真正有用的行会被自己的日志淹掉。
///
/// 现在：调用点全部换成 <see cref="Info" /> / <see cref="Warn" /> / <see cref="Error" />。
/// - <see cref="Info" /> / <see cref="Warn" />：**只在 settings.json 的 log=true 时输出**；
/// - <see cref="Error" />：**始终输出**（真正的故障，玩家反馈时最需要，且量极小）。
///
/// 开关在 <see cref="ModEntry.Initialize" /> 里按 settings.json 设置一次。
/// </summary>
internal static class ModLog
{
    /// <summary>是否输出诊断日志（Info / Warn）。Error 不受它影响。</summary>
    internal static bool Enabled { get; set; }

    internal static void Info(string text, int skipFrames = 1)
    {
        if (!Enabled) return;
        ModEntry.Logger.Info(text, skipFrames + 1);
    }

    internal static void Warn(string text, int skipFrames = 1)
    {
        if (!Enabled) return;
        ModEntry.Logger.Warn(text, skipFrames + 1);
    }

    internal static void Error(string text, int skipFrames = 1)
    {
        ModEntry.Logger.Error(text, skipFrames + 1);
    }
}
