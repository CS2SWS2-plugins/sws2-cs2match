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
        image.Rows.Any(rows => rows.Length != 6 || rows.Any(row => System.Text.Encoding.UTF8.GetByteCount(row) > 252 ||
            (row.Length > 0 && (!row.StartsWith(new string('\u00a0', HudAvatar.Margin), StringComparison.Ordinal) ||
            row.Any(c => !HudAvatar.Glyphs.Contains(c)) ||
            row[HudAvatar.Margin..].Sum(c => HudAvatar.Advance(HudAvatar.Glyphs.IndexOf(c))) > 288)))))
    {
        throw new Exception("Image exceeds v3 layout bounds.");
    }
}

var viewer = new QueueCursor(100);
var spectator = new QueueCursor(101);
viewer.SetKey(true, 100);
viewer.Click("sw_next", 2, 299);
if (viewer.Page != 0 || !viewer.Refresh(2, false, 300)) throw new Exception("Hold threshold.");
viewer.Click("sw_next", 2, 301);
viewer.Click("sw_next", 2, 302);
viewer.SetKey(false, 303);
viewer.Click("sw_prev", 2, 304);
if (viewer.Refresh(3, false, 30000) || viewer.Page != 1 || spectator.Page != 0)
    throw new Exception("Pages must remain independent and stationary.");
viewer.SetKey(true, 31000);
if (viewer.Refresh(3, true, 31500) || viewer.Refresh(3, false, 32000) || viewer.Page != 1)
    throw new Exception("Menu must release the pointer.");
viewer.SetKey(true, 33000);
if (viewer.Refresh(1, false, 33500) || viewer.Page != 0 || viewer.Refresh(2, false, 34000))
    throw new Exception("Removed page or stale capture.");

var portrait = HudAvatar.Local(1);
CheckImage(portrait);
if (!portrait.Rows.SelectMany(layer => layer).Any(row => row.Any(c => c is not ('\u00a0' or '█'))))
    throw new Exception("Avatar lost subcell details.");
using (var handler = new ProfileFixture())
using (var http = new HttpClient(handler))
{
    try
    {
        await HudAvatar.Download(http, 999, CancellationToken.None);
        throw new Exception("Wrong account accepted.");
    }
    catch (InvalidDataException) { }
    if (handler.Files.Count != 0) throw new Exception("Fetched another player's avatar.");
    var result = await HudAvatar.Download(http, 123, CancellationToken.None);
    if (result.Name != "KZ 玩家" || result.Avatar != null ||
        !handler.Files.SequenceEqual(["_full.jpg", "_full.jpg", "_medium.jpg", "_medium.jpg"]))
        throw new Exception("Unexpected CDN order or profile fallback.");
}
var directory = Directory.CreateTempSubdirectory("match-avatar-");
try
{
    using var handler = new ProfileFixture { ServeAlternate = true };
    using var http = new HttpClient(handler);
    var warnings = new List<string>();
    var loaded = await HudAvatar.Load(http, 123, directory.FullName, warnings.Add, CancellationToken.None);
    if (loaded.Avatar == null || warnings.Count != 0 || handler.Files.Count != 2)
        throw new Exception("Alternate CDN failed.");
    var refreshed = await HudAvatar.Load(http, 123, directory.FullName, warnings.Add, CancellationToken.None);
    if (refreshed.Name != "KZ 玩家" || handler.Files.Count != 4)
        throw new Exception("Fresh cache bypassed online refresh.");
    var web = await HudAvatar.Load(http, 123, directory.FullName, warnings.Add, CancellationToken.None, "fixture");
    if (web.Name != "API" || web.Avatar == null) throw new Exception("Web API lookup failed.");
    handler.Offline = true;
    var cached = await HudAvatar.Load(http, 123, directory.FullName, warnings.Add, CancellationToken.None);
    if (cached.Avatar == null || warnings.Count != 1) throw new Exception("Failed to use cached image after online failure.");
    File.SetLastWriteTimeUtc(Path.Combine(directory.FullName, "123.jpg"), DateTime.UtcNow.AddDays(-2));
    var stale = await HudAvatar.Load(http, 123, directory.FullName, warnings.Add, CancellationToken.None);
    var missing = await HudAvatar.Load(http, 456, directory.FullName, warnings.Add, CancellationToken.None);
    if (stale.Avatar == null || missing.Avatar != null || warnings.Count != 3)
        throw new Exception("Offline cache or account isolation failure.");
}
finally
{
    directory.Delete(true);
}

if (args.Length > 0)
{
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    var profile = args.Length > 1
        ? await HudAvatar.Load(http, ulong.Parse(args[0]), args[1], Console.WriteLine, CancellationToken.None)
        : await HudAvatar.Download(http, ulong.Parse(args[0]), CancellationToken.None);
    if (args.Length == 1 && string.IsNullOrWhiteSpace(profile.Name)) throw new Exception("Missing Steam name.");
    CheckImage(profile.Avatar ?? throw new Exception("Missing Steam avatar."));
}
Console.WriteLine("Registration and HUD avatar checks passed.");

for (int i = 0; i < 10; i++)
{
    if (StartClock.Remaining(i * 1000) != 10 - i || StartClock.Remaining(i * 1000 + 999) != 10 - i)
    {
        throw new Exception("Countdown boundary error.");
    }
}
if (StartClock.Remaining(10000) != 0 || StartClock.Remaining(15000) != 0 ||
    !StartClock.Message(0).Contains("GO!") || !StartClock.Message(3).Contains("#FF5252"))
{
    throw new Exception("Incorrect start display.");
}
Console.WriteLine("Countdown checks passed.");

