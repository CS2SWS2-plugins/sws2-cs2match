using SwiftlyS2.Shared;
using SwiftlyS2.Shared.EntitySystem;
using SwiftlyS2.Shared.SchemaDefinitions;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match.Services;

// A private layout only exists for the duration of a single hold.
internal sealed class ControlHud(int slot, CCSCustomHudLayout entity, int rosterPage) : IDisposable
{
    private const string Layout = "panorama/layout/custom_game/sws2cs2match/control.vxml_c";
    private const string Style = "panorama/styles/custom_game/sws2cs2match/control.vcss_c";
    private int _page;
    public int RosterPage { get; private set; } = rosterPage;
    private bool _captured;

    public static bool Mounted(ISwiftlyCore core)
    {
        bool Exists(string file) => core.GameFileSystem.FileExists(file, "GAME") ||
            core.GameFileSystem.FileExists(file, "MOD");
        return Exists(Layout) && Exists(Style);
    }

    public bool Valid => entity.IsValidEntity;
    public bool Matches(CCSCustomHudLayout clicked) => Valid && clicked.IsValidEntity && entity.Index == clicked.Index;

    public void HideFrom(int other)
    {
        if (other != slot && Valid) entity.SetTransmitState(false, other);
    }

    public void Spawn(ISwiftlyCore core)
    {
        using var keys = new CEntityKeyValues();
        keys.SetString("layout", Layout);
        keys.SetString("targetname", $"sws2_match_control_{slot}");
        entity.DispatchSpawn(keys);
        if (!Valid) throw new InvalidOperationException("Control HUD spawn failed.");
        entity.SetInputCaptureEnabled(false);
        foreach (var player in core.PlayerManager.GetAllValidPlayers()) HideFrom(player.PlayerID);
        entity.SetInputCaptureEnabledForPlayer(slot, true);
        _captured = true;
    }

    public void DrawQueue(int page, int pages)
    {
        Class("mc_queue", "hidden", pages <= 1);
        if (pages <= 1) return;
        Text("mc_queue_page", $"比赛队列   {page + 1} / {pages}");
        Class("mc_queue_prev", "disabled", page == 0);
        Class("mc_queue_next", "disabled", page == pages - 1);
    }

    public void Draw(IMenuDefinition menu, string map, ControlState state, PanelView view)
    {
        int pages = Math.Max(1, (menu.Options.Count + 4) / 5);
        if (view == PanelView.Roster) RosterPage = Math.Clamp(RosterPage, 0, pages - 1);
        _page = view == PanelView.Roster ? RosterPage : 0;
        Text("mc_title", menu.Title);
        Text("mc_map", map);
        Text("mc_info", $"{(state.Test ? "BOT · " : "")}{state.Rules.Summary}   ·   {state.Count} 人   ·   {(state.ManualStart ? "手动起点" : "地图起点")}");
        Text("mc_page", $"{_page + 1} / {pages}");
        Class("mc_pages", "hidden", pages == 1);
        Class("mc_prev", "disabled", _page == 0);
        Class("mc_next", "disabled", _page == pages - 1);
        for (int i = 0; i < 5; ++i)
        {
            string key = $"mc_item{i}";
            int index = _page * 5 + i;
            Class(key, "hidden", index >= menu.Options.Count);
            if (index >= menu.Options.Count) continue;
            var option = menu.Options[index];
            Text(key + "_title", option.Text);
            Text(key + "_hint", option.Comment ?? "");
            Class(key, "danger", option.Id is "stop" or "finish" or "remove" or "delete");
            Class(key, "primary", option.Id is "start" or "go" or "resume");
            Class(key, "disabled", !option.Enabled && !option.Id.StartsWith("runner", StringComparison.Ordinal));
        }
    }

    public IMenuOptionDefinition? Select(string id, IMenuDefinition menu, string map, ControlState state, PanelView view)
    {
        if (id is "mc_prev" or "mc_next")
        {
            if (view != PanelView.Roster) return null;
            RosterPage = _page + (id == "mc_prev" ? -1 : 1);
            Draw(menu, map, state, view);
            return null;
        }
        if (id is not ['m', 'c', '_', 'i', 't', 'e', 'm', >= '0' and <= '4']) return null;
        int index = _page * 5 + (id[^1] - '0');
        return index < menu.Options.Count ? menu.Options[index] : null;
    }

    private void Text(string id, string value) => entity.SetDialogVariableString(id, id, "\u2060" + value);

    private void Class(string id, string name, bool on) => entity.SetHasClass(id, name, on ?
        EHudPanelClassStatus_t.k_eHudPanelClassStatus_HasClass : EHudPanelClassStatus_t.k_eHudPanelClassStatus_DoesNotHaveClass);

    public void Dispose()
    {
        if (!Valid) return;
        try
        {
            if (_captured) entity.SetInputCaptureEnabledForPlayer(slot, false);
        }
        finally { entity.Despawn(); }
    }
}
