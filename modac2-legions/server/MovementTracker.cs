namespace MODAC2.Server;

/// <summary>
/// Checks how fast a player moves, from the positions its game reports, so moves no runner could make (a client that
/// teleports itself) are noticed and, unless the host chose <c>--movecheck log</c>, refused: the server puts the player back
/// at the last position it accepted.
/// <para>
/// The check is an allowance. Ground covered is paid out of it; it fills at <see cref="MaxSpeed"/> metres a second and holds at
/// most <see cref="BankSeconds"/> of that, and a move may overdraw it by <see cref="MinDistance"/>. So a burst of positions held
/// up by the network (several seconds of running arriving at once) passes, a run of short hops cannot add up to more than the
/// limit, and standing still cannot save up for a long jump. A refused move is not paid for and does not move the accepted
/// position, so the next try starts from the same overdrawn allowance.
/// </para>
/// Only horizontal movement counts (falling is fast and fine). Moves the server makes itself (portal, recall, resurrection,
/// putting a player back) start the check afresh through <see cref="Reset"/>. A move between landblocks where either end is
/// indoors cannot be measured (indoor positions are relative to their own landblock), so it restarts the check there.
/// Each stay's fastest normal speed is also measured, over windows of at least <see cref="Window"/> seconds, for the log.
/// </summary>
internal sealed class MovementTracker
{
    /// <summary>The allowance fills at this many metres a second over the ground. Running is far below it (the fastest real
    /// moves logged so far are 7.3 and 14.1 m/s).</summary>
    public const float MaxSpeed = 25f;

    /// <summary>How far a move may overdraw the allowance before it is refused. Jumps shorter than this are never refused.</summary>
    public const float MinDistance = 25f;

    /// <summary>The allowance holds at most this many seconds of <see cref="MaxSpeed"/> (50 m).</summary>
    public const float BankSeconds = 2f;

    /// <summary>The fastest normal speed is measured over at least this many seconds.</summary>
    public const float Window = 1f;

    /// <summary>The landblock size the server uses for outdoor distances (see WorldPopulation.Distance).</summary>
    private const float Block = 160f;

    private bool _set;
    private uint _cell, _windowCell;
    private float _x, _y, _time, _windowX, _windowY, _windowTime;
    private float _allowance;

    /// <summary>The fastest speed measured over a full window from accepted positions.</summary>
    public float Fastest { get; private set; }

    /// <summary>How many moves were too fast.</summary>
    public int Reported { get; private set; }

    /// <summary>What is left of the allowance after the last accepted position (negative when overdrawn), in metres.</summary>
    public float Allowance => _allowance;

    /// <summary>Starts the check here with an empty allowance (entering the world, or a move the server made).</summary>
    public void Reset(uint cell, float x, float y, float now)
    {
        _set = true;
        _cell = _windowCell = cell; _x = _windowX = x; _y = _windowY = y; _time = _windowTime = now;
        _allowance = 0;
    }

    public void Forget() => _set = false;

    /// <summary>Ground distance in metres, or null when the two positions cannot be compared.</summary>
    public static float? Ground(uint fromCell, float fromX, float fromY, uint toCell, float toX, float toY)
    {
        var a = fromCell & 0xFFFF; var b = toCell & 0xFFFF;
        var dx = toX - fromX; var dy = toY - fromY;
        if (a is > 0 and <= 64 && b is > 0 and <= 64)
        {
            dx += ((int)(toCell >> 24) - (int)(fromCell >> 24)) * Block;
            dy += ((int)((toCell >> 16) & 255) - (int)((fromCell >> 16) & 255)) * Block;
        }
        else if (fromCell >> 16 != toCell >> 16) return null;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Takes one reported position. Returns null when it is accepted (it becomes the accepted position), or the move when it is
    /// too fast: its distance from the accepted position, the seconds since that one, and the speed. A too-fast move is not
    /// accepted; a server that lets it stand anyway calls <see cref="Accept"/>.
    /// </summary>
    public (float Distance, float Seconds, float Speed)? Report(uint cell, float x, float y, float now)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y)) return null;
        if (!_set) { Reset(cell, x, y, now); return null; }
        var seconds = Math.Max(0, now - _time);
        if (Ground(_cell, _x, _y, cell, x, y) is not { } distance) { Reset(cell, x, y, now); return null; }
        var allowance = Math.Min(MaxSpeed * BankSeconds, _allowance + MaxSpeed * seconds) - distance;
        if (allowance < -MinDistance)
        {
            Reported++;
            return (distance, seconds, distance / Math.Max(seconds, 0.25f));
        }
        _allowance = allowance;
        _cell = cell; _x = x; _y = y; _time = now;
        var windowSeconds = now - _windowTime;
        if (windowSeconds >= Window)
        {
            if (Ground(_windowCell, _windowX, _windowY, cell, x, y) is { } covered) Fastest = Math.Max(Fastest, covered / windowSeconds);
            _windowCell = cell; _windowX = x; _windowY = y; _windowTime = now;
        }
        return null;
    }

    /// <summary>Lets a too-fast move stand (the host chose to only log them): the check starts afresh from it.</summary>
    public void Accept(uint cell, float x, float y, float now) => Reset(cell, x, y, now);
}
