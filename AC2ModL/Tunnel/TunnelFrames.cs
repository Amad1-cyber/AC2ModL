using System.IO;
using System.Net.WebSockets;

namespace MODAC2.Server;

internal static class TunnelFrames
{
    /// <summary>One complete, bounded binary message. A WebSocket read may return only part of a frame or message.</summary>
    public static async Task<WebSocketReceiveResult> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken cancel)
    {
        var used = 0;
        while (true)
        {
            if (used == buffer.Length) throw new InvalidDataException("Bridge message exceeds its permitted size.");
            var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, used, buffer.Length - used), cancel);
            if (part.MessageType == WebSocketMessageType.Close) return part;
            if (part.MessageType != WebSocketMessageType.Binary) throw new InvalidDataException("Bridge requires binary messages.");
            used += part.Count;
            if (part.EndOfMessage) return new WebSocketReceiveResult(used, part.MessageType, true);
        }
    }
}
