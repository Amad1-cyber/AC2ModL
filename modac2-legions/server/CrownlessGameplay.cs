// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Games without the Hollow Crown's records (0.4.72, your "the wrong race started and the selection has a screen of a square, solve").
/// The crown's look is records the Remastery copies add (tools/Remaster/HollowCrown.cs); a game made from the original install lacks
/// them, and given a character wearing the crown it could not draw that character at all: the selection screen showed a square where
/// the character stands, and the world a wrong body. Such a game asks the server for the missing record (CLIDAT_REQUEST_DATA_EVENT,
/// 0x2008C100 for a Human man), so from that request on its account is crownless: everything it is sent leaves the crown's look out
/// (its selection screen, its own body, others' bodies), and what it was just sent goes again without it. The accounts are kept
/// (crownless-accounts.json beside the saved characters) so the next login is right from the start; an account whose game is made
/// a Remastery copy later can be taken off the list by deleting its line.
/// </summary>
internal sealed partial class GameServer
{
    private HashSet<string>? _crownless;

    private string CrownlessPath => Path.Combine(Path.GetDirectoryName(_characters.FilePath) ?? AppContext.BaseDirectory, "crownless-accounts.json");

    private HashSet<string> CrownlessAccounts
    {
        get
        {
            if (_crownless is not null) return _crownless;
            _crownless = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(CrownlessPath))
                    foreach (var account in JsonSerializer.Deserialize<string[]>(File.ReadAllText(CrownlessPath)) ?? []) _crownless.Add(account);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            { Log.Warn($"Crownless accounts could not be read ({ex.Message}); every game is sent the crown's look until one asks for it."); }
            return _crownless;
        }
    }

    /// <summary>Whether this connection's game lacks the Remastery records of the Hollow Crown (listed accounts) or, for this session,
    /// of the armoury's headpieces: it is sent bodies without either.</summary>
    private bool Crownless(Connection client) =>
        client.LacksHeadgear || client.Account is { Length: > 0 } account && CrownlessAccounts.Contains(account);

    /// <summary>A game asked for one of the crown's records: its account is crownless from now on, and it is sent again what showed it.</summary>
    private void MarkCrownless(Connection client)
    {
        if (client.Account is not { Length: > 0 } account || !CrownlessAccounts.Add(account)) return;
        try { File.WriteAllText(CrownlessPath, JsonSerializer.Serialize(CrownlessAccounts.OrderBy(a => a).ToArray())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Crownless accounts could not be saved: {ex.Message}"); }
        Log.Info($"'{account}' plays a game without the Hollow Crown's look (not a Remastery copy): the crown is left off all it is sent.");
        ResendWithoutRemasteryLooks(client);
    }

    /// <summary>
    /// A game asked for one of the armoury's headpiece records (0.4.77; a game that is not a Remastery copy of this release): for this
    /// session its bodies are sent without headgear (or the crown), and what it was just sent goes again. Not kept for the next login,
    /// since the launcher brings the copy up to date (kingsland-headgear.json) and the helmets show from then on.
    /// </summary>
    private void MarkHeadgearless(Connection client)
    {
        if (client.LacksHeadgear) return;
        client.LacksHeadgear = true;
        Log.Info($"'{client.Account}' plays a game without the armoury's headgear records (not an up-to-date Remastery copy): headgear is left off all it is sent this session.");
        ResendWithoutRemasteryLooks(client);
    }

    private void ResendWithoutRemasteryLooks(Connection client)
    {
        if (client.Playing is not { } character) { if (_world is not null) SendCharacterList(client); return; }
        // Its own body again without the crown, and any crowned body it sees.
        client.Send(new RawMessage(0x1009F, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        { w.Write(character.Id); w.Write(character.Instance); w.Write(++client.BehaviorStamp); w.Write(Appearance.VisualDesc(character, crown: false)); })));
        foreach (var other in _clients.Values.Where(o => o != client && o.Playing is { } seen && client.Visible.Contains(seen.Id) &&
                                                         seen.Items.Any(i => i.Equipped == 0x1 && (Appearance.IsHollowCrown(i) || ArmouryOf(i) is not null))))
        {
            var seen = other.Playing!;
            client.Send(new RawMessage(0x1009F, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
            { w.Write(seen.Id); w.Write(seen.Instance); w.Write(other.BehaviorStamp); w.Write(Appearance.VisualDesc(seen, crown: false)); })));
        }
    }
}
