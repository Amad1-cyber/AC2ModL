namespace MODAC2.Server;

internal sealed partial class GameServer
{
    internal static bool IsMusicInstrument(SavedItem item) => item.CombatMode is >= 0x41000016 and <= 0x41000019;

    private bool HandleMusicCommand(Connection client, string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || !parts[0].Equals("@music", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length == 2 && parts[1].Equals("stop", StringComparison.OrdinalIgnoreCase))
        { StopMusic(client); client.Send(Script2002.Chat("You stop performing.", 8)); return true; }
        if (parts.Length != 2 || !int.TryParse(parts[1], out var tune) || tune is < 1 or > 10)
        { client.Send(Script2002.Chat("Equip a musical instrument, then use @music 1 through @music 10. @music stop ends the performance.", 8)); return true; }
        if (client.Playing is not { Health: > 0 } who || !client.SceneReady || client.Attacking || Elapsed < client.StunnedUntil)
        { client.Send(Script2002.Chat("Music requires a living character, ready and out of combat.")); return true; }
        if (Elapsed < client.NextEmote)
        { client.Send(Script2002.Chat("Wait a moment before changing the performance.")); return true; }
        var instrument = who.Items.FirstOrDefault(i => i.Equipped == 0x40 && IsMusicInstrument(i));
        if (instrument is null)
        { client.Send(Script2002.Chat("Equip a musical instrument in your main hand first.")); return true; }
        var behavior = 0x410000A5u + (uint)tune;
        if (_world?.Population.Animations.Supports(Appearance.Find(who.Species, who.Sex)!.Visual, instrument.CombatMode, behavior) != true)
        { client.Send(Script2002.Chat("This body and instrument have no installed performance for that tune.")); return true; }
        client.MusicInstrument = instrument.Id; client.MusicBehavior = behavior; client.NextMusic = Elapsed;
        client.NextEmote = Elapsed + 1;
        SetPlayerMode(client, instrument.CombatMode); TickMusic(client);
        foreach (var listener in _clients.Values.Where(c => c == client || c.Visible.Contains(who.Id)))
            listener.Send(Script2002.Chat($"{who.Name} performs tune {tune} on {instrument.Name}.", 0x10));
        return true;
    }

    private void StopMusic(Connection client)
    {
        if (client.MusicBehavior == 0 || client.Playing is not { } who) return;
        var behavior = client.MusicBehavior;
        client.MusicBehavior = 0; client.MusicInstrument = 0;
        BroadcastPlayer(client, new RawMessage(0x10080, AC2RE.Definitions.OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        { w.Write(who.Id); w.Write(who.Instance); w.Write(++client.BehaviorStamp); w.Write(behavior); })));
        SetPlayerMode(client, PeaceMode);
    }

    private void TickMusic(Connection client)
    {
        if (client.MusicBehavior == 0) return;
        if (client.Playing is not { Health: > 0 } who || client.Attacking || Elapsed < client.StunnedUntil ||
            who.Items.All(i => i.Id != client.MusicInstrument || i.Equipped != 0x40))
        { StopMusic(client); return; }
        if (Elapsed < client.NextMusic) return;
        client.NextMusic = Elapsed + 6;
        BroadcastPlayer(client, Behavior(who.Id, who.Instance, ++client.BehaviorStamp, client.MusicBehavior));
    }
}
