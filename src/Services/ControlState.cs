namespace Sws2Cs2Match.Services;

internal enum MatchStage { Idle, Registration, Starting, Running, Ended }
internal enum PanelView { Home, Registration, Rules, Mode, Type, Roster, Runner, ConfirmRemove, ConfirmRestart, ConfirmStart, ConfirmStop }

internal readonly record struct ControlState(MatchStage Stage, int Revision, int Count, bool Joined,
    bool Test, bool ManualStart, int Seconds, int RosterVersion = 0, bool Locked = false, MatchRules Rules = default)
{
    public bool CanStart => Stage == MatchStage.Registration && Count > 0;
    public bool CanStop => Stage is MatchStage.Registration or MatchStage.Starting or MatchStage.Running;
    public bool CanResume => Stage == MatchStage.Starting;
    public bool CanAddBot => Test && Stage == MatchStage.Registration;

    public string Title => Stage switch
    {
        MatchStage.Registration => Locked ? "报名已锁定" : "报名中",
        MatchStage.Starting when Seconds > 0 => $"倒计时 {Seconds} 秒",
        MatchStage.Starting => "集合中",
        MatchStage.Running => "比赛进行中",
        MatchStage.Ended => "本场已结束",
        _ => "赛前准备"
    };

    // A changing countdown must not invalidate the confirmation on every tick.
    public bool SameRound(ControlState other) => Revision == other.Revision && Stage == other.Stage;

    public bool ValidFor(ControlState next, PanelView view) =>
        SameRound(next) && (view is not (PanelView.ConfirmStart or PanelView.ConfirmRestart or PanelView.ConfirmRemove or PanelView.Runner) ||
            (Count == next.Count && RosterVersion == next.RosterVersion));

    public bool ShouldReleaseInput(ControlState next) => Stage == MatchStage.Registration &&
        next.Joined && next.Stage is MatchStage.Starting or MatchStage.Running;
}

// A queued callback from a previous press must never open a newer session's HUD.
internal sealed class ControlBinding(ulong session)
{
    public const float DelaySeconds = 0.2f;
    public ulong Session { get; } = session;
    private CancellationTokenSource? _timer;

    public void Press(Func<Action, CancellationTokenSource> schedule, Action open)
    {
        if (_timer != null) return;
        CancellationTokenSource? pending = null;
        pending = schedule(() =>
        {
            if (pending != _timer) return;
            _timer = null;
            open();
        });
        _timer = pending;
    }

    public void Release()
    {
        var timer = _timer;
        _timer = null;
        timer?.Cancel();
    }
}
