using System.Reflection;
using Marisa.Plugin.Shared.Util;

namespace Marisa.Plugin;

[MarisaPluginDoc("给出该文档，可用`help 插件名`查看插件详细（支持 `mai` / `chu` / `ai` / `osu` 等别名）")]
[MarisaPluginCommand("help", "帮助")]
public class Help : MarisaPluginBase
{
    private static readonly Dictionary<string, string> PluginAliasMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mai"]          = "MaiMaiDx",
        ["maimai"]       = "MaiMaiDx",
        ["maimaidx"]     = "MaiMaiDx",
        ["舞萌"]         = "MaiMaiDx",
        ["舞萌dx"]       = "MaiMaiDx",
        ["chu"]          = "Chunithm",
        ["chuni"]        = "Chunithm",
        ["chunithm"]     = "Chunithm",
        ["中二"]         = "Chunithm",
        ["中二节奏"]     = "Chunithm",
        ["ai"]           = "MarisaChat",
        ["chat"]         = "MarisaChat",
        ["marisa"]       = "MarisaChat",
        ["marisachat"]   = "MarisaChat",
        ["魔理沙"]       = "MarisaChat",
        ["对话"]         = "MarisaChat",
        ["聊天"]         = "MarisaChat",
        ["画图"]         = "MarisaChat",
        ["生图"]         = "MarisaChat",
        ["draw"]         = "MarisaChat",
        ["osu"]          = "Osu",
        ["osu!"]         = "Osu",
        ["osu！"]        = "Osu",
        ["arc"]          = "Arcaea",
        ["arcaea"]       = "Arcaea",
        ["阿卡伊"]       = "Arcaea",
        ["ogk"]          = "Ongeki",
        ["ongeki"]       = "Ongeki",
        ["音击"]         = "Ongeki",
        ["game"]         = "Game",
        ["guess"]        = "Game",
        ["friberg"]      = "Game",
        ["猜歌"]         = "Game",
        ["小游戏"]       = "Game",
        ["chi"]          = "Chi",
        ["吃啥"]         = "Chi",
        ["吃什么"]       = "Chi",
        ["fortune"]      = "TodayFortune",
        ["todayfortune"] = "TodayFortune",
        ["运势"]         = "TodayFortune",
        ["今日运势"]     = "TodayFortune",
        ["translate"]    = "Translate",
        ["trans"]        = "Translate",
        ["翻译"]         = "Translate",
        ["select"]       = "Select",
        ["选择"]         = "Select",
        ["随机"]         = "Select",
        ["ping"]         = "Ping",
        ["help"]         = "Help",
        ["帮助"]         = "Help"
    };

    [MarisaPluginCommand]
    private async Task<MarisaPluginTaskState> Handler(Message message, IEnumerable<MarisaPluginBase> plugins)
    {
        if (!HasValidCommandBoundary(message))
        {
            return MarisaPluginTaskState.NoResponse;
        }

        var arg = message.Command.Trim().ToString();
        if (string.IsNullOrEmpty(arg))
        {
            var overviewB64 = await WebApi.RenderUrl("/help");
            message.Reply(MessageDataImage.FromBase64(overviewB64));
            return MarisaPluginTaskState.CompletedTask;
        }

        var pluginName = ResolvePluginName(arg, plugins);
        if (pluginName is null)
        {
            message.Reply($"未找到插件「{arg}」的帮助文档。可发送 `help mai` / `help chu` / `help ai` / `help osu` / `help game` / `help chi`，或直接发送 `help` 查看总览。");
            return MarisaPluginTaskState.CompletedTask;
        }

        var b64 = await WebApi.RenderUrl(BuildHelpUrl(pluginName));
        message.Reply(MessageDataImage.FromBase64(b64));

        return MarisaPluginTaskState.CompletedTask;
    }

    public static bool HasValidCommandBoundary(Message message)
    {
        var raw = (message.MessageChain?.Text ?? string.Empty).Trim();
        foreach (var prefix in new[] { "help", "帮助" })
        {
            if (!raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (raw.Length == prefix.Length) return true;
            if (char.IsWhiteSpace(raw[prefix.Length])) return true;
        }

        return false;
    }

    public static string? ResolvePluginName(string rawArg, IEnumerable<MarisaPluginBase>? plugins = null)
    {
        var arg = rawArg.Trim();
        if (string.IsNullOrEmpty(arg)) return null;

        if (PluginAliasMap.TryGetValue(arg, out var mapped))
        {
            return mapped;
        }

        if (plugins is not null)
        {
            var byTypeName = plugins.FirstOrDefault(p =>
                p.GetType().Name.Equals(arg, StringComparison.OrdinalIgnoreCase));
            if (byTypeName is not null)
            {
                return byTypeName.GetType().Name;
            }

            var byCommand = plugins.FirstOrDefault(p =>
                p.GetType().GetCustomAttribute<MarisaPluginCommand>()?.Commands
                    .Any(c => c.Span.Equals(arg.AsSpan(), StringComparison.OrdinalIgnoreCase)) == true);
            if (byCommand is not null)
            {
                return byCommand.GetType().Name;
            }
        }

        return null;
    }

    public static string BuildHelpUrl(string? pluginName)
    {
        return string.IsNullOrWhiteSpace(pluginName)
            ? "/help"
            : $"/help?plugin={Uri.EscapeDataString(pluginName)}";
    }
}