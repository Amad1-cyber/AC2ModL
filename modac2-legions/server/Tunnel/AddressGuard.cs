// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Sign-in limits per visitor address (0.4.38, your "improve security on the app"). Wrong passwords already lock an account
/// for five minutes after five tries; this also stops one address from trying many accounts, or from claiming account after
/// account: after <see cref="MaxFailures"/> failed sign-ins within <see cref="Window"/> the address is refused for
/// <see cref="Block"/>, and it may choose passwords for at most <see cref="MaxClaims"/> new accounts an hour. The address is
/// the one Cloudflare reports (CF-Connecting-IP); without one nothing is limited here, so a connection without the header
/// cannot lock everyone else out. Memory stays bounded: old entries are forgotten.
/// </summary>
internal sealed class AddressGuard
{
    public const int MaxFailures = 10, MaxClaims = 5, MaxAddresses = 4096;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10), Block = TimeSpan.FromMinutes(15), ClaimWindow = TimeSpan.FromHours(1);

    private sealed class Record
    {
        public readonly Queue<DateTime> Failures = new();
        public readonly Queue<DateTime> Claims = new();
        public DateTime BlockedUntil;
        public DateTime LastSeen;
    }

    private readonly Dictionary<string, Record> _records = new(StringComparer.Ordinal);

    /// <summary>How many addresses are remembered (never more than <see cref="MaxAddresses"/>).</summary>
    public int Count { get { lock (_records) return _records.Count; } }

    /// <summary>Minutes the address must still wait, or null when it may try.</summary>
    public int? Blocked(string? address, DateTime now)
    {
        if (string.IsNullOrEmpty(address)) return null;
        lock (_records)
            return _records.TryGetValue(address, out var r) && r.BlockedUntil > now ? (int)Math.Ceiling((r.BlockedUntil - now).TotalMinutes) : null;
    }

    /// <summary>A failed sign-in from the address; the one that reaches <see cref="MaxFailures"/> blocks it.</summary>
    public void Failed(string? address, DateTime now)
    {
        if (string.IsNullOrEmpty(address)) return;
        lock (_records)
        {
            var r = Get(address, now);
            Trim(r.Failures, now - Window);
            r.Failures.Enqueue(now);
            if (r.Failures.Count >= MaxFailures) { r.BlockedUntil = now + Block; r.Failures.Clear(); }
        }
    }

    /// <summary>Whether the address may choose a password for one more new account now.</summary>
    public bool MayClaim(string? address, DateTime now)
    {
        if (string.IsNullOrEmpty(address)) return true;
        lock (_records)
        {
            if (!_records.TryGetValue(address, out var r)) return true;
            Trim(r.Claims, now - ClaimWindow);
            return r.Claims.Count < MaxClaims;
        }
    }

    public void Claimed(string? address, DateTime now)
    {
        if (string.IsNullOrEmpty(address)) return;
        lock (_records) Get(address, now).Claims.Enqueue(now);
    }

    private Record Get(string address, DateTime now)
    {
        if (!_records.TryGetValue(address, out var r))
        {
            if (_records.Count >= MaxAddresses) Forget(now);
            _records[address] = r = new Record();
        }
        r.LastSeen = now;
        return r;
    }

    /// <summary>Drops addresses neither blocked nor seen within the claim window; if all are recent, the least recent half.</summary>
    private void Forget(DateTime now)
    {
        foreach (var key in _records.Where(p => p.Value.BlockedUntil <= now && now - p.Value.LastSeen > ClaimWindow).Select(p => p.Key).ToList())
            _records.Remove(key);
        if (_records.Count < MaxAddresses) return;
        foreach (var key in _records.OrderBy(p => p.Value.LastSeen).Take(_records.Count / 2).Select(p => p.Key).ToList())
            _records.Remove(key);
    }

    private static void Trim(Queue<DateTime> times, DateTime since)
    {
        while (times.Count > 0 && times.Peek() < since) times.Dequeue();
    }
}
