using Sws2Cs2Match.Services;

if (NameplateLabel.IncludePlayer(false, true, 0) || NameplateLabel.IncludePlayer(false, true, 123) ||
    !NameplateLabel.IncludePlayer(true, true, 0) || !NameplateLabel.IncludePlayer(false, false, 123) ||
    !NameplateLabel.IncludePlayer(true, false, 123) || NameplateLabel.IncludePlayer(true, false, 0))
{
    throw new Exception("Bot and human eligibility mismatch.");
}

if (NameplateLabel.Format("  跑图\n玩家 🏆 ", false, 0) != "跑图玩家 🏆" ||
    NameplateLabel.Format("Bob", true, 1) != "Bob" ||
    NameplateLabel.Format("\r\n", true, 2) != "Bot 3" ||
    NameplateLabel.Format(" ", false, 3) != "#4")
{
    throw new Exception("Unexpected nameplate label.");
}

Console.WriteLine("Nameplate checks passed.");
