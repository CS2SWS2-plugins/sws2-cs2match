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

var idle = new ControlState(MatchStage.Idle, 0, 0, false, false, false, -1);
var registration = idle with { Stage = MatchStage.Registration, Revision = 1 };
var signedUp = registration with { Count = 1, Joined = true };
var starting = signedUp with { Stage = MatchStage.Starting, Revision = 2, Seconds = 10 };
var running = starting with { Stage = MatchStage.Running, Seconds = 0 };
var ended = idle with { Stage = MatchStage.Ended, Revision = 3, Count = 1 };
if (idle.CanStop || registration.CanStart || !signedUp.CanStart || signedUp.CanAddBot ||
    !(signedUp with { Test = true }).CanAddBot || !starting.CanResume || running.CanResume ||
    !running.CanStop || running.CanStart || ended.CanStop || ended.CanStart)
    throw new Exception("Wrong actions for match stage.");
if (!signedUp.ShouldReleaseInput(starting) || signedUp.ShouldReleaseInput(starting with { Joined = false }) ||
    starting.ShouldReleaseInput(running) || running.ValidFor(ended, PanelView.ConfirmStop) ||
    signedUp.ValidFor(signedUp with { Revision = 4 }, PanelView.ConfirmStart) ||
    signedUp.ValidFor(signedUp with { Count = 2 }, PanelView.ConfirmStart) ||
    !starting.ValidFor(starting with { Seconds = 9 }, PanelView.ConfirmStop) ||
    starting.ValidFor(running, PanelView.ConfirmStop))
    throw new Exception("Stale panel confirmation or incorrect input capture.");
Console.WriteLine("Admin control panel state checks passed.");

var bracket = new MatchQueue { Locked = true };
if (bracket.Join(first, out _) || bracket.Entries.Count != 0) throw new Exception("Locked signup accepted.");
bracket.Locked = false;
if (!bracket.Join(first, out _) || !bracket.Contains(first)) throw new Exception("Reopened signup failed.");
var snapshot = running with { RosterVersion = bracket.Version };
bracket.Remove(first.Slot);
bracket.Join(first with { Session = 999 }, out _);
var replaced = snapshot with { RosterVersion = bracket.Version };
if (bracket.Contains(first) || snapshot.ValidFor(replaced, PanelView.ConfirmRemove) ||
    snapshot.ValidFor(replaced, PanelView.ConfirmRestart) || snapshot.ValidFor(replaced, PanelView.Runner))
    throw new Exception("Slot reuse or equal-size roster change was not detected.");
var pro = new MatchRules(MatchMode.CKZ, RaceType.PRO);
var vnl = new MatchRules(MatchMode.VNL, RaceType.NUB);
foreach (string alias in new[] { "tp", "teleport", "undo", "pcp", "prevcp", "ncp", "nextcp" })
{
    if (!pro.Blocked("!" + alias, true) || !pro.Blocked("/" + alias, true) ||
        !pro.Blocked("kz_" + alias, false) || vnl.Blocked("!" + alias, true))
        throw new Exception("Incorrect teleport restriction " + alias);
}
if (pro.ModeCommand != "kz_mode CKZ" || vnl.ModeCommand != "kz_mode VNL" ||
    default(MatchRules).ModeCommand != null || default(MatchRules).Blocked("!tp", true) ||
    pro.Blocked("!cp", true) || pro.Blocked("!tpsound", true) || pro.Blocked("tp", true) ||
    pro.Blocked("kz_mode CKZ", false) || !pro.Blocked("say_team \"/mode vnl\"", false) ||
    !pro.Blocked("kz_VNL", false) || !vnl.Blocked("!CKZ", true) || vnl.Blocked("kz_mode vnl", false))
    throw new Exception("Mode or command filtering failed.");
Console.WriteLine("Registration lock, roster identity, mode and PRO/NUB checks passed.");

var roster = new MatchQueue();
for (int i = 0; i < 9; i++)
    roster.Join(new Runner(i, (ulong)i + 10, (ulong)i + 50, false, $"选手{i}"), out _);
