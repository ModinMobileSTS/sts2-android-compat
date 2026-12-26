using System;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

internal static class LanLobbyCapacity
{
    internal const string EnabledKey = "max_multiplayer_enabled";
    internal const string PlayersKey = "max_multiplayer_players";
    internal const int DefaultPlayers = 4;
    // StartRunLobby cannot embark alone. Both ClientLobbyJoinResponseMessage and
    // LobbyBeginRunMessage encode the entire roster, including the host, in a 3-bit count.
    internal const int MinPlayers = 2;
    internal const int MaxPlayers = (1 << 3) - 1;

    internal static int ReadSelection()
    {
        // Don't rewrite shared preferences just because a built-in LAN menu was opened.
        var players = AndroidSettingsBridge.GetInt(PlayersKey, DefaultPlayers);
        return players <= 0 ? DefaultPlayers : Math.Clamp(players, MinPlayers, MaxPlayers);
    }

    internal static int ForNewRun(bool daily) =>
        daily || !AndroidSettingsBridge.GetBool(EnabledKey, true) ? DefaultPlayers : ReadSelection();

    // LoadRunLobby admits the saved roster using ClientLoadJoinResponseMessage,
    // not the new-lobby codec. Never cut off players in an extended save.
    internal static int ForLoadedRun(int savedPlayers) => Math.Max(savedPlayers, ForNewRun(daily: false));
}
