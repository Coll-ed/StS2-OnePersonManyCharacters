using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace OnePersonManyCharacters;

/// <summary>
///     本模组自己的 JSON 设置（和 <c>config.ini</c> 分开：那边是"玩法参数"，这边是"诊断开关"）。
///
/// ## 为什么要单独一份 JSON，而且默认关日志
/// 用户口径：**日志默认关闭，避免污染玩家数据/游戏日志**。所以把"要不要打日志"做成一个显式开关，
/// 写进 <c>&lt;mods&gt;\OnePersonManyCharacters\settings.json</c>：
/// <code>
/// {
///   "log": false
/// }
/// </code>
/// - <c>log = false</c>（默认）：本模组只输出 <b>Error</b>（真正的故障，方便玩家反馈），
///   其余 Info/Warn 全部静默 —— 正常游玩时游戏日志里看不到本模组的行。
/// - <c>log = true</c>：输出全部诊断日志（组队、换人、奖励交接、补丁自检……），排查问题时用。
///
/// 文件不存在时会在启动时**自动写一份带注释说明的默认文件**（这样玩家有地方改，不用翻文档）。
/// 读取失败（JSON 坏了）不抛：回落默认值（日志关闭），并在日志里留一行 Error。
/// </summary>
internal sealed class PartySettings
{
    /// <summary>是否输出本模组的诊断日志。默认 <c>false</c>。</summary>
    public bool Log { get; set; }

    public const string FileName = "settings.json";

    private const string DefaultJson = """
    {
      "log": false,
      "_说明": "log = 是否输出本模组的诊断日志。默认 false（只输出 Error，正常游玩不刷屏）。排查问题时改成 true，重启游戏生效。"
    }
    """;

    public static PartySettings Load(string modDirectory)
    {
        var path = Path.Combine(modDirectory, FileName);

        try
        {
            if (!File.Exists(path))
            {
                TryWriteDefault(path);
                return new PartySettings();
            }

            var text = File.ReadAllText(path);
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };

            var loaded = JsonSerializer.Deserialize<PartySettings>(text, options);
            return loaded ?? new PartySettings();
        }
        catch (Exception ex)
        {
            // 配置坏了也绝不能让 mod 起不来：回落默认（日志关），但留一行 Error 说明原因。
            ModEntry.Logger.Error($"读取 {FileName} 失败，已回落默认值（日志关闭）: {ex.Message}", 1);
            return new PartySettings();
        }
    }

    private static void TryWriteDefault(string path)
    {
        try
        {
            File.WriteAllText(path, DefaultJson + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            // 只读安装目录等情况下写不了：不影响运行（默认值就是关闭）。
            ModEntry.Logger.Error($"写入默认 {FileName} 失败（不影响运行）: {ex.Message}", 1);
        }
    }
}