var before = registration with { Count = 9, RosterVersion = roster.Version };
var last = roster.Entries[8];
var owner = new ControlBinding(42) { Location = new(before, PanelView.ConfirmRemove, last, 2) };
owner.Release();
if (owner.Location.Restore(before, roster) != owner.Location ||
    new ControlBinding(43).Location.Restore(before, roster).View != PanelView.Home)
    throw new Exception("Hold location was lost or shared between admins.");
foreach (var view in Enum.GetValues<PanelView>())
{
    var location = new PanelLocation(before, view, view is PanelView.Runner or PanelView.ConfirmRemove ? last : null, 2);
    if (location.Restore(before, roster) != location) throw new Exception($"Failed to restore {view}.");
}
roster.Remove(8);
var fewer = before with { Count = 8, RosterVersion = roster.Version };
var fallback = owner.Location.Restore(fewer, roster);
if (fallback.View != PanelView.Roster || fallback.RosterPage != 1 || fallback.Selected != null)
    throw new Exception("Departed runner or empty last page restored.");
roster.Join(last with { Session = 200 }, out _);
if (owner.Location.Restore(before with { RosterVersion = roster.Version }, roster).Selected != null ||
    owner.Location.Restore(starting, roster).View != PanelView.Home ||
    owner.Location.Restore(before with { Test = true }, roster).View != PanelView.Home ||
    new PanelLocation(before, PanelView.ConfirmStart, null, 0).Restore(fewer, roster).View != PanelView.Home)
    throw new Exception("Stale confirmation or session restored.");
Console.WriteLine("Hold navigation, page clamping and session isolation passed.");

var binding = new ControlBinding(100);
var holds = new List<(Action Open, CancellationTokenSource Timer)>();
int opens = 0;
void Press() => binding.Press(open =>
{
    var timer = new CancellationTokenSource();
    holds.Add((open, timer));
    return timer;
}, () => opens++);
Press();
Press();
binding.Release();
Press();
holds[0].Open();
if (holds.Count != 2 || opens != 0 || !holds[0].Timer.IsCancellationRequested)
    throw new Exception("A tap or stale hold opened the HUD.");
holds[1].Open();
binding.Release();
Press();
holds[2].Open();
Press();
binding.Release();
holds[3].Open();
if (opens != 2 || !holds[3].Timer.IsCancellationRequested)
    throw new Exception("Reopening or cancelling a held HUD failed.");
Console.WriteLine("Admin hold, release and rapid re-press passed.");

var starters = Enumerable.Range(0, 7).Select(i => new Runner(i, (ulong)i, (ulong)i, false, $"P{i}")).ToArray();
var race = new MatchResults(starters);
race.Record(starters[0], 81234);
race.Record(starters[0], 100);
race.Record(starters[1], 60001);
race.Record(starters[2], 60001);
race.Record(starters[3] with { Session = 987 }, 999);
race.Record(starters[4], -1);
var standings = race.Rank();
if (race.Complete || standings.Length != 7 || standings[0].Rank != 1 || standings[1].Rank != 1 ||
    standings[2].Rank != 3 || standings[2].Time != "01:21.234" ||
    standings.Skip(3).Any(row => row.Rank != null || row.Time != "未完赛"))
    throw new Exception("Incorrect final results or unfinished runners.");
race.Remove(starters[3]);
foreach (var finisher in starters.Skip(4)) race.Record(finisher, 1234);
if (!race.Complete || race.Rank().Length != 6 || new MatchResults([]).Complete)
    throw new Exception("Automatic completion failed.");
Console.WriteLine("Final rankings, first finish, ties and DNF passed.");

