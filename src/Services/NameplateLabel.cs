namespace Sws2Cs2Match.Services;

internal static class NameplateLabel
{
    public static bool IncludePlayer(bool testMode, bool bot, ulong steamId) =>
        bot ? testMode : steamId != 0;

    public static string Format(string name, bool bot, int slot)
    {
        string label = string.Concat(name.Where(c => !char.IsControl(c))).Trim();
        if (label.Length > 0)
        {
            return label;
        }

        return bot ? $"Bot {slot + 1}" : $"#{slot + 1}";
    }
}
