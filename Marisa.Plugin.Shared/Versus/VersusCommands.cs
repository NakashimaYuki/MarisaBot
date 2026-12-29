namespace Marisa.Plugin.Shared.Versus;

/// <summary>n/b 子命令边界；歌曲和范围解析由各游戏提供。</summary>
public static class VersusCommands
{
    public static bool BatchTrigger(Message message, Func<string, bool> validScope, Func<string, bool>? isExactSong = null)
    {
        var command = message.Command.Trim().ToString();
        if (command.Length == 0 || command[0] is not ('b' or 'B')) return false;
        if (command.Length == 1 || char.IsWhiteSpace(command[1])) return true;
        if (isExactSong is not null && isExactSong(command)) return false;
        return validScope(command[1..]);
    }

    public static bool RandomTrigger(Message message)
    {
        var command = message.Command.Trim().Span;
        return command.Length > 0 &&
               command[0] is 'n' or 'N' &&
               (command.Length == 1 || char.IsWhiteSpace(command[1]) || char.IsAsciiDigit(command[1]));
    }
}