if (!queue.Registered(3, 50, 123, false) || queue.Registered(3, 41, 123, false) ||
    queue.Registered(3, 50, 456, false) || queue.Registered(3, 50, 123, true) ||
    !queue.Registered(10, 0, 0, true) || queue.Registered(21, 0, 0, true))
{
    throw new Exception("Race admission must match the current registration.");
}

var clock = new StartClock(100);
if (clock.Update(4100, 1, 2) != StartPhase.Gathering ||
    clock.Update(4200, 2, 2) != StartPhase.Countdown || clock.Seconds != 10 ||
    clock.Update(13200, 2, 2) != StartPhase.Countdown || clock.Seconds != 1 ||
    clock.Update(13500, 1, 2) != StartPhase.Gathering ||
    clock.Update(14500, 2, 2) != StartPhase.Countdown || clock.Seconds != 10 ||
    clock.Update(24499, 1, 1) != StartPhase.Countdown ||
    clock.Update(24500, 1, 1) != StartPhase.Go ||
    new StartClock(0).Update(5000, 0, 1) != StartPhase.Cancelled ||
    new StartClock(0).Update(1, 0, 0) != StartPhase.Cancelled)
{
    throw new Exception("Incorrect gathering, cancellation or synchronized release.");
}
Console.WriteLine("Race admission and start phase checks passed.");

var signals = new StartSignals();
if (!StartSignals.IsStart(0x6e514f76, -1, 4, 4) || StartSignals.IsStart(0, -1, 4, 4) ||
    StartSignals.IsStart(0x6e514f76, 2, 4, 4) || StartSignals.IsStart(0x6e514f76, -1, 4, 5))
    throw new Exception("Unexpected timer signal accepted.");
signals.Leave(1, 10, 100, 42);
signals.Leave(2, 20, 100, 43);
if (signals.Take(1, 10, 100) != 42 || signals.Take(1, 10, 100) != null ||
    signals.Take(2, 20, 100) != 43) throw new Exception("Crossed or replayed start signal.");
signals.Leave(1, 10, 100, 42);
signals.Leave(2, 20, 100, 43);
if (signals.Take(1, 11, 100) != null || signals.Take(2, 20, 101) != null)
    throw new Exception("Reused slot or stale trigger accepted.");
signals.Leave(1, 10, 100, 42);
signals.Forget(1);
if (signals.Take(1, 10, 100) != null) throw new Exception("Disconnect retained a start signal.");
signals.Leave(1, 10, 100, 42);
signals.Clear();
if (signals.Take(1, 10, 100) != null) throw new Exception("Leaked start signal.");
const string gameData = """
    "PassesTriggerFilters"
    {
        "windows" "271"
        "linux" "272"
    }
    """;
if (StartFilter.Index(gameData, false) != 272 || StartFilter.Index(gameData, true) != 271 ||
    StartFilter.Index(gameData.Replace("272", "273"), false) != null ||
    StartFilter.Index(gameData.Replace("PassesTriggerFilters", "Other"), false) != null)
    throw new Exception("Incorrect CS2KZ filter configuration accepted.");

var blocks = new StartBlocks();
if (blocks.Deny(42, 101)) throw new Exception("First start blocked.");
blocks.Add(0, 42, 101);
if (!blocks.Deny(42, 101) || !blocks.Deny(42, 101) || blocks.Deny(42, 102) ||
    blocks.Deny(43, 101) || !blocks.Drain().SequenceEqual([0]) || blocks.Drain().Any())
    throw new Exception("Repeated start, other runner or unrelated zone handled incorrectly.");
blocks.Add(1, 42, 102);
blocks.Forget(0);
blocks.Add(0, 42, 103);
if (blocks.Deny(42, 101) || !blocks.Deny(42, 103) || !blocks.Deny(42, 102))
    throw new Exception("Player replacement affected another runner.");
blocks.Clear();
if (blocks.Deny(42, 103) || blocks.Deny(42, 102) || blocks.Drain().Any())
    throw new Exception("Start protection leaked between races.");
Console.WriteLine("Start zone signal checks passed.");

sealed class ProfileFixture : HttpMessageHandler
{
    public bool ServeAlternate { get; init; }
    public bool Offline { get; set; }
    public List<string> Files { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Offline) throw new HttpRequestException("offline");
        var uri = request.RequestUri!;
        if (uri.Host == "api.steampowered.com" && request.Headers.Contains("x-webapi-key"))
        {
            string path = "https://avatars.fastly.steamstatic.com/" + new string('a', 40);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
                {
                    response = new
                    {
                        players = new[] { new { steamid = "123", personaname = "API", avatarfull = path + "_full.jpg", avatarmedium = path + "_medium.jpg" } }
                    }
                }))
            });
        }
        if (uri.Host == "steamcommunity.com")
        {
            string path = "https://example.invalid/" + new string('a', 40);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent($"<profile><steamID64>123</steamID64><steamID>KZ 玩家</steamID>" +
                    $"<avatarMedium>{path}_medium.jpg</avatarMedium><avatarFull>{path}_full.jpg</avatarFull></profile>")
            });
        }
        if (uri.Host is not ("avatars.steamstatic.com" or "avatars.fastly.steamstatic.com")) throw new Exception("Unexpected avatar host.");
        Files.Add(uri.AbsolutePath[41..]);
        if (ServeAlternate && uri.Host == "avatars.fastly.steamstatic.com")
        {
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4ryAAAANRATBQ0IpfAAAAAElFTkSuQmCC"))
            });
        }
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }
}
