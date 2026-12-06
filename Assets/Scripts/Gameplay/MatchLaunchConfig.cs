namespace RTS.Gameplay
{
    public enum LaunchMode
    {
        LocalVsBots = 0,   // single player: you + bots, nothing leaves this PC
        WatchAI = 1,       // you spectate, 4 bots fight
        OnlineHost = 2,    // Unity Relay/Lobby session (or LAN host): open slots for real players
        Client = 3         // joined someone else's lobby
    }

    /// <summary>What the main menu asked for, read by RTSMatchManager when the host's network starts.</summary>
    public static class MatchLaunchConfig
    {
        public static LaunchMode Mode = LaunchMode.LocalVsBots;
        public static string LocalPlayerName = "Oyuncu";
        public static string SessionDisplayName = "";
        public static string JoinCode = "";
        public static bool IsOnline;   // true when the session goes through Unity Relay / Lobby
    }
}
