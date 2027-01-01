using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using Sws2Cs2Match.Services;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match
{
    private readonly Dictionary<int, ControlBinding> _bindings = [];
    private readonly Dictionary<int, ControlHud> _rails = [];

    private bool Bound(IPlayer player) => _bindings.TryGetValue(player.PlayerID, out var binding) &&
        player.SessionId == binding.Session;

    private void BindControls(IPlayer player)
    {
        if (!ControlHud.Mounted(Core))
        {
            player.SendChat("缺少比赛控制面板工坊资源 control，请更新工坊。可暂用 !matchpanel 或 !match off。");
            return;
        }
        if (!Bound(player))
        {
            Unbind(player.PlayerID);
            _bindings[player.PlayerID] = new(player.SessionId);
        }
        player.SendChat("长按 E 操作右侧面板，松开收起。输入 !match off 退出比赛模式。");
    }

    private void ReleaseHold(int slot)
    {
        if (_bindings.TryGetValue(slot, out var binding)) binding.Release();
        if (!_rails.Remove(slot, out var hud)) return;
        if (_panels.Remove(slot, out var panel) && binding != null && binding.Session == panel.Session)
            binding.Location = new(panel.State, panel.View, panel.Selected, hud.RosterPage);
        try { hud.Dispose(); }
        catch (Exception ex) { Core.Logger.LogWarning(ex, "释放比赛面板失败，玩家 {Slot}", slot); }
    }

    private void Unbind(int slot)
    {
        ReleaseHold(slot);
        _bindings.Remove(slot);
    }

    private void HoldKey(IOnClientKeyStateChangedEvent args)
    {
        int slot = args.PlayerId;
        if (args.Key != KeyKind.E || !_bindings.TryGetValue(slot, out var binding)) return;
        if (!args.Pressed)
        {
            ReleaseHold(slot);
            return;
        }
        if (_rails.ContainsKey(slot)) return;
        binding.Press(callback => Core.Scheduler.DelayBySeconds(ControlBinding.DelaySeconds, callback), () =>
        {
            if (Core.PlayerManager.GetPlayer(slot) is not { IsValid: true } player ||
                player.SessionId != binding.Session || !Bound(player)) return;
            if (!CanControl(player)) { Unbind(slot); return; }
            if (_queue == null || _menus is not { IsAvailable: true } menus || menus.IsOpen(player) ||
                !ControlHud.Mounted(Core)) return;
            try
            {
                var location = binding.Location.Restore(StateFor(player), _queue);
                var hud = new ControlHud(slot, Core.EntitySystem.CreateEntity<CCSCustomHudLayout>(), location.RosterPage);
                _rails.Add(slot, hud);
                hud.Spawn(Core);
                ShowPanel(player, menus, location.View, selected: location.Selected);
            }
            catch (Exception ex)
            {
                ReleaseHold(slot);
                Core.Logger.LogWarning(ex, "右侧比赛面板打开失败");
            }
        });
    }

    private void HideControlsFromNewClient(IOnClientPutInServerEvent args)
    {
        Unbind(args.PlayerId);
        foreach (var hud in _rails.Values) hud.HideFrom(args.PlayerId);
    }

    private void ControlClick(IOnCustomHudClickedEvent args)
    {
        int slot = args.PlayerId;
        if (!_rails.TryGetValue(slot, out var hud) || args.CustomHudLayout is not { } entity ||
            !hud.Matches(entity) || !_panels.TryGetValue(slot, out var panel) ||
            Core.PlayerManager.GetPlayer(slot) is not { IsValid: true } player || !Bound(player) ||
            _menus is not { IsAvailable: true } menus || !OwnsPanel(player, menus)) return;
        if (!CanControl(player)) { Unbind(slot); return; }
        // Only the rail captures admin input. Queue and roster use separate cursors.
        if (args.ButtonId is "mc_queue_prev" or "mc_queue_next")
        {
            _hud?.NavigateFromRail(slot, args.ButtonId == "mc_queue_prev" ? "sw_prev" : "sw_next");
            return;
        }
        var option = hud.Select(args.ButtonId, panel.Menu, Core.Engine.GlobalVars.MapName, panel.State, panel.View);
        if (option is not { Enabled: true, Selected: { } select }) return;
        // The match builder registers only synchronous actions.
        select(new MenuOptionContext { Player = player, Service = menus, Menu = panel.Menu, Option = option })
            .GetAwaiter().GetResult();
    }
}
