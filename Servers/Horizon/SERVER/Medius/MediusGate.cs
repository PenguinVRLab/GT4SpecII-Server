// GT4SpecII-Server: which Medius messages an outside client may send. No dependency but the base library, so a check
// can link it on its own.
//
// The Medius servers (MUIS, MAS, MLS, MPS, MMS) carry handlers for about 190 message types written for dozens of games.
// This server is for Gran Turismo 4 (application id 10782), which sends a few of them. Every handler GT4 never uses is
// code an outside client can reach and nobody has exercised, so the gate below refuses them before they run:
//
//   * A connection from loopback is the server's own (the embedded DME registers with MPS and MAS over loopback): it is
//     not gated.
//   * From outside loopback, an application id other than GT4's is refused unless the operator lists it in
//     GTB_ALLOW_APPS (comma-separated ids). This holds in every mode.
//   * From outside loopback, GT4 may send only the message types in Allowed, per server. Anything else is refused and
//     logged before its handler runs.
//   * GTB_MEDIUS_ALLOWLIST=log (that exact value; anything else, or nothing, enforces) turns the type refusal into a
//     warning and logs the first message of each type on each connection, handled or not. It is for finding a GT4 path
//     the list misses, on a trusted network; never for a server on the internet. The application-id refusal and every
//     handler's own checks stay on.
//
// Log lines are bounded: one line per message type per connection, at most LinesPerConnection per connection, so a
// client sending every type in a loop cannot fill the disk.
#nullable enable   // the probe and GateCheck compile this file too, with other project defaults
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;

namespace Horizon.SERVER.Medius
{
    public static class MediusGate
    {
        public const int Gt4AppId = 10782;
        public const int LinesPerConnection = 32;

        public enum Source { Live, Scripts }

        /// <summary>The message types GT4 sends, per server, with where each was established: Live = seen from a GT4
        /// client in a recorded session (the capture run named beside it in the list's comment); Scripts = named by the
        /// game's online scripts or its menus, never seen sent in a recorded session.</summary>
        // Live = sent by GT4 (Spec II v1.10 online scripts, the server patch) in the capture session of 2026-12-15 on a test
        // server in log mode (two consoles): login, every Online Home menu, Profile and Friends List, a
        // Quick Race room created, joined, started and left by both (the host left first: host migration), log off.
        public static readonly Dictionary<string, Dictionary<string, Source>> Allowed = new()
        {
            ["MUIS"] = new()
            {
                ["MediusGetUniverseInformationRequest"] = Source.Live,
            },
            ["MAS"] = new()
            {
                ["MediusExtendedSessionBeginRequest"] = Source.Live,
                ["MediusDnasSignaturePost"] = Source.Live,
                ["MediusSetLocalizationParamsRequest"] = Source.Live,
                ["MediusAccountLoginRequest"] = Source.Live,
                // the Online Entry screen's Registration button (seen on screen; not pressed in a recorded session)
                ["MediusAccountRegistrationRequest"] = Source.Scripts,
                // GT4's own race-host session (MGCL): each player registers as a game server; rooms still go only to the
                // server's own DME (MPS.GetFreeDme takes loopback servers only)
                ["MediusServerSessionBeginRequest"] = Source.Live,
                ["MediusServerAuthenticationRequest"] = Source.Live,
            },
            ["MLS"] = new()
            {
                ["MediusGetServerTimeRequest"] = Source.Live,
                ["MediusSetAutoChatHistoryRequest"] = Source.Live,
                ["MediusUpdateUserState"] = Source.Live,
                ["MediusPlayerInfoRequest"] = Source.Live,
                ["MediusSetLobbyWorldFilterRequest"] = Source.Live,
                ["MediusPostDebugInfoRequest"] = Source.Live,          // GT4's LOGGEDIN / RACEBEGIN / RACEEND posts
                ["MediusAccountUpdateStatsRequest"] = Source.Live,
                ["MediusFileListRequest"] = Source.Live,               // answered empty: file services are off by default
                ["MediusGetPolicyRequest"] = Source.Live,
                ["MediusGetAllAnnouncementsRequest"] = Source.Live,
                ["MediusGetGameListFilterRequest"] = Source.Live,
                ["MediusSetGameListFilterRequest"] = Source.Live,
                ["MediusClearGameListFilterRequest"] = Source.Live,
                ["MediusGameList_ExtraInfoRequest"] = Source.Live,
                ["MediusGetTotalChannelsRequest"] = Source.Live,
                ["MediusChannelList_ExtraInfoRequest"] = Source.Live,
                ["MediusGetBuddyList_ExtraInfoRequest"] = Source.Live,
                ["MediusAccountGetIDRequest"] = Source.Live,
                ["MediusJoinGameRequest"] = Source.Live,
                ["MediusGameInfoRequest"] = Source.Live,
                ["MediusPlayerReport"] = Source.Live,
                ["MediusEndGameReport"] = Source.Live,
                // seen 2026-12-16 in a log-mode menu tour (one console): Custom Races "Create Lobby" with its lobby
                // chat room, Race List, Player List, Friends List "Add Player" and Quick Text. Each is bounded where it
                // needed it: lobbies made per account and per application (AbuseLimits), a lobby always in the player's
                // own application, a password lobby entered only after a join with its password and listed only to its
                // players, chat per sender (GTB_CHAT_PER_10S).
                ["MediusTextFilterRequest"] = Source.Live,               // a lobby name, and chat text, before sending
                ["MediusCreateChannelRequest"] = Source.Live,            // Create Lobby
                ["MediusJoinChannelRequest"] = Source.Live,              // entering a lobby
                ["MediusChannelInfoRequest"] = Source.Live,              // entering a lobby
                ["MediusGenericChatMessage"] = Source.Live,              // "has entered the lobby", Quick Text
                ["MediusUtilGetTotalGamesFilteredRequest"] = Source.Live,  // Race List
                ["MediusLobbyWorldPlayerListRequest"] = Source.Live,     // Player List
                ["MediusFindPlayerRequest"] = Source.Live,               // Friends List, Add Player
            },
            ["MPS"] = new()
            {
                ["MediusServerReport"] = Source.Live,
                ["MediusServerCreateGameOnMeRequest"] = Source.Live,
                ["MediusServerJoinGameResponse"] = Source.Live,
                ["MediusServerWorldReportOnMe"] = Source.Live,
                ["MediusServerMoveGameWorldOnMeRequest"] = Source.Live, // host migration
                ["MediusServerEndGameResponse"] = Source.Live,
            },
            ["MMS"] = new() { },                                      // MMS is off (EnableMMS false): GT4 never uses it
        };

