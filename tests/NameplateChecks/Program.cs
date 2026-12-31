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

var queue = new MatchQueue();
var first = new Runner(3, 41, 123, false, "选手一");
if (!queue.Join(first, out int number) || number != 1 ||
    queue.Join(first, out number) || number != 1 || queue.Join(first with { Slot = 9 }, out number))
{
    throw new Exception("Duplicate registration accepted.");
}

for (int i = 0; i < 5; i++)
{
    if (!queue.Join(new Runner(i + 10, 0, 0, true, $"Bot {i}"), out number) || number != i + 2)
    {
        throw new Exception("Bot registration lost or reordered.");
    }
}

if (queue.Pages != 2) throw new Exception("Missing second page.");
queue.Remove(first.Slot);
queue.Rename(0, "改名");
if (queue.Pages != 1 || queue.Entries[0].Name != "改名" || queue.Entries[0].Slot != 10 ||
    !queue.Join(first with { Session = 50 }, out number) || number != 6)
{
    throw new Exception("Disconnect, rename or rejoin failed.");
}

static void CheckImage(HudAvatar image)
{
    if (image.Backgrounds.Length != 6 || image.Colors.Length != 24 || image.Rows.Length != 24 ||
        image.Rows.Any(rows => rows.Length != 6 || rows.Any(row => row.Length > 64)))
    {
        throw new Exception("Image exceeds v3 layout bounds.");
    }
}

CheckImage(HudAvatar.Local(1));
if (args.Length > 0)
{
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    CheckImage(await HudAvatar.Download(http, ulong.Parse(args[0]), CancellationToken.None));
}
Console.WriteLine("Registration and HUD avatar checks passed.");
