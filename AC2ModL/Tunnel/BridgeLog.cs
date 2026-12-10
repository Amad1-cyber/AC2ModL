using System.IO;
// The bridge sources in this folder are copied from the MOD-AC2S server (AGPL-3.0, server/Tunnel). They write their progress through this
// Log, which the launcher shows in its own log pane.
namespace MODAC2.Server
{
    internal static class Log
    {
        public static event Action<string, bool>? Written;
        public static void Info(string message) => Written?.Invoke(message, false);
        public static void Warn(string message) => Written?.Invoke(message, true);
    }
}
