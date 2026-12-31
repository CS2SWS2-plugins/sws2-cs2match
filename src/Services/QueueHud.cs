using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.EntitySystem;
using SwiftlyS2.Shared.SchemaDefinitions;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match.Services;

internal sealed class QueueHud(ISwiftlyCore core, MatchQueue queue, bool testMode, Func<IMenuService?> menus) : IDisposable
{
    private const string Layout = "panorama/layout/custom_game/sws2cs2menus/menu.vxml_c";
    private const string Preview = "panorama/styles/custom_game/sws2cs2menus/workshop_previews_v3";
    private readonly HttpClient _http = new(new HttpClientHandler { MaxConnectionsPerServer = 3, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 512 * 1024
    };
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<int, Task<HudAvatar>> _pictures = [];
    private readonly Dictionary<int, (ulong Session, bool Hidden)> _visibility = [];
    private readonly HudAvatar?[] _painted = new HudAvatar?[MatchQueue.PageSize];
    private readonly Dictionary<string, string> _labels = [];
    private readonly Dictionary<(string, string), bool> _classes = [];
    private CancellationTokenSource? _timer;
    private CCSCustomHudLayout? _hud;
    private int _page;
    private long _nextPage;
    private long _retryAt;
    private bool _hasImages;
    private bool _warned;

    public bool Ready => _hud is { IsValidEntity: true };

    public void Start()
    {
        _timer = core.Scheduler.RepeatBySeconds(0.25f, Update);
        Update();
    }

    public void ShowPosition(int position)
    {
        _page = (position - 1) / MatchQueue.PageSize;
        _nextPage = Environment.TickCount64 + 8000;
        Update();
    }

    public void Forget(int slot)
    {
        _pictures.Remove(slot);
        _visibility.Remove(slot);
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
                Create();
            }

            // One read-only global layout. Temporarily hide it only from viewers using another menu.
            var service = menus();
            foreach (var viewer in core.PlayerManager.GetAllValidPlayers())
            {
                if (viewer.IsFakeClient) continue;
                bool hidden = service is { IsAvailable: true } && service.IsOpen(viewer);
                var state = (viewer.SessionId, hidden);
                if (!_visibility.TryGetValue(viewer.PlayerID, out var previous) || previous != state)
                {
                    _hud!.SetTransmitState(!hidden, viewer.PlayerID);
                    _visibility[viewer.PlayerID] = state;
                }
            }

            if (_page >= queue.Pages) _page = 0;
            if (now >= _nextPage)
            {
                _page = (_page + 1) % queue.Pages;
                _nextPage = now + 8000;
            }
            Draw();
        }
        catch (Exception ex)
        {
            _retryAt = Environment.TickCount64 + 5000;
            core.Logger.LogWarning(ex, "比赛队列 HUD 刷新失败，将稍后重试。");
            Close();
        }
    }

    private void Create()
    {
        _hud = core.EntitySystem.CreateEntity<CCSCustomHudLayout>();
        using var keys = new CEntityKeyValues();
        keys.SetString("layout", Layout);
        keys.SetString("targetname", "sws2_match_queue");
        _hud.DispatchSpawn(keys);
        if (!Ready) throw new InvalidOperationException("custom_hud_layout spawn failed");
        _hud.SetInputCaptureEnabled(false);
        _labels.Clear();
        _classes.Clear();
        _visibility.Clear();
        Array.Clear(_painted);
        Class("sw_root", "map-vote", true);
        Class("sw_root", "hidden", false);
        Class("sw_root", "single-page", true);
        Class("sw_vote_heading", "hidden", false);
        foreach (var id in new[] { "sw_vote_timer_box", "sw_keep", "sw_sidebar", "sw_close", "sw_prev", "sw_next", "sw_home", "sw_back" })
        {
            Class(id, "hidden", true);
        }
        Text("sw_vote_eyebrow", testMode ? "CS2KZ   /   测试模式" : "CS2KZ   /   比赛准备");
    }

    private void Draw()
    {
        int count = queue.Entries.Count;
        Text("sw_vote_title", $"比赛等待队列  ·  {count} 人已报名");
        string page = queue.Pages > 1 ? $"    {_page + 1}/{queue.Pages} 页 · 自动翻页" : "";
        Text("sw_footer", $"聊天输入 !bl 报名参赛{page}");
        bool painted = false;
        for (int i = 0; i < MatchQueue.PageSize; i++)
        {
            int index = _page * MatchQueue.PageSize + i;
            string row = $"sw_item{i}";
            Class(row, "hidden", index >= count);
            if (index >= count) continue;

            var entry = queue.Entries[index];
            Text(row + "_text", entry.Name);
            Text(row + "_comment", entry.Bot ? "模拟选手 · 等待比赛" : "已报名 · 等待比赛");
            Text(row + "_votes", $"{index + 1:00}");
            Text(row + "_percent", "顺位");
            Class(row + "_vote_stat", "hidden", false);
            Class(row + "_vote_meta", "hidden", true);
            Class(row + "_comment", "hidden", false);
            Class(row + "_thumbnail", "hidden", !_hasImages);
            if (!_hasImages) continue;
            Text(row + "_no_image", entry.Bot ? "BOT" : "KZ");
            if (!_pictures.TryGetValue(entry.Slot, out var task))
            {
                var token = _stop.Token;
                _pictures[entry.Slot] = task = Task.Run(() => Picture(entry, token), token);
            }

            var image = task.IsCompletedSuccessfully ? task.Result : null;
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

    private async Task<HudAvatar> Picture(Runner runner, CancellationToken token)
    {
        if (!testMode && !runner.Bot)
        {
            try
            {
                return await HudAvatar.Download(_http, runner.SteamId, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                core.Logger.LogDebug("使用默认队列头像：{Reason}", ex.Message);
            }
        }
        token.ThrowIfCancellationRequested();
        return HudAvatar.Local(runner.Bot ? (ulong)runner.Slot : runner.SteamId);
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
        _hud!.SetDialogVariableString(id, id, "\u2060" + value);
        _labels[id] = value;
    }

    private void Class(string id, string name, bool enabled)
    {
        if (_classes.TryGetValue((id, name), out bool old) && old == enabled) return;
        _hud!.SetHasClass(id, name, enabled ? EHudPanelClassStatus_t.k_eHudPanelClassStatus_HasClass :
            EHudPanelClassStatus_t.k_eHudPanelClassStatus_DoesNotHaveClass);
        _classes[(id, name)] = enabled;
    }

    private void Close()
    {
        if (_hud is { IsValidEntity: true }) _hud.Despawn();
        _hud = null;
    }

    public void Dispose()
    {
        _timer?.Cancel();
        _stop.Cancel();
        _http.Dispose();
        Close();
        _stop.Dispose();
    }
}
