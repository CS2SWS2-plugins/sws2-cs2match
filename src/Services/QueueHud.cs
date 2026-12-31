using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.EntitySystem;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match.Services;

internal sealed class QueueHud(ISwiftlyCore core, MatchQueue queue, bool testMode, Func<IMenuService?> menus) : IDisposable
{
    private const string Layout = "panorama/layout/custom_game/sws2cs2menus/menu.vxml_c";
    private const string Preview = "panorama/styles/custom_game/sws2cs2menus/workshop_previews_v3";
    private readonly string _avatarDirectory = Path.Combine(core.PluginPath, "resources", "avatars");
    private readonly HttpClient _http = new(new HttpClientHandler { MaxConnectionsPerServer = 3, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 512 * 1024
    };
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<int, (ulong Session, ulong Id, Task<HudProfile> Task, long RetryAt)> _pictures = [];
    private readonly Dictionary<int, QueueCursor> _viewers = [];
    private readonly List<PagePanel> _panels = [];
    private CancellationTokenSource? _timer;
    private long _retryAt;
    private bool _hasImages;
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
        _pictures.Remove(slot);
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
        cursor.SetKey(args.Pressed && queue.Pages > 1 && !Hidden(core.PlayerManager.GetPlayer(args.PlayerId)!), Environment.TickCount64);
        if (!args.Pressed)
            foreach (var panel in _panels) panel.Release(args.PlayerId);
    }

    private void Clicked(IOnCustomHudClickedEvent args)
    {
        if (args.ButtonId is not ("sw_prev" or "sw_next") || !Ready ||
            Current(args.PlayerId) is not { } cursor || cursor.Page >= _panels.Count ||
            args.CustomHudLayout is not { IsValidEntity: true } clicked ||
            _panels[cursor.Page].Entity.Index != clicked.Index || !_panels[cursor.Page].Active(args.PlayerId) ||
            Hidden(core.PlayerManager.GetPlayer(args.PlayerId)!)) return;
        cursor.Click(args.ButtonId, queue.Pages, Environment.TickCount64);
    }

    private bool Mounted(string path) => core.GameFileSystem.FileExists(path, "GAME") ||
        core.GameFileSystem.FileExists(path, "MOD");

