namespace MODAC2.Server;

internal sealed partial class GameServer
{
    // The 6330 client uses GUN; its WM_Communication has no RefreshChannels (0x1E).
    // These rooms use the captured Say request and the installed DisplayStringInfo handler.
    private bool HandleChatCommand(Connection client, string text)
    {
        var parts = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        var action = parts[0].ToLowerInvariant();
        var argument = parts.Length > 1 ? parts[1] : "";
        if (action is not ("@chat" or "@channels" or "@general" or "@trade" or "@lfg")) return false;
        if (client.Playing is not { } character) return true;
        if (action is "@chat" or "@channels")
        {
            var request = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (request.Length == 2 && request[0].ToLowerInvariant() is "join" or "leave" or "who")
            {
                var room = request[1].ToLowerInvariant();
                if (room is not ("general" or "trade" or "lfg"))
                { client.Send(Script2002.Chat("Choose general, trade or lfg.", 8)); return true; }
                if (request[0].Equals("who", StringComparison.OrdinalIgnoreCase))
                {
                    var names = _clients.Values.Where(c => c.Playing is not null && c.ChatChannels.Contains(room))
                        .Select(c => c.Playing!.Name).Order(StringComparer.OrdinalIgnoreCase);
                    client.Send(Script2002.Chat($"[{room}] Online: {string.Join(", ", names)}.", 8));
                }
                else
                {
                    if (request[0].Equals("join", StringComparison.OrdinalIgnoreCase)) client.ChatChannels.Add(room);
                    else client.ChatChannels.Remove(room);
                    client.Send(Script2002.Chat($"[{room}] {(client.ChatChannels.Contains(room) ? "Joined" : "Left")}. Membership lasts for this login.", 8));
                }
                return true;
            }
            client.Send(Script2002.Chat("World chat: @general MESSAGE, @trade MESSAGE, @lfg MESSAGE. " +
                "@chat join|leave|who general|trade|lfg. Joined: " + string.Join(", ", client.ChatChannels.Order()) + ".", 8));
            return true;
        }
        var channel = action[1..];
        if (!client.ChatChannels.Contains(channel))
        { client.Send(Script2002.Chat($"Join with @chat join {channel} first.", 8)); return true; }
        if (argument.Length == 0)
        { client.Send(Script2002.Chat($"Use @{channel} MESSAGE to speak to the world.", 8)); return true; }
        if (Elapsed < client.NextChannelMessage)
        { client.Send(Script2002.Chat("Please wait a second before sending another channel message.", 8)); return true; }
        client.NextChannelMessage = Elapsed + 1;
        foreach (var listener in _clients.Values.Where(c => c.SceneReady && c.Playing is not null && c.ChatChannels.Contains(channel)))
            listener.Send(Script2002.Chat($"[{channel}] {character.Name}: {argument}", 8));
        Log.Info($"Chat [{channel}]: {character.Name}: {argument}");
        return true;
    }
}
