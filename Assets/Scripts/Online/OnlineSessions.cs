using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
#if RTS_UGS
using Unity.Services.Core;
using Unity.Services.Authentication;
using Unity.Services.Multiplayer;
#endif

namespace RTS.Online
{
    public struct SessionListing
    {
        public string Id;
        public string Name;
        public int Players;
        public int MaxPlayers;
    }

    /// <summary>
    /// Thin wrapper around Unity Gaming Services "Multiplayer Services" sessions (Lobby + Relay).
    /// - CreateAsync: makes a public/private session and starts the Netcode host through Unity Relay
    ///   (no port forwarding, works across the internet), returns a short join code.
    /// - JoinByCodeAsync / JoinByIdAsync: joins and starts the Netcode client through Relay.
    /// - QueryAsync: lists open public games for the lobby browser.
    /// Compiled with RTS_UGS only when com.unity.services.multiplayer is installed (see RTS.Online.asmdef),
    /// otherwise every call fails gracefully with a Turkish explanation and the LAN / single player paths still work.
    /// </summary>
    public static class OnlineSessions
    {
        public static string LastError { get; private set; } = "";
        public static string CurrentCode { get; private set; } = "";
        public static string CurrentName { get; private set; } = "";
        public static bool InSession { get; private set; }
        public static bool IsSignedIn { get; private set; }

        /// <summary>Raised when the session disappears under us (host left, kicked, deleted).</summary>
        public static event Action SessionEnded;

        public static bool PackageInstalled
        {
            get
            {
#if RTS_UGS
                return true;
#else
                return false;
#endif
            }
        }

        private const string NotInstalledMsg =
            "Unity Multiplayer Services paketi yüklü değil. Package Manager'dan 'Multiplayer Services' paketini kur.";

#if RTS_UGS
        private static ISession s_session;
        private static Task s_initTask;

