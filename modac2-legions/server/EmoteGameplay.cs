// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed record EmoteDefinition(uint Token, string Command, string SelfText, uint Behavior, uint[] Parameters);

internal static class EmoteCatalog
{
    public static Dictionary<uint, EmoteDefinition> Load(DatReader portal, Func<StringInfo?, string> resolve)
    {
        var result = new Dictionary<uint, EmoteDefinition>();
        var record = new DataId(0x70000397); // installed PrefabEmoteTable (two words), EmoteInfo (five)
        if (!portal.contains(record) || WState.Read(portal.readFileBytes(record)) is not { Count: > 0 } members ||
            members[0].Fields is not { Length: 2 } root || WState.HashAt(members, root[0]) is not { Count: > 0 } table) return result;
        foreach (var (token, id) in table)
        {
            if (WState.Find(members, id)?.Fields is not { Length: 5 } info ||
                WState.Find(members, info[3])?.Native is not { Length: >= 2 and <= 32 } parameters ||
                (parameters[0] & 1) == 0) continue;
            var command = resolve(WState.Find(members, info[4])?.Text).Trim();
            if (command.Length == 0) continue;
            result[token] = new(token, command, resolve(WState.Find(members, info[1])?.Text).Trim(), parameters[1], parameters);
        }
        return result;
    }
}

internal sealed partial class GameServer
{
    private void PerformEmote(Connection client, uint token)
    {
        if (_world?.Population.Emotes.GetValueOrDefault(token) is not { } emote)
        { client.Send(Script2002.Chat("That emote is unavailable in the installed game data. @emotes lists supported commands.")); return; }
        if (client.Playing is not { Health: > 0 } who || !client.SceneReady || client.Attacking || Elapsed < client.StunnedUntil)
        { client.Send(Script2002.Chat("Emotes require a living character, ready and out of combat.")); return; }
        if (Elapsed < client.NextEmote) { client.Send(Script2002.Chat("Wait a moment before another emote.")); return; }
        if (!_world.Population.Animations.Supports(Appearance.Find(who.Species, who.Sex)!.Visual, PeaceMode, emote.Behavior))
        { client.Send(Script2002.Chat("This body has no installed animation for that emote.")); return; }
        client.NextEmote = Elapsed + 1;
        BroadcastPlayer(client, new RawMessage(0x1007F, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(who.Id); w.Write(who.Instance); w.Write(++client.BehaviorStamp);
            foreach (var word in emote.Parameters) w.Write(word);
        })));
        if (emote.SelfText.Length > 0) client.Send(Script2002.Chat(emote.SelfText, 8));
    }

    private bool HandleEmoteCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (command.Equals("@emotes", StringComparison.OrdinalIgnoreCase))
        {
            client.Send(Script2002.Chat("Installed emotes (@emote NAME, or the native emote menu): " +
                string.Join(", ", _world!.Population.Emotes.Values.OrderBy(e => e.Command).Select(e => e.Command)) + ".", 8));
            return true;
        }
        if (Word(command, "@emote") is not { } name) return false;
        var emote = _world!.Population.Emotes.Values.FirstOrDefault(e => e.Command.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (emote is null) client.Send(Script2002.Chat("Choose an installed command from @emotes."));
        else PerformEmote(client, emote.Token);
        return true;
    }
}
