// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private bool HandleExamineStyleCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (!command.StartsWith("@examinestyle", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } reader) return false;
        var arg = command[13..].Trim();
        if (arg.Length == 0)
        {
            client.Send(Script2002.Chat("Examine text colours: " + string.Join("; ", ExaminationReply.Styles.Select((s, i) => $"{i + 1}: {s.Look}")) +
                $". Yours: {(reader.ExamineColour is >= 1 and <= 4 ? reader.ExamineColour : 1)}. Say @examinestyle N, then examine something again.", 8));
            return true;
        }
        if (!uint.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 4)
        { client.Send(Script2002.Chat("Use @examinestyle 1, 2, 3 or 4.")); return true; }
        reader.ExamineColour = n; _characters.Save();
        client.Send(Script2002.Chat($"Examine text colour {n}: {ExaminationReply.Styles[n - 1].Look}. Examine something again to see it.", 8));
        return true;
    }
}