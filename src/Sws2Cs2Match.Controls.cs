using SwiftlyS2.Shared.Players;
using Sws2Cs2Match.Services;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match
{
    private sealed record OpenPanel(ulong Session, IMenuDefinition Menu, ControlState State, PanelView View);
    private readonly Dictionary<int, OpenPanel> _panels = [];
    private CancellationTokenSource? _refresh;
    private Guid _panelCommand;
    private int _revision;
    private Runner[]? _previous;

    private void LoadControls()
    {
        Core.Event.OnClientKeyStateChanged += HoldKey;
        Core.Event.OnCustomHudClicked += ControlClick;
        Core.Event.OnClientPutInServer += HideControlsFromNewClient;
        _panelCommand = Core.Command.RegisterCommand("matchpanel", context =>
        {
            if (GetMatchAdmin(context) is { } admin) TogglePanel(admin);
        }, registerRaw: true, permission: "", helpText: "打开或关闭比赛控制面板");
        _refresh = Core.Scheduler.RepeatBySeconds(0.25f, RefreshPanels);
    }

    private bool OwnsPanel(IPlayer player, IMenuService menus) =>
        _panels.TryGetValue(player.PlayerID, out var panel) && panel.Session == player.SessionId &&
        (_rails.TryGetValue(player.PlayerID, out var hud)
            ? hud.Valid && Bound(player) && !menus.IsOpen(player)
            : ReferenceEquals(menus.GetCurrentMenu(player), panel.Menu));

    private void TogglePanel(IPlayer player)
    {
        if (_menus is not { IsAvailable: true } menus)
        {
            player.SendChat("比赛面板暂不可用，请检查 sws2-cs2menus。");
            return;
        }
        if (OwnsPanel(player, menus))
        {
            ClosePanel(player, menus);
            return;
        }
        ShowPanel(player, menus, PanelView.Home, true);
    }

    private ControlState StateFor(IPlayer admin)
    {
        var stage = _race != null ? (_race.Running ? MatchStage.Running : MatchStage.Starting) :
            _queue != null ? MatchStage.Registration : _previous != null ? MatchStage.Ended : MatchStage.Idle;
        return new(stage, _revision, _queue?.Entries.Count ?? _previous?.Length ?? 0,
            _queue?.Registered(admin.PlayerID, admin.SessionId, admin.SteamID, false) == true,
            _plates?.TestMode == true, _start.HasValue, _race?.Seconds ?? -1);
    }

    private void RefreshPanels()
    {
        if (_panels.Count == 0) return;
        if (_menus is not { IsAvailable: true } menus)
        {
            foreach (int slot in _rails.Keys.ToArray()) ReleaseHold(slot);
            _panels.Clear();
            return;
        }
        foreach (var (slot, panel) in _panels.ToArray())
        {
            if (Core.PlayerManager.GetPlayer(slot) is not { IsValid: true } player || !OwnsPanel(player, menus))
            {
                ReleaseHold(slot);
                _panels.Remove(slot);
                continue;
            }
            var state = StateFor(player);
            if (!CanControl(player))
            {
                Unbind(slot);
                ClosePanel(player, menus);
                continue;
            }
            if (!_rails.ContainsKey(slot) && panel.State.ShouldReleaseInput(state))
            {
                ClosePanel(player, menus);
                continue;
            }
            if (state == panel.State) continue;
            bool keepView = panel.State.ValidFor(state, panel.View);
            ShowPanel(player, menus, keepView ? panel.View : PanelView.Home);
        }
    }

    private void ShowPanel(IPlayer admin, IMenuService menus, PanelView view, bool opening = false)
    {
        var state = StateFor(admin);
        string title = view switch
        {
            PanelView.Roster => state.Stage == MatchStage.Ended ? "上场选手名单" : "参赛选手",
            PanelView.ConfirmStart => "确认集合选手？",
            PanelView.ConfirmStop => state.Test ? "确认退出测试？" : "确认结束本场？",
            _ => $"比赛控制  ·  {state.Title}"
        };
        var confirm = view is PanelView.ConfirmStart or PanelView.ConfirmStop;
        long openedAt = Environment.TickCount64;
        var builder = menus.CreateMenu(title).Id($"match.control.{view}")
            .Layout(confirm ? MenuLayout.Confirmation : MenuLayout.List)
            .ShowBack(false).ShowClose().CloseOnSelect(false).PageSize(5)
            .Comment($"{Core.Engine.GlobalVars.MapName}   /   {(state.Test ? "Bot 测试" : "CS2KZ")}   /   {state.Count} 人   ·   !matchpanel 收起");

        void Button(string id, string text, string hint, Action<IPlayer> action,
            bool enabled = true, bool destructive = false)
        {
            builder.AddOption(option => option.Id(id).Text(text).Comment(hint).Disabled(!enabled)
                .Tag(new MenuOptionAppearance("", destructive))
                .OnSelected(context =>
                {
                    var player = context.Player;
                    if (!enabled || !player.IsValid || !menus.IsAvailable || !OwnsPanel(player, menus) ||
                        !ReferenceEquals(context.Menu, _panels[player.PlayerID].Menu)) return;
                    if (!CanControl(player, true))
                    {
                        ClosePanel(player, menus);
                        return;
                    }
                    var current = StateFor(player);
                    if (!state.ValidFor(current, view))
                    {
                        player.SendChat("比赛状态已变化，请重新确认。");
                        ShowPanel(player, menus, PanelView.Home);
                        return;
                    }
                    // Ignore the second click of a double-click that opened the confirmation.
                    if (confirm && id != "cancel" && Environment.TickCount64 - openedAt < 350) return;
                    action(player);
                    RefreshPanels();
                }));
        }

        void Home(IPlayer p) => ShowPanel(p, menus, PanelView.Home);
        void Roster() => Button("roster", $"选手名单  ·  {state.Count} 人", "查看报名顺位和 SteamID64",
            p => ShowPanel(p, menus, PanelView.Roster), state.Count > 0 || state.Stage == MatchStage.Registration);
        void Stop() => Button("stop", state.Test ? "退出 Bot 测试" : "结束本场",
            state.Test ? "清除测试队列，恢复测试前的准备状态" : "解除冻结，关闭名牌和起点保护",
            p => ShowPanel(p, menus, PanelView.ConfirmStop), destructive: true);

        if (view == PanelView.Roster)
        {
            Button("home", "返回比赛控制", state.Title, Home);
            if (!state.Test && state.Stage == MatchStage.Registration)
                Button("test", "切换到 Bot 测试", "暂存正式报名队列和起点，退出测试时恢复", p => SetTest(p, true));
            IReadOnlyList<Runner> runners = _queue?.Entries ?? _previous ?? [];
            for (int i = 0; i < runners.Count; i++)
            {
                var runner = runners[i];
                builder.AddOption(o => o.Id($"runner{i}").Text($"{i + 1:00}   {runner.Name}")
                    .Comment(runner.Bot ? "BOT" : $"SteamID64  {runner.SteamId}").Disabled());
            }
        }
        else if (confirm)
        {
            Button("cancel", "返回", "保持当前比赛状态", Home);
            if (view == PanelView.ConfirmStart)
                Button("go", $"集合 {state.Count} 人并开始倒计时", "仅传送报名选手，其他人转入观战。集合后倒计时 10 秒。", p =>
                {
                    StartRace(p);
                    if (_race == null) Home(p);
                }, state.CanStart);
            else
                Button("finish", state.Test ? "确认退出测试" : "确认结束本场", "停止当前流程，恢复正常起点触发。",
                    p => { if (state.Test) SetTest(p, false); else StopRace(p); }, state.CanStop, true);
        }
        else if (!state.CanStop)
        {
            Button("prepare", state.Stage == MatchStage.Ended ? "开启下一场报名" : "开放比赛报名",
                "显示头顶名称和左侧队列，玩家输入 !bl 加入", Prepare);
            Button("test", "进入 Bot 测试", "建立独立报名队列，可添加存活 Bot", p => SetTest(p, true));
            if (state.Stage == MatchStage.Ended) Roster();
        }
        else if (state.Stage == MatchStage.Registration)
        {
            Button("start", "开始比赛", state.CanStart ? "确认选手人数并集合到起点" : "等待选手报名",
                p => ShowPanel(p, menus, PanelView.ConfirmStart), state.CanStart);
            Button("origin", state.ManualStart ? "重新设置起点" : "设当前位置为起点",
                state.ManualStart ? "已设置手动起点，点击覆盖位置和朝向" : "默认查找地图起点，也可站到起点后点击", SetStart);
            Button("join", state.Joined ? "你已报名" : "我也参赛", "未报名的管理员开赛后进入观战", p => Join(p, false), !state.Joined);
            if (state.CanAddBot) Button("bot", "添加一名 Bot", "加入一个尚未报名的存活 Bot", p => Join(p, true));
            else Roster();
            Stop();
        }
        else
        {
            if (state.CanResume)
                Button("resume", "取消开赛并恢复报名", "立即解除冻结，保留本场队列和起点", _ => ResumePreparation(true));
            Roster();
            Stop();
        }

        var menu = builder.Build();
        if (_rails.TryGetValue(admin.PlayerID, out var hud))
        {
            hud.Draw(menu, Core.Engine.GlobalVars.MapName, state);
            _panels[admin.PlayerID] = new(admin.SessionId, menu, state, view);
            return;
        }
        var result = opening ? menus.Open(admin, menu) : menus.ReplaceCurrent(admin, menu);
        if (result == MenuOpenResult.Opened)
            _panels[admin.PlayerID] = new(admin.SessionId, menu, state, view);
        else admin.SendChat("比赛控制面板打开失败，请检查菜单服务。");
    }

    private void ClosePanel(IPlayer player, IMenuService menus)
    {
        if (_rails.ContainsKey(player.PlayerID)) ReleaseHold(player.PlayerID);
        else if (OwnsPanel(player, menus)) menus.Close(player);
        _panels.Remove(player.PlayerID);
    }

    private void CloseControls()
    {
        foreach (int slot in _bindings.Keys.ToArray()) Unbind(slot);
        if (_menus is { IsAvailable: true } menus)
            foreach (int slot in _panels.Keys.ToArray())
                if (Core.PlayerManager.GetPlayer(slot) is { IsValid: true } player) ClosePanel(player, menus);
        _panels.Clear();
    }

    private void UnloadControls()
    {
        Core.Event.OnClientKeyStateChanged -= HoldKey;
        Core.Event.OnCustomHudClicked -= ControlClick;
        Core.Event.OnClientPutInServer -= HideControlsFromNewClient;
        _refresh?.Cancel();
        Core.Command.UnregisterCommand(_panelCommand);
        CloseControls();
    }
}