        private static string FriendlyError(Exception e)
        {
            string m = e.Message ?? e.GetType().Name;
            if (m.IndexOf("project", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (m.IndexOf("link", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("cloud", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 m.IndexOf("id", StringComparison.OrdinalIgnoreCase) >= 0))
                return "Proje Unity Cloud'a bağlı değil: Edit > Project Settings > Services'tan projeyi bağla.";
            if (m.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("404", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Oyun bulunamadı. Kodu kontrol et ya da oyun kapanmış olabilir.";
            if (m.IndexOf("full", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Bu oyun dolu.";
            if (m.IndexOf("network", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0)
                return "İnternet bağlantısı kurulamadı. Bağlantını kontrol et.";
            return "Sunucu hatası: " + m;
        }

        private static string RandomProfile()
        {
            // Each game instance gets its own anonymous player, so two copies on one PC
            // (Editor + Build, or Multiplayer Play Mode) can join each other while testing.
            const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
            System.Random r = new System.Random(Environment.TickCount ^ Guid.NewGuid().GetHashCode());
            char[] c = new char[10];
            for (int i = 0; i < c.Length; i++) c[i] = chars[r.Next(chars.Length)];
            return "p" + new string(c);
        }

        private static async Task InitCoreAsync()
        {
            if (UnityServices.State == ServicesInitializationState.Uninitialized)
            {
                InitializationOptions options = new InitializationOptions();
                options.SetProfile(RandomProfile());
                await UnityServices.InitializeAsync(options);
            }
            while (UnityServices.State == ServicesInitializationState.Initializing)
                await Task.Yield();

            if (!AuthenticationService.Instance.IsSignedIn)
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }
#endif

        /// <summary>Initializes Unity Services + anonymous sign-in (once).</summary>
        public static async Task<bool> EnsureSignedInAsync()
        {
#if RTS_UGS
            try
            {
                if (s_initTask == null || s_initTask.IsFaulted) s_initTask = InitCoreAsync();
                await s_initTask;
                IsSignedIn = AuthenticationService.Instance.IsSignedIn;
                return IsSignedIn;
            }
            catch (Exception e)
            {
                LastError = FriendlyError(e);
                Debug.LogWarning("[OnlineSessions] " + e);
                IsSignedIn = false;
                return false;
            }
#else
            await Task.Yield();
            LastError = NotInstalledMsg;
            return false;
#endif
        }

        public static async Task<bool> CreateAsync(string sessionName, bool isPrivate, int maxPlayers)
        {
#if RTS_UGS
            if (!await EnsureSignedInAsync()) return false;
            try
            {
                SessionOptions options = new SessionOptions
                {
                    MaxPlayers = Mathf.Clamp(maxPlayers, 2, 8),
                    Name = string.IsNullOrWhiteSpace(sessionName) ? "İklim Savaşı" : sessionName,
                    IsPrivate = isPrivate
                }.WithRelayNetwork();

                s_session = await MultiplayerService.Instance.CreateSessionAsync(options);
                Hook(s_session);
                return true;
            }
            catch (Exception e)
            {
                LastError = FriendlyError(e);
                Debug.LogWarning("[OnlineSessions] Create failed: " + e);
                return false;
            }
#else
            await Task.Yield();
            LastError = NotInstalledMsg;
            return false;
#endif
        }

        public static async Task<bool> JoinByCodeAsync(string code)
        {
#if RTS_UGS
            if (string.IsNullOrWhiteSpace(code))
            {
                LastError = "Önce katılma kodunu yaz.";
                return false;
            }
            if (!await EnsureSignedInAsync()) return false;
            try
            {
                s_session = await MultiplayerService.Instance.JoinSessionByCodeAsync(code.Trim().ToUpperInvariant());
                Hook(s_session);
                return true;
            }
            catch (Exception e)
            {
                LastError = FriendlyError(e);
                Debug.LogWarning("[OnlineSessions] Join by code failed: " + e);
                return false;
            }
#else
            await Task.Yield();
            LastError = NotInstalledMsg;
            return false;
#endif
        }

        public static async Task<bool> JoinByIdAsync(string sessionId)
        {
#if RTS_UGS
            if (!await EnsureSignedInAsync()) return false;
            try
            {
                s_session = await MultiplayerService.Instance.JoinSessionByIdAsync(sessionId);
                Hook(s_session);
                return true;
            }
            catch (Exception e)
            {
                LastError = FriendlyError(e);
                Debug.LogWarning("[OnlineSessions] Join by id failed: " + e);
                return false;
            }
#else
            await Task.Yield();
            LastError = NotInstalledMsg;
            return false;
#endif
        }

        public static async Task<List<SessionListing>> QueryAsync()
        {
            List<SessionListing> list = new List<SessionListing>();
#if RTS_UGS
            if (!await EnsureSignedInAsync()) return list;
            try
            {
                QuerySessionsResults results = await MultiplayerService.Instance.QuerySessionsAsync(new QuerySessionsOptions { Count = 20 });
                if (results != null && results.Sessions != null)
                {
                    foreach (ISessionInfo info in results.Sessions)
                    {
                        list.Add(new SessionListing
                        {
                            Id = info.Id,
                            Name = info.Name,
                            MaxPlayers = info.MaxPlayers,
                            Players = info.MaxPlayers - info.AvailableSlots
                        });
                    }
                }
            }
            catch (Exception e)
            {
                LastError = FriendlyError(e);
                Debug.LogWarning("[OnlineSessions] Query failed: " + e);
            }
#else
            await Task.Yield();
            LastError = NotInstalledMsg;
#endif
            return list;
        }

        /// <summary>Hides a started game from the browser so nobody joins mid-match.</summary>
        public static async Task CloseToNewPlayersAsync()
        {
#if RTS_UGS
            if (s_session == null || !s_session.IsHost) return;
            try
            {
                IHostSession host = s_session.AsHost();
                host.IsPrivate = true;
                await host.SavePropertiesAsync();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[OnlineSessions] Could not hide session: " + e.Message);
            }
#else
            await Task.Yield();
#endif
        }

        public static async Task LeaveAsync()
        {
#if RTS_UGS
            ISession s = s_session;
            Unhook(s);
            s_session = null;
            InSession = false;
            CurrentCode = "";
            CurrentName = "";
            if (s == null) return;
            try { await s.LeaveAsync(); }
            catch (Exception e) { Debug.LogWarning("[OnlineSessions] Leave: " + e.Message); }
#else
            await Task.Yield();
            InSession = false;
#endif
        }

#if RTS_UGS
        private static void Hook(ISession s)
        {
            if (s == null) return;
            InSession = true;
            CurrentCode = s.Code ?? "";
            CurrentName = s.Name ?? "";
            s.RemovedFromSession += OnRemoved;
            s.Deleted += OnRemoved;
        }

        private static void Unhook(ISession s)
        {
            if (s == null) return;
            s.RemovedFromSession -= OnRemoved;
            s.Deleted -= OnRemoved;
        }

        private static void OnRemoved()
        {
            Unhook(s_session);
            s_session = null;
            InSession = false;
            SessionEnded?.Invoke();
        }
#endif
    }
}
