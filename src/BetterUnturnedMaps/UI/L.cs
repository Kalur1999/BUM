using System.Collections.Generic;
using BetterUnturnedMaps.Core;

namespace BetterUnturnedMaps.UI
{
    /// <summary>Text translation. English text is the key; anything not in the table stays English.</summary>
    public static partial class L
    {
        public static string T(string english)
        {
            if (english == null || Settings.Current.Language != "ru") return english;
            return Russian.TryGetValue(english, out var t) ? t : english;
        }

        public static string F(string english, params object[] args) => string.Format(T(english), args);
    }
}
