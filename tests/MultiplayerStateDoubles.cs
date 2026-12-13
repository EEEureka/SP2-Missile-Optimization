using System.Collections.Generic;

namespace Assets.Scripts
{
    internal sealed class Game
    {
        internal static Game Instance = new Game();
        internal readonly NetworkGameManager NetworkGameManager = new NetworkGameManager();
    }
    internal sealed class NetworkGameManager
    {
        internal readonly Lobby SteamLobbyManager = new Lobby();
        internal object LocalPlayer { get; set; }
        internal readonly List<object> RemotePlayers = new List<object>();
    }
    internal sealed class Lobby { internal bool IsInLobby { get; set; } }
}

namespace Assets.Scripts.Flight.UI
{
    internal class FlightUIScript
    {
        internal enum MultiplayerStateType { Server, Client, SinglePlayer }
        internal MultiplayerStateType MultiplayerState = MultiplayerStateType.SinglePlayer;
    }
}
