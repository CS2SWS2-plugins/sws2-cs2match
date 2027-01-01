namespace Sws2Cs2Match.Services;

internal enum MatchMode { Any, CKZ, VNL }
internal enum RaceType { NUB, PRO }

internal readonly record struct MatchRules(MatchMode Mode, RaceType Type)
{
    public string ModeName => Mode == MatchMode.Any ? "不限" : Mode.ToString();
    public string Summary => $"{ModeName} / {Type}";
    public string? ModeCommand => Mode == MatchMode.Any ? null : $"kz_mode {Mode}";

    // Official CS2KZ v0.0.205 uses kz_* in console, and ! or / in chat.
    public bool Blocked(string input, bool chat)
    {
        string text = input.Trim().Trim('"').Trim();
        if (text.Length == 0) return false;
        string[] words = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        string command = words[0].ToLowerInvariant();
        if (!chat && command is "say" or "say_team")
            return words.Length > 1 && Blocked(words[1], true);
        if (chat)
        {
            if (command[0] is not ('!' or '/')) return false;
            command = command[1..];
        }
        else if (!command.StartsWith("kz_", StringComparison.Ordinal)) return false;
        if (command.StartsWith("kz_", StringComparison.Ordinal)) command = command[3..];
        if (Type == RaceType.PRO && command is "tp" or "teleport" or "undo" or "prevcp" or "pcp" or "nextcp" or "ncp")
            return true;
        if (Mode == MatchMode.Any) return false;
        return command switch
        {
            "mode" => words.Length > 1 && !words[1].Trim(' ', '"').Equals(ModeName, StringComparison.OrdinalIgnoreCase),
            "ckz" => Mode != MatchMode.CKZ,
            "vnl" => Mode != MatchMode.VNL,
            _ => false
        };
    }
}
