// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The messenger's records (2 December 2026, your "build the messenger and friends list": "like MSN Gaming Network it is suppose to be a messaging service created for it"):
/// for each account of the world its contacts (the friends list) and the messages that wait for it. Kept on the host in <c>social.json</c> beside the account file, so a
/// contact list follows the account to any PC and a message sent to an account that is not signed in is there when it signs in. No sockets here: <see cref="MessengerHost"/>
/// carries these over the bridge and the Player's Messenger window shows them. Accounts are named without regard to case, as the account file has them.
/// </summary>
internal sealed class MessengerStore
{
    public const int MaxContacts = 50, MaxWaiting = 200, MaxText = 500, MaxPerMinute = 30;

    public sealed class Message
    {
        public long Id { get; set; }
        /// <summary>The sending account; "" for the messenger's own notes ("X added you").</summary>
        public string From { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public string Text { get; set; } = "";
    }

    public sealed class Box
    {
        public List<string> Contacts { get; set; } = new();
        public List<Message> Waiting { get; set; } = new();
        public long Next { get; set; } = 1;
    }

    private readonly string? _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, Box> _boxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<DateTime>> _sent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A store kept in <paramref name="path"/> (read now if it is there), or in memory only when null.</summary>
    public MessengerStore(string? path = null)
    {
        _path = path is null ? null : Path.GetFullPath(path);
        try
        {
            if (_path is not null && File.Exists(_path) && JsonSerializer.Deserialize<Dictionary<string, Box>>(File.ReadAllText(_path)) is { } read)
                foreach (var (account, box) in read) _boxes[account] = box;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { Log.Warn($"The messenger's file could not be read ({ex.Message}); it starts empty."); }
    }

    private Box BoxOf(string account)
    {
        if (!_boxes.TryGetValue(account, out var box)) _boxes[account] = box = new Box();
        return box;
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_boxes));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"The messenger's file could not be written: {ex.Message}"); }
    }

    /// <summary>The account's contacts, in the order they were added.</summary>
    public List<string> Contacts(string account) { lock (_gate) return [.. BoxOf(account).Contacts]; }

    /// <summary>The accounts that have <paramref name="name"/> on their contact lists (who are told when it comes and goes).</summary>
    public List<string> WhoHas(string name)
    {
        lock (_gate) return _boxes.Where(b => b.Value.Contacts.Contains(name, StringComparer.OrdinalIgnoreCase)).Select(b => b.Key).ToList();
    }

    /// <summary>Adds <paramref name="name"/> to the account's contacts: it must be another account of this world (<paramref name="exists"/>), not one already listed; the other is told in a note.</summary>
    public (bool Ok, string Error, Message? Note) AddContact(string owner, string name, Func<string, bool> exists)
    {
        name = name.Trim();
        if (name.Length == 0) return (false, "Type the account name of the friend to add.", null);
        if (name.Equals(owner, StringComparison.OrdinalIgnoreCase)) return (false, "That is your own account.", null);
        if (!exists(name)) return (false, $"There is no account named '{name}' on this world.", null);
        lock (_gate)
        {
            var box = BoxOf(owner);
            if (box.Contacts.Contains(name, StringComparer.OrdinalIgnoreCase)) return (false, $"'{name}' is already on your friends list.", null);
            if (box.Contacts.Count >= MaxContacts) return (false, $"Your friends list holds {MaxContacts} accounts at most.", null);
            box.Contacts.Add(name);
            var note = Note(name, $"{owner} added you to their friends list.");
            Save();
            return (true, "", note);
        }
    }

    public bool RemoveContact(string owner, string name)
    {
        lock (_gate)
        {
            var box = BoxOf(owner);
            var removed = box.Contacts.RemoveAll(c => c.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) Save();
            return removed;
        }
    }

    /// <summary>The messenger's own note for an account (nobody sends it), kept like a message.</summary>
    private Message Note(string to, string text)
    {
        var box = BoxOf(to);
        var note = new Message { Id = box.Next++, From = "", At = DateTimeOffset.UtcNow, Text = text };
        Keep(box, note);
        return note;
    }

    private static void Keep(Box box, Message message)
    {
        box.Waiting.Add(message);
        while (box.Waiting.Count > MaxWaiting) box.Waiting.RemoveAt(0);
    }

    /// <summary>
    /// A message to an account (<paramref name="exists"/> says it is one of this world's): 1 to <see cref="MaxText"/> characters, at most <see cref="MaxPerMinute"/> a minute from one account.
    /// It waits for the receiver until it is acknowledged (<see cref="Acknowledge"/>); the stored message is returned so it can be pushed to the receiver's open sessions.
    /// </summary>
    public (bool Ok, string Error, Message? Message) Send(string from, string to, string text, Func<string, bool> exists, DateTime? now = null)
    {
        to = to.Trim(); text = text.Trim();
        if (text.Length == 0) return (false, "Type a message first.", null);
        if (text.Length > MaxText) return (false, $"A message is {MaxText} characters at most.", null);
        if (!exists(to)) return (false, $"There is no account named '{to}' on this world.", null);
        var clock = now ?? DateTime.UtcNow;
        lock (_gate)
        {
            if (!_sent.TryGetValue(from, out var recent)) _sent[from] = recent = new Queue<DateTime>();
            while (recent.Count > 0 && clock - recent.Peek() > TimeSpan.FromMinutes(1)) recent.Dequeue();
            if (recent.Count >= MaxPerMinute) return (false, "You are sending too fast: wait a moment.", null);
            recent.Enqueue(clock);
            var box = BoxOf(to);
            var message = new Message { Id = box.Next++, From = from, At = DateTimeOffset.UtcNow, Text = text };
            Keep(box, message);
            Save();
            return (true, "", message);
        }
    }

    /// <summary>The messages waiting for the account (not yet acknowledged), oldest first.</summary>
    public List<Message> Waiting(string account) { lock (_gate) return [.. BoxOf(account).Waiting]; }

    /// <summary>The account has them (they are in its Player's records): they stop waiting.</summary>
    public int Acknowledge(string account, IEnumerable<long> ids)
    {
        var set = ids.ToHashSet();
        lock (_gate)
        {
            var removed = BoxOf(account).Waiting.RemoveAll(m => set.Contains(m.Id));
            if (removed > 0) Save();
            return removed;
        }
    }
}