    private void Update()
    {
        if (_stop.IsCancellationRequested) return;
        try
        {
            for (int i = queue.Entries.Count - 1; i >= 0; i--)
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
                if (!entry.Bot && _hasImages) Profile(entry);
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
                _hasImages = Mounted(Preview + ".vcss_c") || Mounted(Preview + ".css");
                if (!_hasImages) core.Logger.LogWarning("队列头像需要新版 workshop_previews_v3，当前仅显示文字。");
                Close();
            }

            // Share the expensive thumbnail masks only among viewers of the same page.
            while (_panels.Count > queue.Pages)
            {
                _panels[^1].Dispose();
                _panels.RemoveAt(_panels.Count - 1);
            }
            while (_panels.Count < queue.Pages)
            {
                var panel = new PagePanel(core.EntitySystem.CreateEntity<CCSCustomHudLayout>(), _panels.Count);
                _panels.Add(panel);
                panel.Create(testMode);
            }

            var visible = new HashSet<PagePanel>();
            foreach (var player in core.PlayerManager.GetAllValidPlayers())
            {
                if (player.IsFakeClient) continue;
                int slot = player.PlayerID;
                if (!_viewers.TryGetValue(slot, out var cursor) || cursor.Session != player.SessionId)
                {
                    foreach (var panel in _panels) panel.Forget(slot);
                    _viewers[slot] = cursor = new QueueCursor(player.SessionId);
                }
                bool hidden = Hidden(player);
                bool capture = cursor.Refresh(queue.Pages, hidden, now);
                var selected = _panels[cursor.Page];
                foreach (var panel in _panels)
                    if (hidden || panel != selected) panel.Show(slot, false, false);
                if (hidden) continue;
                selected.Show(slot, true, capture);
                visible.Add(selected);
            }
            foreach (var panel in visible) panel.Draw(queue, _hasImages, Profile);
        }
        catch (Exception ex)
        {
            _retryAt = Environment.TickCount64 + 5000;
            core.Logger.LogWarning(ex, "比赛队列 HUD 刷新失败，将稍后重试。");
            Close();
        }
    }

    private HudProfile? Profile(Runner runner)
    {
        if (!_pictures.TryGetValue(runner.Slot, out var cached) || cached.Session != runner.Session || cached.Id != runner.SteamId)
        {
            var token = _stop.Token;
            cached = (runner.Session, runner.SteamId, Task.Run(() => Picture(runner, token), token), Environment.TickCount64 + 60000);
            _pictures[runner.Slot] = cached;
        }
        else if (cached.Task.IsCompletedSuccessfully && cached.Task.Result.Avatar == null &&
            Environment.TickCount64 >= cached.RetryAt)
        {
            var token = _stop.Token;
            cached.Task = Task.Run(() => Picture(runner, token), token);
            cached.RetryAt = long.MaxValue;
            _pictures[runner.Slot] = cached;
        }
        return cached.Task.IsCompletedSuccessfully ? cached.Task.Result : null;
    }

    private async Task<HudProfile> Picture(Runner runner, CancellationToken token)
    {
        if (runner.Bot) return new HudProfile(null, HudAvatar.Local((ulong)runner.Slot));
        return await HudAvatar.Load(_http, runner.SteamId, _avatarDirectory,
            reason => core.Logger.LogWarning("队列头像 {SteamId} 加载异常：{Reason}", runner.SteamId, reason),
            token, Environment.GetEnvironmentVariable("SWS2_MATCH_STEAM_API_KEY")).ConfigureAwait(false);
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
        Close();
        _stop.Dispose();
    }

    private sealed class PagePanel(CCSCustomHudLayout entity, int page) : IDisposable
    {
        public CCSCustomHudLayout Entity => entity;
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

        public void Create(bool testMode)
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("layout", Layout);
            keys.SetString("targetname", $"sws2_match_queue_{page}");
            entity.DispatchSpawn(keys);
            if (!entity.IsValidEntity) throw new InvalidOperationException("custom_hud_layout spawn failed");
            entity.SetInputCaptureEnabled(false);
            Class("sw_root", "map-vote", true);
            Class("sw_root", "hidden", false);
            Text("sw_prev_text", "‹");
            Text("sw_next_text", "›");
            Class("sw_vote_heading", "hidden", false);
            foreach (var id in new[] { "sw_vote_timer_box", "sw_keep", "sw_sidebar", "sw_close", "sw_home", "sw_back" })
            {
                Class(id, "hidden", true);
            }
            Text("sw_vote_eyebrow", testMode ? "CS2KZ   /   测试模式" : "CS2KZ   /   比赛准备");
        }

        public void Draw(MatchQueue queue, bool hasImages, Func<Runner, HudProfile?> profile)
        {
            int count = queue.Entries.Count;
            Text("sw_vote_title", $"比赛等待队列  ·  {count} 人已报名");
            Class("sw_root", "single-page", queue.Pages == 1);
            Class("sw_prev", "disabled", page == 0);
            Class("sw_next", "disabled", page == queue.Pages - 1);
            Text("sw_page", $"{page + 1} / {queue.Pages}");
            Text("sw_footer", queue.Pages > 1 ? "长按 E 用鼠标翻页 · !bl 报名" : "聊天输入 !bl 报名参赛");
            bool painted = false;
            for (int i = 0; i < MatchQueue.PageSize; i++)
            {
                int index = page * MatchQueue.PageSize + i;
                string row = $"sw_item{i}";
                Class(row, "hidden", index >= count);
                if (index >= count) continue;

                var entry = queue.Entries[index];
                var data = profile(entry);
                string label = string.IsNullOrWhiteSpace(data?.Name) ? entry.Name :
                    NameplateLabel.Format(data.Name, false, entry.Slot);
                Text(row + "_text", label);
                Text(row + "_comment", entry.Bot ? "模拟选手 · BOT" : $"SteamID: {entry.SteamId}");
                Text(row + "_votes", $"{index + 1:00}");
                Text(row + "_percent", "顺位");
                Class(row + "_vote_stat", "hidden", false);
                Class(row + "_vote_meta", "hidden", true);
                Class(row + "_comment", "hidden", false);
                Class(row + "_thumbnail", "hidden", !hasImages);
                if (!hasImages) continue;
                Text(row + "_no_image", entry.Bot ? "BOT" : data == null ? "加载中" : data.Avatar == null ? "头像获取失败" : "");
                var image = data?.Avatar;
                if (ReferenceEquals(_painted[i], image))
                {
                    Class(row + "_preview", "sw-preview-ready", image != null);
                    continue;
                }
                Class(row + "_preview", "sw-preview-ready", false);
                if (painted || image is null) continue;
                Paint(row, _painted[i], image);
                _painted[i] = image;
                painted = true;
            }
        }

        private void Paint(string row, HudAvatar? old, HudAvatar image)
        {
            for (int i = 0; i < HudAvatar.Layers; i++)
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
            Class(row + "_preview", "sw-preview-ready", true);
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