foreach (int pages in new[] { 1, 3 })
{
    var resultsViewer = new QueueCursor(11, true);
    var otherViewer = new QueueCursor(12, true);
    resultsViewer.SetKey(true, 0);
    resultsViewer.Click("sw_close", pages, 199);
    if (resultsViewer.Dismissed || !resultsViewer.Refresh(pages, false, 200))
        throw new Exception("Results must allow a long press even on one page.");
    resultsViewer.Click("sw_close", pages, 201);
    resultsViewer.SetKey(true, 300);
    if (!resultsViewer.Dismissed || resultsViewer.Refresh(pages, false, 600) ||
        otherViewer.Dismissed || new QueueCursor(11, true).Dismissed)
        throw new Exception("Closing results must only affect this viewer and round.");
}
var signup = new QueueCursor(15);
signup.SetKey(true, 0);
signup.Click("sw_close", 2, 300);
if (signup.Dismissed) throw new Exception("Registration cannot be dismissed.");
Console.WriteLine("Individual result dismissal checks passed.");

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

viewer.Navigate("sw_next", 3);
viewer.Navigate("sw_next", 3);
viewer.Navigate("sw_next", 3);
viewer.Navigate("mc_prev", 3);
if (viewer.Page != 2 || spectator.Page != 0) throw new Exception("Admin queue/roster isolation.");
viewer.Navigate("sw_prev", 3);
if (viewer.Page != 1 || viewer.Refresh(3, false, 35000)) throw new Exception("Rail needs no second capture.");

const ulong sampleId = 76561197960265731;
const string sample = """{"id":"STEAM_1:1:1","ckz_rating":0,"vnl_rating":4786.66649}""";
const string empty = """{"total":0,"values":[]}""";
const string run = """{"total":2,"values":[{"player":{"id":"STEAM_1:1:1"},"map":{"id":77},"course":{"name":"Main"},"mode":"vanilla","time":126.953125}]}""";

static async Task<KzProfile> Query(string player, string classic, string vanilla, int map = 77)
{
    using var http = new HttpClient(new ProfileFixture(player, classic, vanilla));
    return await KzProfile.Fetch(http, sampleId, Task.FromResult(map), default, _ => { });
}

var expected = new KzProfile("0分 · PB 未完成", "4,786分 · PB 02:06.953");
if (await Query(sample, empty, run) != expected) throw new Exception("Incorrect score or map PB.");
foreach (var invalid in new[] { run.Replace("vanilla", "classic"), run.Replace("Main", "Bonus"),
    run.Replace("77", "79"), run.Replace("1:1:1", "1:1:2"), run.Replace("126.953125", "0"),
    """{"total":2,"values":[]}""", "timeout", "{}" })
{
    var result = await Query(sample, empty, invalid);
    if (result.Ckz != expected.Ckz || result.Vnl != "4,786分 · PB 没有查询到" || !result.Incomplete)
        throw new Exception("Invalid run treated as a completion or an unfinished run.");
}
if ((await Query(sample, empty, empty, 0)).Ckz != "0分 · PB 没有查询到" ||
    (await Query(sample.Replace("1:1:1", "1:1:2"), empty, run)).Vnl != "没有查询到 · PB 02:06.953" ||
    (await Query(sample, empty, run.Replace("126.953125", "3599.9999"))).Vnl != "4,786分 · PB 60:00.000")
    throw new Exception("Missing map, wrong player or rounding failure.");
using (var http = new HttpClient(new ProfileFixture(sample, empty, run)))
{
    if (await KzProfile.Map(http, "workshop/123/kz_moss.vpk", default) != 77)
        throw new Exception("Unexpected workshop map.");
    try
    {
        await KzProfile.Map(http, "kz_other", default);
        throw new Exception("Mismatched map was accepted.");
    }
    catch (InvalidDataException) { }
}
if (args.Length == 1)
{
    string dir = Path.GetDirectoryName(args[0])!;
    using var http = new HttpClient(new ProfileFixture(File.ReadAllText(args[0]),
        File.ReadAllText(Path.Combine(dir, "classic.pb")), File.ReadAllText(Path.Combine(dir, "vanilla.pb")),
        File.ReadAllText(Path.Combine(dir, "kz_moss.data"))));
    var id = ulong.Parse(Path.GetFileNameWithoutExtension(args[0]));
    var profile = await KzProfile.Fetch(http, id, KzProfile.Map(http, "kz_moss", default), default, ex => throw ex);
    Console.WriteLine(profile);
}
Console.WriteLine("Registration and CS2KZ profile checks passed.");

