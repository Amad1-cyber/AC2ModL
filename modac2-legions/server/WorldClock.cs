namespace MODAC2.Server;

/// <summary>
/// The world's clock. The 2002 game draws day and night from the server time it is sent (each packet's time sync), using
/// the day length in its GameTime record (portal.dat 0x35000000: 7,347 seconds). A server that starts its time at zero puts
/// every restart back at the same hour. Here the time starts at the point of the day the real clock has reached since a fixed
/// date, so the hour carries on across restarts (and while the server is off), the same for every server. Only the time of
/// day is carried: the value stays below one game day plus the time the server has been up, as small as before, because the
/// game keeps some times in single precision.
/// </summary>
internal static class WorldClock
{
    /// <summary>One game day in seconds (GameTime record 0x35000000).</summary>
    public const double DayLength = 7347;

    /// <summary>The date the world's days are counted from (any fixed date works; this one is before the first release).</summary>
    public static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The server time a server started at <paramref name="now"/> begins with: how far into its day the world is.</summary>
    public static double StartAt(DateTimeOffset now)
    {
        var into = (now - Epoch).TotalSeconds % DayLength;
        return into < 0 ? into + DayLength : into;
    }

    /// <summary>
    /// The GameTime record's zero_time_of_year (portal.dat 0x35000000: 4,893 s). The game adds it to the server time before it
    /// takes the time of day, so server time 0 is two thirds through the game's day (16:00), not midnight. Before build 172 the
    /// log's hour and World Craft's start hour left it out and were 16 hours off: a world started "at 12:36" showed the night sky
    /// (seen in the real game, 4 December 2026).
    /// </summary>
    public const double ZeroTime = 4893;

    /// <summary>How far through its day the world is at this server time, from 0 to 1, as the game draws it (0.5 is noon).</summary>
    public static double DayFraction(double serverTime)
    {
        var into = (serverTime + ZeroTime) % DayLength;
        return (into < 0 ? into + DayLength : into) / DayLength;
    }

    /// <summary>The server time (within one day) at which the game draws <paramref name="hour"/> o'clock (0-24).</summary>
    public static double ServerTimeAt(double hour)
    {
        var at = (hour / 24 * DayLength - ZeroTime) % DayLength;
        return at < 0 ? at + DayLength : at;
    }

    /// <summary>Hours and minutes on a 24-hour face, for the log.</summary>
    public static string Describe(double serverTime)
    {
        var minutes = (int)(DayFraction(serverTime) * 24 * 60);
        return $"{minutes / 60:00}:{minutes % 60:00} of the world's day ({DayLength / 60:0} real minutes long)";
    }
}
