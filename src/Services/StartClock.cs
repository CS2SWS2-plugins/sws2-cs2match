namespace Sws2Cs2Match.Services;

internal enum StartPhase { Gathering, Countdown, Go, Cancelled }

internal sealed class StartClock(long nowMs)
{
    public const int Duration = 10;
    private long _deadline = nowMs + 5000;
    private long? _started;
    public int Seconds { get; private set; } = Duration;

    public StartPhase Update(long now, int ready, int registered)
    {
        if (registered == 0) return StartPhase.Cancelled;
        if (ready != registered)
        {
            if (_started.HasValue)
            {
                _started = null;
                _deadline = now + 5000;
            }
            return now >= _deadline ? StartPhase.Cancelled : StartPhase.Gathering;
        }

        _started ??= now;
        Seconds = Remaining(now - _started.Value);
        return Seconds == 0 ? StartPhase.Go : StartPhase.Countdown;
    }


    public static int Remaining(long elapsedMs) =>
        Duration - (int)(Math.Clamp(elapsedMs, 0, Duration * 1000) / 1000);

    public static string Message(int seconds)
    {
        if (seconds == 0)
        {
            return "<font class='fontSize-xxl' color='#65FFAB'><b>GO! 比赛开始</b></font>";
        }

        string color = seconds <= 3 ? "#FF5252" : "#FFD66B";
        return $"<font color='#FFFFFF'>比赛即将开始</font><br><font class='fontSize-xxl' color='{color}'><b>{seconds}</b></font>";
    }
}