using (var http = new HttpClient(new AvatarFixture()))
{
    if (!(await SteamAvatar.Download(http, sampleId, default)).SequenceEqual(new byte[] { 1, 2 }))
        throw new Exception("Full avatar fallback failed.");
    try
    {
        await SteamAvatar.Download(http, sampleId + 1, default);
        throw new Exception("Accepted another account's avatar.");
    }
    catch (InvalidDataException) { }
}
// Compare the positions of vertical edges after different blank/solid runs.
for (int start = 0; start <= 128; start++)
{
    var pair = new int[256];
    for (int x = start; x < 128; x++) pair[x] = pair[x + 128] = 1;
    var line = HudAvatar.EncodeRow(pair, 1);
    int offset = line.TakeWhile(c => c == HudAvatar.Glyphs[0]).Count() * HudAvatar.Advance(0);
    int end = line.Sum(c => HudAvatar.Advance(HudAvatar.Glyphs.IndexOf(c)));
    if (System.Text.Encoding.UTF8.GetByteCount(line) > 252 || end > 527 ||
        start < 122 && (offset != start * 4 || end < 512))
        throw new Exception($"HD alignment error at {start}: {offset}..{end}");
}
Console.WriteLine("Variable-width portrait alignment checks passed.");

if (args.Length == 1)
{
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12) };
    byte[] picture = await SteamAvatar.Download(client, ulong.Parse(Path.GetFileNameWithoutExtension(args[0])), default);
    foreach (bool hd in new[] { false, true })
    {
        var avatar = HudAvatar.Decode(picture, hd);
        if (avatar.Rows.Length != (hd ? 32 : 24) ||
            avatar.Rows.Any(rows => rows.Length != (hd ? 8 : 6) ||
                rows.Any(line => System.Text.Encoding.UTF8.GetByteCount(line) > 252)))
            throw new Exception("Portrait exceeds layout capacity.");
        Console.WriteLine($"Steam full image decoded, {avatar.Rows.Length} layers, {avatar.Rows[0].Length} lines per layer.");
    }
}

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

sealed class ProfileFixture(string player, string classic, string vanilla,
    string map = """{"id":77,"name":"kz_moss","state":"approved","courses":[{"name":"Main"}]}""") : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "api.cs2kz.org") throw new Exception("Unexpected profile host.");
        string json = uri.AbsolutePath switch
        {
            "/maps/kz_moss" or "/maps/kz_other" => map,
            "/records" when uri.Query.Contains("&map=77&course=Main&mode=") &&
                uri.Query.EndsWith("&sort_by=time&sort_order=ascending&limit=1") =>
                uri.Query.Contains("mode=classic") ? classic : vanilla,
            _ when uri.AbsolutePath.StartsWith("/players/") => player,
            _ => throw new Exception("Unexpected query.")
        };
        if (json == "timeout") throw new TaskCanceledException();
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}

sealed class AvatarFixture : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        string hash = new('a', 40);
        if (uri.Host == "api.cs2kz.org")
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
                {
                    id = "STEAM_1:1:1",
                    avatar_url = $"https://avatars.steamstatic.com/{hash}_medium.jpg"
                }))
            });
        if (uri.Host == "steamcommunity.com")
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("<profile><steamID64>0</steamID64></profile>") });
        if (uri.AbsolutePath != $"/{hash}_full.jpg") throw new Exception("Requested a thumbnail.");
        if (uri.Host == "avatars.steamstatic.com")
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        if (uri.Host != "avatars.fastly.steamstatic.com") throw new Exception("Unexpected CDN.");
        return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent([1, 2]) });
    }
}
