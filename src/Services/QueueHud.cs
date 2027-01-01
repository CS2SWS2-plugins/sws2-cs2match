using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.EntitySystem;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match.Services;

internal sealed class QueueHud(ISwiftlyCore core, MatchQueue queue, bool testMode, Func<IMenuService?> menus, Func<IPlayer, bool> bound, Func<int, ControlHud?> railFor, Standing[]? results = null) : IDisposable
{
    private const string Layout = "panorama/layout/custom_game/sws2cs2menus/menu.vxml_c";
    private const string HdLayout = "panorama/layout/custom_game/sws2cs2match/queue128.vxml_c";
    private const string Preview = "panorama/styles/custom_game/sws2cs2menus/workshop_previews_v3";
    private readonly HttpClient _images = new(new HttpClientHandler { MaxConnectionsPerServer = 3, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 512 * 1024
    };
    private readonly Dictionary<int, (ulong Session, ulong Id, Task<HudAvatar?> Task)> _portraits = [];
    private bool _hd;
    private bool _preview;
    private readonly HttpClient _http = new(new HttpClientHandler { MaxConnectionsPerServer = 3, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 512 * 1024
    };
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<int, (ulong Session, ulong Id, Task<KzProfile> Task, long RetryAt)> _profiles = [];
    private readonly Dictionary<int, QueueCursor> _viewers = [];
    private readonly List<PagePanel> _panels = [];
    private CancellationTokenSource? _timer;
    private Task<int>? _mapId;
    private long _mapRetry;
    private long _retryAt;
    private bool _warned;

    public bool Ready => _panels.Count > 0 && _panels.All(p => p.Entity.IsValidEntity);

    public void Start()
    {
        core.Event.OnClientKeyStateChanged += KeyChanged;
        core.Event.OnCustomHudClicked += Clicked;
        core.Event.OnClientPutInServer += Connected;
        _timer = core.Scheduler.RepeatBySeconds(0.25f, Update);
        Update();
    }

    private void Connected(IOnClientPutInServerEvent args)
    {
        Forget(args.PlayerId);
        foreach (var panel in _panels)
            if (panel.Entity.IsValidEntity) panel.Show(args.PlayerId, false, false);
    }

    public void Forget(int slot)
    {
        _profiles.Remove(slot);
        _portraits.Remove(slot);
        _viewers.Remove(slot);
        foreach (var panel in _panels) panel.Forget(slot);
    }

    private bool Hidden(IPlayer player) => menus() is { IsAvailable: true } service && service.IsOpen(player);

    private QueueCursor? Current(int slot)
    {
        var player = core.PlayerManager.GetPlayer(slot);
        return player is { IsValid: true } && _viewers.TryGetValue(slot, out var cursor) &&
            cursor.Session == player.SessionId ? cursor : null;
    }

    private void KeyChanged(IOnClientKeyStateChangedEvent args)
    {
        if (args.Key != KeyKind.E || Current(args.PlayerId) is not { } cursor) return;
        var player = core.PlayerManager.GetPlayer(args.PlayerId)!;
        cursor.SetKey(args.Pressed && cursor.Interactive(queue.Pages) && !bound(player) && !Hidden(player), Environment.TickCount64);
        if (!args.Pressed)
            foreach (var panel in _panels) panel.Release(args.PlayerId);
    }

    public int PageFor(int slot) => Math.Min(Current(slot)?.Page ?? 0, queue.Pages - 1);

    public void NavigateFromRail(int slot, string button)
    {
        if (!Ready || Current(slot) is not { } cursor || railFor(slot) is not { Valid: true } rail) return;
        cursor.Navigate(button, queue.Pages);
        rail.DrawQueue(cursor.Page, queue.Pages);
    }

    private void Clicked(IOnCustomHudClickedEvent args)
    {
        if (args.ButtonId is not ("sw_prev" or "sw_next" or "sw_close") || !Ready ||
            Current(args.PlayerId) is not { } cursor || cursor.Page >= _panels.Count ||
            args.CustomHudLayout is not { IsValidEntity: true } clicked ||
            _panels[cursor.Page].Entity.Index != clicked.Index ||
            Hidden(core.PlayerManager.GetPlayer(args.PlayerId)!)) return;
        if (args.ButtonId == "sw_close" && results == null) return;
        if (railFor(args.PlayerId) != null)
            NavigateFromRail(args.PlayerId, args.ButtonId);
        else if (_panels[cursor.Page].Active(args.PlayerId))
        {
            cursor.Click(args.ButtonId, queue.Pages, Environment.TickCount64);
            if (cursor.Dismissed)
            {
                var panel = _panels[cursor.Page];
                panel.Release(args.PlayerId);
                panel.Show(args.PlayerId, false, false);
            }
        }
    }

    private bool Mounted(string path) => core.GameFileSystem.FileExists(path, "GAME") ||
        core.GameFileSystem.FileExists(path, "MOD");

    private void Update()
    {
        if (_stop.IsCancellationRequested) return;
        try
        {
            for (int i = queue.Entries.Count - 1; results == null && i >= 0; i--)
            {
                var entry = queue.Entries[i];
                var player = core.PlayerManager.GetPlayer(entry.Slot);
                if (player is not { IsValid: true } || player.SessionId != entry.Session)
                {
                    queue.Remove(entry.Slot);
                    Forget(entry.Slot);
                    continue;
                }
                var name = NameplateLabel.Format(player.Name, entry.Bot, entry.Slot);
                if (name != entry.Name) queue.Rename(i, name);
                if (!entry.Bot) Profile(entry);
            }

            long now = Environment.TickCount64;
            if (!Ready)
            {
                if (now < _retryAt) return;
                _retryAt = now + 5000;
                if (!Mounted(Layout))
                {
                    if (!_warned) core.Logger.LogWarning("比赛队列 HUD 未挂载，请检查 sw_hudstatus。报名仍然有效。");
                    _warned = true;
                    return;
                }
                _preview = Mounted(Preview + ".vcss_c") || Mounted(Preview + ".css");
                bool hd = _preview && Mounted(HdLayout) && Mounted("panorama/styles/custom_game/sws2cs2match/queue128.vcss_c");
                if (hd != _hd) _portraits.Clear();
                _hd = hd;
                core.Logger.LogInformation("队列头像布局 {Layout}", hd ? "128×128" : _preview ? "72×72" : "缺少 v3 预览资源");
                Close();
            }

            while (_panels.Count > queue.Pages)
            {
                _panels[^1].Dispose();
                _panels.RemoveAt(_panels.Count - 1);
            }
            while (_panels.Count < queue.Pages)
            {
                var panel = new PagePanel(core.EntitySystem.CreateEntity<CCSCustomHudLayout>(), _panels.Count);
                _panels.Add(panel);
                panel.Create(testMode, _hd, results != null);
            }

            var visible = new HashSet<PagePanel>();
            foreach (var player in core.PlayerManager.GetAllValidPlayers())
            {
                if (player.IsFakeClient) continue;
                int slot = player.PlayerID;
                if (!_viewers.TryGetValue(slot, out var cursor) || cursor.Session != player.SessionId)
                {
                    foreach (var panel in _panels) panel.Forget(slot);
                    _viewers[slot] = cursor = new QueueCursor(player.SessionId, results != null);
                }
                bool hidden = cursor.Dismissed || Hidden(player);
                bool capture = cursor.Refresh(queue.Pages, hidden || bound(player), now);
                var selected = _panels[cursor.Page];
                foreach (var panel in _panels)
                    if (hidden || panel != selected) panel.Show(slot, false, false);
                if (hidden) continue;
                selected.Show(slot, true, capture);
                visible.Add(selected);
            }
            foreach (var panel in visible) panel.Draw(queue, Profile, Portrait, results);
        }
        catch (Exception ex)
        {
            _retryAt = Environment.TickCount64 + 5000;
            core.Logger.LogWarning(ex, "比赛队列 HUD 刷新失败，将稍后重试。");
            Close();
        }
    }

    private Task<HudAvatar?> Portrait(Runner runner)
    {
        if (runner.Bot || !_preview) return Task.FromResult<HudAvatar?>(null);
        if (!_portraits.TryGetValue(runner.Slot, out var cached) ||
            cached.Session != runner.Session || cached.Id != runner.SteamId)
        {
            cached = (runner.Session, runner.SteamId, LoadPortrait(runner.SteamId, _hd, _stop.Token));
            _portraits[runner.Slot] = cached;
        }
        return cached.Task;
    }

    private async Task<HudAvatar?> LoadPortrait(ulong id, bool hd, CancellationToken token)
    {
        try
        {
            byte[] bytes = await SteamAvatar.Download(_images, id, token).ConfigureAwait(false);
            return await Task.Run(() => HudAvatar.Decode(bytes, hd), token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                core.Logger.LogWarning("队列头像获取失败，SteamID64 {Id}，{Reason}", id, ex.Message);
            return null;
        }
    }

    private KzProfile Profile(Runner runner)
    {
        if (runner.Bot) return KzProfile.Bot;
        if (!_profiles.TryGetValue(runner.Slot, out var cached) ||
            cached.Session != runner.Session || cached.Id != runner.SteamId)
        {
            cached = (runner.Session, runner.SteamId, Lookup(runner.SteamId, _stop.Token), Environment.TickCount64 + 60000);
            _profiles[runner.Slot] = cached;
        }
        else if (cached.Task.IsCompletedSuccessfully && cached.Task.Result.Incomplete &&
            Environment.TickCount64 >= cached.RetryAt)
        {
            cached.Task = Lookup(runner.SteamId, _stop.Token);
            cached.RetryAt = long.MaxValue;
            _profiles[runner.Slot] = cached;
        }
        return cached.Task.IsCompletedSuccessfully ? cached.Task.Result : KzProfile.Loading;
    }

    private Task<KzProfile> Lookup(ulong id, CancellationToken token)
    {
        if (_mapId == null || (_mapId.IsCompletedSuccessfully && _mapId.Result == 0 && Environment.TickCount64 >= _mapRetry))
        {
            _mapRetry = Environment.TickCount64 + 60000;
            _mapId = ResolveMap(core.Engine.GlobalVars.MapName.ToString(), token);
        }
        return KzProfile.Fetch(_http, id, _mapId, token,
            ex => core.Logger.LogWarning("CS2KZ 选手资料查询失败，SteamID64 {Id}，{Reason}", id, ex.Message));
    }

    private async Task<int> ResolveMap(string map, CancellationToken token)
    {
        try
        {
            return await KzProfile.Map(_http, map, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                core.Logger.LogWarning("CS2KZ 地图查询失败，{Map}，{Reason}", map, ex.Message);
            return 0;
        }
    }

    private void Close()
    {
        foreach (var panel in _panels) panel.Dispose();
        _panels.Clear();
        _viewers.Clear();
    }

    public void Dispose()
    {
        core.Event.OnClientKeyStateChanged -= KeyChanged;
        core.Event.OnCustomHudClicked -= Clicked;
        core.Event.OnClientPutInServer -= Connected;
        _timer?.Cancel();
        _stop.Cancel();
        _http.Dispose();
        _images.Dispose();
        _portraits.Clear();
        Close();
        _stop.Dispose();
    }

    private sealed class PagePanel(CCSCustomHudLayout entity, int page) : IDisposable
    {
        public CCSCustomHudLayout Entity => entity;
        private bool _compact;
        private readonly HudAvatar?[] _painted = new HudAvatar?[MatchQueue.PageSize];
        private readonly Dictionary<string, string> _labels = [];
        private readonly Dictionary<(string, string), bool> _classes = [];
        private readonly Dictionary<int, (bool Visible, bool Capture)> _states = [];

        public bool Active(int slot) => _states.GetValueOrDefault(slot).Capture;

        public void Show(int slot, bool visible, bool capture)
        {
            bool known = _states.TryGetValue(slot, out var previous);
            if (known && previous == (visible, capture)) return;
            if (!known || previous.Visible != visible) entity.SetTransmitState(visible, slot);
            if (!known || previous.Capture != capture)
            {
                entity.SetInputCaptureEnabledForPlayer(slot, capture);
                entity.SetHasClassForPlayer(slot, "sw_root", "vote-active", capture ?
                    EHudPanelClassStatus_t.k_eHudPanelClassStatus_HasClass :
                    EHudPanelClassStatus_t.k_eHudPanelClassStatus_DoesNotHaveClass);
            }
            _states[slot] = (visible, capture);
        }

        public void Release(int slot)
        {
            if (Active(slot) && entity.IsValidEntity) Show(slot, true, false);
        }

        public void Forget(int slot)
        {
            Release(slot);
            _states.Remove(slot);
        }

        public void Create(bool testMode, bool hd, bool showClose)
        {
            using var keys = new CEntityKeyValues();
            _compact = !hd;
            keys.SetString("layout", hd ? HdLayout : Layout);
            keys.SetString("targetname", $"sws2_match_queue_{page}");
            entity.DispatchSpawn(keys);
            if (!entity.IsValidEntity) throw new InvalidOperationException("custom_hud_layout spawn failed");
            entity.SetInputCaptureEnabled(false);
            Class("sw_root", "map-vote", true);
            Class("sw_root", "hidden", false);
            Class("sw_close", "hidden", !showClose);
            if (showClose) Text("sw_close_text", "×");
            Text("sw_prev_text", "‹");
            Text("sw_next_text", "›");
            Class("sw_vote_heading", "hidden", false);
            if (!hd)
            {
                foreach (var id in new[] { "sw_vote_timer_box", "sw_keep", "sw_sidebar", "sw_home", "sw_back" })
                    Class(id, "hidden", true);
            }
            Text("sw_vote_eyebrow", testMode ? "CS2KZ   /   测试模式" : "CS2KZ   /   比赛准备");
        }

        public void Draw(MatchQueue queue, Func<Runner, KzProfile> profile, Func<Runner, Task<HudAvatar?>> portrait, Standing[]? results)
        {
            bool painted = false;
            int count = queue.Entries.Count;
            if (results != null)
            {
                Text("sw_vote_eyebrow", $"CS2KZ   /   {queue.Rules.Summary}");
                Text("sw_vote_title", $"比赛成绩  ·  {results.Count(r => r.Rank.HasValue)} / {count} 人完赛");
            }
            else Text("sw_vote_title", $"{(queue.Locked ? "报名已锁定" : "比赛等待队列")}  ·  {count} 人  ·  {queue.Rules.Summary}");
            Class("sw_root", "single-page", queue.Pages == 1);
            Class("sw_prev", "disabled", page == 0);
            Class("sw_next", "disabled", page == queue.Pages - 1);
            Text("sw_page", $"{page + 1} / {queue.Pages}");
            Text("sw_footer", results != null ? (queue.Pages > 1 ? "长按 E 翻页或关闭" : "长按 E 点击右上角 × 关闭") : queue.Locked ? (queue.Pages > 1 ? "报名已锁定 · 长按 E 翻页" : "报名已锁定") : queue.Pages > 1 ? "长按 E 翻页 · !bl 报名" : "聊天输入 !bl 报名参赛");
            for (int i = 0; i < MatchQueue.PageSize; i++)
            {
                int index = page * MatchQueue.PageSize + i;
                string row = $"sw_item{i}";
                Class(row, "hidden", index >= count);
                if (index >= count) continue;

                var entry = queue.Entries[index];
                var result = results?[index];
                var data = result == null ? profile(entry) : KzProfile.Bot;
                string place = result == null ? $"{index + 1:00}" : result.Rank?.ToString("00") ?? "—";
                Text(row + "_text", $"{place}   {entry.Name}");
                Text(row + "_comment", entry.Bot ? "模拟选手 · BOT" : $"SteamID64: {entry.SteamId}");
                Text(row + "_ckz_badge", result?.Time ?? Badge("CKZ", data.Ckz));
                Text(row + "_vnl_badge", result == null ? Badge("VNL", data.Vnl) : "");
                Class(row + "_vnl_badge", "hidden", result != null);
                Class(row + "_ckz_badge", "tier-green", result == null || result.Rank.HasValue);
                Class(row + "_ckz_badge", "tier-amber", result != null && !result.Rank.HasValue);
                Class(row + "_vnl_badge", "tier-amber", true);
                Class(row + "_vote_stat", "hidden", true);
                Class(row + "_vote_meta", "hidden", false);
                Class(row + "_comment", "hidden", false);
                Class(row + "_thumbnail", "hidden", false);
                var task = portrait(entry);
                var image = task.IsCompletedSuccessfully ? task.Result : null;
                Text(row + "_no_image", entry.Bot ? "BOT" : !task.IsCompleted ? "获取中" : image == null ? "获取失败" : "");
                if (image == null || !ReferenceEquals(_painted[i], image))
                    Class(row + "_preview", "sw-preview-ready", false);
                if (image == null) continue;
                if (!ReferenceEquals(_painted[i], image))
                {
                    // Limit network updates to one new portrait per page per tick.
                    if (painted) continue;
                    Paint(row, _painted[i], image);
                    _painted[i] = image;
                    painted = true;
                }
                Class(row + "_preview", "sw-preview-ready", true);
            }
        }

        private string Badge(string mode, string value) => mode + " " +
            (_compact ? value.Replace("分 · PB ", " ").Replace(" · PB ", " ").Replace("分数/PB ", "") : value);

        private void Paint(string row, HudAvatar? old, HudAvatar image)
        {
            for (int i = 0; i < image.Colors.Length; i++)
            {
                string mask = $"{row}_p{i}";
                if (i % HudAvatar.Masks == 0)
                {
                    int band = i / HudAvatar.Masks;
                    if (old != null) Class(mask, old.Backgrounds[band], false);
                    Class(mask, image.Backgrounds[band], true);
                }
                if (old != null) Class(mask, old.Colors[i], false);
                Class(mask, image.Colors[i], true);
                for (int line = 0; line < image.Rows[i].Length; line++)
                {
                    Text($"{mask}_{line}", image.Rows[i][line]);
                }
            }
        }

        private void Text(string id, string value)
        {
            if (_labels.TryGetValue(id, out var old) && old == value) return;
            entity.SetDialogVariableString(id, id, "\u2060" + value);
            _labels[id] = value;
        }

        private void Class(string id, string name, bool enabled)
        {
            if (_classes.TryGetValue((id, name), out bool old) && old == enabled) return;
            entity.SetHasClass(id, name, enabled ? EHudPanelClassStatus_t.k_eHudPanelClassStatus_HasClass :
                EHudPanelClassStatus_t.k_eHudPanelClassStatus_DoesNotHaveClass);
            _classes[(id, name)] = enabled;
        }

        public void Dispose()
        {
            if (!entity.IsValidEntity) return;
            foreach (int slot in _states.Keys.ToArray()) Release(slot);
            entity.Despawn();
        }
    }
}
