// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// How long the world's ticks take (0.4.60, your "fix server load weapon speed"): every ten minutes while anyone plays, the
/// average and the longest tick, and how many ran past the 50 ms beat, in the log; a single tick over a quarter of a second
/// is logged at once (at most once a minute). A player's blows, replies and the creatures' steps all wait for the tick.
/// </summary>
internal sealed class TickTimes
{
    private const float ReportSeconds = 600, SlowMilliseconds = 250;
    private double _total, _longest;
    private int _count, _late;
    private float _nextReport = ReportSeconds, _nextSlowWarning;

    public void Record(double milliseconds, int players, float now)
    {
        _total += milliseconds; _count++; _longest = Math.Max(_longest, milliseconds);
        // With the tick profile on (MODAC2_DIAG_TICKS=1): every 15 seconds, where the time went.
        if (TickProfile.On && now >= _nextProfile)
        {
            _nextProfile = now + 15;
            Log.Info($"TICKS {_count - _profiledAt} ticks, {(_total - _profiledTotal) / Math.Max(1, _count - _profiledAt):0.00} ms on average ({players} playing): {TickProfile.Take(_count - _profiledAt)}");
            _profiledAt = _count; _profiledTotal = _total;
        }
        if (milliseconds > GameServer.TickMilliseconds) _late++;
        if (milliseconds >= SlowMilliseconds && now >= _nextSlowWarning)
        {
            _nextSlowWarning = now + 60;
            Log.Info($"A slow world tick: {milliseconds:0} ms ({players} playing); blows and replies waited that long.");
        }
        if (now < _nextReport) return;
        if (players > 0 && _count > 0)
            Log.Info($"World ticks: {_count} in {ReportSeconds / 60:0} min, {_total / _count:0.0} ms on average, the longest {_longest:0} ms, " +
                     $"{_late} past the {GameServer.TickMilliseconds} ms beat ({players} playing).");
        _total = _longest = 0; _count = _late = 0; _nextReport = now + ReportSeconds;
        _profiledAt = 0; _profiledTotal = 0;
    }

    private float _nextProfile = 15;
    private int _profiledAt;
    private double _profiledTotal;
}
