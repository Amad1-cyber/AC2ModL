// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// A development world's walk (0.4.68, the real-game check's tour of the checklist: "verify escorts ... in the actual game"): the
/// server walks a character over open land toward a place at a walking pace, a step on the ground every half second, the way the
/// player's own feet would (an escorted giver follows a walk; it is lost behind a teleport). Each step is a move the server makes
/// the game take (its forced position), like a journey within a landblock, without a journey's pause or its scene change.
/// <c>@walk CELL X Y [METRES A SECOND]</c>, <c>@walk escort</c> (to the place of the escort the character is on), <c>@walk stop</c>.
/// </summary>
internal sealed partial class GameServer
{
    private const float WalkStepSeconds = 0.5f, WalkDefaultPace = 2.5f;

    private bool HandleWalkCommand(Connection client, SavedCharacter character, string[] words)
    {
        if (words.Length < 2 || !words[0].Equals("@walk", StringComparison.OrdinalIgnoreCase) || _world is null) return false;
        if (words[1].Equals("stop", StringComparison.OrdinalIgnoreCase))
        { client.WalkTo = null; client.Send(Script2002.Chat("You stop walking (development aid).", 8)); return true; }
        Placement? goal = null;
        var pace = WalkDefaultPace;
        if (words[1].Equals("escort", StringComparison.OrdinalIgnoreCase))
            goal = _escorts.Values.FirstOrDefault(e => e.CharacterId == character.Id)?.Quest.Destination;
        else if (words.Length >= 4 &&
                 uint.TryParse(words[1].Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var cell) &&
                 float.TryParse(words[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) &&
                 float.TryParse(words[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y))
        {
            goal = new Placement(OutdoorGrid.CellAt(cell >> 16, x, y), x, y, 0, 0);
            if (words.Length >= 5 && float.TryParse(words[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var wanted))
                pace = Math.Clamp(wanted, 0.5f, 6f);
        }
        if (goal is null || !OutdoorGrid.IsOutdoor(goal.Cell) || !OutdoorGrid.IsOutdoor(Position(character).Cell))
        {
            client.Send(Script2002.Chat("Use @walk CELL X Y [metres a second] over open land, @walk escort (to your escort's place) or @walk stop.", 8));
            return true;
        }
        if (character.Health == 0) { client.Send(Script2002.Chat("You must be alive to walk.")); return true; }
        client.WalkTo = goal; client.WalkPace = pace; client.NextWalkStep = Elapsed;
        var far = WorldPopulation.Distance(Position(character), goal);
        client.Send(Script2002.Chat($"You set out on foot, {far:0} m to go (development aid).", 8));
        Log.Info($"{character.Name} sets out on foot to cell 0x{goal.Cell:X8} ({goal.X:0.0}, {goal.Y:0.0}), {far:0} m (development aid).");
        return true;
    }

    /// <summary>Each tick: every walk takes its next step, or ends (arrived, dead, gone, or the way is blocked).</summary>
    private void TickWalks(float elapsed)
    {
        if (_world is null) return;
        foreach (var client in _clients.Values)
        {
            if (client.WalkTo is not { } goal || elapsed < client.NextWalkStep) continue;
            if (client.Playing is not { } character || character.Health == 0 || !client.SceneReady) { client.WalkTo = null; continue; }
            client.NextWalkStep = elapsed + WalkStepSeconds;
            var here = Position(character);
            var gx = (float)((goal.Cell >> 24) * OutdoorGrid.Block + goal.X - ((here.Cell >> 24) * OutdoorGrid.Block + here.X));
            var gy = (float)((((goal.Cell >> 16) & 255) * OutdoorGrid.Block + goal.Y) - (((here.Cell >> 16) & 255) * OutdoorGrid.Block + here.Y));
            var left = MathF.Sqrt(gx * gx + gy * gy);
            if (left <= 1f || !OutdoorGrid.IsOutdoor(here.Cell))
            {
                client.WalkTo = null; _characters.Save();
                Log.Info($"{character.Name} walked to cell 0x{here.Cell:X8} ({here.X:0.0}, {here.Y:0.0}) (development aid).");
                continue;
            }
            var step = Math.Min(left, client.WalkPace * WalkStepSeconds);
            var (cell, x, y) = OutdoorGrid.Offset(here.Cell, here.X, here.Y, gx / left * step, gy / left * step);
            var heading = (byte)((int)MathF.Round(MathF.Atan2(gx, gy) / (2 * MathF.PI) * 256) & 255); // 0 north, 64 east
            var spot = new Placement(cell, x, y, here.Z, heading);
            spot = _world.Population.Surfaces.NearestGround(spot) ?? spot;
            WalkStep(client, character, spot with { Heading = heading });
        }
    }

    /// <summary>One step of a walk: the character's place, told to the game as a move it makes (and to those who see it).</summary>
    private void WalkStep(Connection client, SavedCharacter character, Placement step)
    {
        if (step.Cell >> 16 != Position(character).Cell >> 16) client.TeleportStamp++;
        else client.ForceStamp++;
        client.PositionStamp++;
        character.Position = step;
        client.Movement.Reset(step.Cell, step.X, step.Y, Elapsed); // a move the server made is not the player's speed
        BroadcastPlayerPosition(client, step, ((uint)step.Heading << 24) | 0x007F7F7Fu);
        client.Send(ForcedMove(client, step));
        RefreshScene(client);
    }
}