        public static bool LogOnly { get; private set; }
        private static HashSet<int> _extraApps = new();
        public static Action<string> Warn = s => Console.Error.WriteLine(s);
        public static Action<string> Info = s => Console.WriteLine(s);

        /// <summary>The lines Configure wrote at first use; the server logs them at startup.</summary>
        public static List<string> StartupLines { get; private set; }

        static MediusGate() => StartupLines = Configure(Environment.GetEnvironmentVariable("GTB_MEDIUS_ALLOWLIST"),
                                                        Environment.GetEnvironmentVariable("GTB_ALLOW_APPS"));

        /// <summary>Read the two settings (tests call it again). Returns the startup lines to log.</summary>
        public static List<string> Configure(string? mode, string? apps)
        {
            var lines = new List<string>();
            LogOnly = mode == "log";
            if (LogOnly)
                lines.Add("[Gate] GTB_MEDIUS_ALLOWLIST=log: message types GT4 is not known to send are LOGGED, NOT REFUSED. " +
                          "This is for finding a broken path on a trusted network; never run a server on the internet this way.");
            else if (!string.IsNullOrEmpty(mode))
                lines.Add($"[Gate] GTB_MEDIUS_ALLOWLIST={mode} is not \"log\": message types outside the list are refused.");
            _extraApps = new HashSet<int>();
            foreach (string part in (apps ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int id) && id > 0)
                    _extraApps.Add(id);
                else
                    lines.Add($"[Gate] GTB_ALLOW_APPS: '{part}' is not an application id; ignored.");
            }
            if (_extraApps.Count > 0)
                lines.Add($"[Gate] GTB_ALLOW_APPS: application id(s) {string.Join(",", _extraApps)} are allowed from outside " +
                          "loopback too, with NO message-type list (every handler is reachable for them).");
            return lines;
        }

        public static bool IsLoopback(string? ip)
            => IPAddress.TryParse(ip, out IPAddress? a) && IPAddress.IsLoopback(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a);

        private sealed class Seen { public readonly HashSet<string> Keys = new(); public int Lines; }
        private static readonly ConditionalWeakTable<object, Seen> _seen = new();

        /// <summary>Whether `server` may hand message type `type` from a connection at `ip` with application id `appId` to
        /// its handler. `conn` is the connection object (its log lines are bounded per connection).</summary>
        public static bool Admit(string server, string type, int appId, string? ip, object conn)
        {
            if (IsLoopback(ip))
                return true;
            if (appId != Gt4AppId)
            {
                if (_extraApps.Contains(appId))
                    return true;
                Log(conn, $"app:{appId}", () => Warn($"[Gate] {server}: refused {type} from {ip}: application id {appId} " +
                    "is not GT4's (10782) and not in GTB_ALLOW_APPS. Further messages from this connection are refused " +
                    "without a line."));
                return false;
            }
            bool listed = Allowed.TryGetValue(server, out var types) && types.ContainsKey(type);
            if (listed)
            {
                if (LogOnly)
                    Log(conn, "ok:" + type, () => Info($"[Gate] {server}: {type} from {ip} (app {appId}): listed, handled."));
                return true;
            }
            if (LogOnly)
            {
                Log(conn, "no:" + type, () => Warn($"[Gate] {server}: {type} from {ip} (app {appId}) is NOT in the list: " +
                    "handled anyway (GTB_MEDIUS_ALLOWLIST=log)."));
                return true;
            }
            Log(conn, "no:" + type, () => Warn($"[Gate] {server}: refused {type} from {ip} (app {appId}): not a message " +
                "type GT4 is known to send. If a GT4 menu broke, this line names the type to add."));
            return false;
        }

        private static void Log(object conn, string key, Action write)
        {
            Seen s = _seen.GetOrCreateValue(conn);
            lock (s)
            {
                if (s.Lines >= LinesPerConnection || !s.Keys.Add(key))
                    return;
                s.Lines++;
                if (s.Lines == LinesPerConnection)
                {
                    write();
                    Warn("[Gate] that connection reached its log-line limit: further gate lines for it are dropped.");
                    return;
                }
            }
            write();
        }
    }
}
