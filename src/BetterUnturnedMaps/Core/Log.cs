using System;
using SDG.Unturned;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Thin wrapper over Unturned's log so every line is tagged and searchable in Client.log.</summary>
    internal static class Log
    {
        private const string Prefix = "[BUM] ";

        public static void Info(string msg) => UnturnedLog.info(Prefix + msg);
        public static void Warn(string msg) => UnturnedLog.warn(Prefix + msg);
        public static void Error(string msg) => UnturnedLog.error(Prefix + msg);

        public static void Exception(Exception e, string context)
        {
            UnturnedLog.error(Prefix + context + ": " + e.GetType().Name + ": " + e.Message);
            UnturnedLog.exception(e);
        }
    }
}
