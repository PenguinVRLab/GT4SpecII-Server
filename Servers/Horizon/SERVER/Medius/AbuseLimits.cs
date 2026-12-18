// GT4SpecII-Server: limits for a server anyone on the internet can reach and register on. No dependency but the base
// library, so it can be linked on its own.
//
// Every limit reads an environment variable once, at first use (an operator sets them in the server's environment):
//   GTB_MAX_CONN_PER_IP      concurrent TCP connections per client IP, all Medius/MUIS listeners together   (16)
//   GTB_MAX_CONN_TOTAL       concurrent TCP connections in all                                               (512)
//   GTB_IDLE_SECONDS         a connection that sends nothing for this long is closed                         (120)
//                            (a packet capture: the longest client silence on any Medius connection,
//                            lobby and pregrid waits included, was 12.9 s; MUIS/MAS connections last 1-2 s, MLS/MPS
//                            the whole session)
//   GTB_REG_PER_IP_HOUR      accounts created per client IP per rolling hour                                 (3)
//   GTB_MAX_ACCOUNTS         accounts the server holds in all                                                (2000)
//   GTB_LOGIN_FAILS          failed logins per client IP, or per account name, within the window ...         (5)
//   GTB_LOGIN_WINDOW_SECONDS ... before further logins from it, or for it, are refused for the same length    (600)
//   GTB_HASH_CONCURRENCY     password hashes (PBKDF2, 600k iterations) running at once                       (2)
//   GTB_HASH_QUEUE           hashes waiting; a request beyond that is refused, never queued without bound     (16)
//   GTB_RECV_QUEUE           messages a connection may have waiting for the tick; past it the connection is closed
//                            (a client could queue without bound)               (256)
//   GTB_SEND_QUEUE           replies waiting for a connection whose socket is not writable; past it the
//                            connection is closed                             (1024)
//   GTB_MAX_LOBBIES          lobbies players have made (Custom Races "Create Lobby") per application        (64)
//   GTB_LOBBIES_PER_PLAYER   such lobbies one account has at once                                             (2)
//   GTB_LOBBY_EMPTY_SECONDS  a lobby a player made is removed after this long with no player in it            (60)
//   GTB_CHAT_PER_10S         chat messages one player may send in 10 s; more are dropped, as each one is
//                            relayed to every player in the lobby                                           (10)
// A GT4 client holds about four connections (MUIS, MAS, MLS, MPS), so 16 per IP leaves room for a few players behind
// one home router.
// Loopback connections are the server's own (the embedded DME registers with MPS over loopback: one session per app
// in its config, 43 with a fresh one), so they are exempt from the per-IP cap (IsInternal). They still get the idle
// timeout: MPS and the DME exchange echoes (measured: all 43 sessions stayed up with GTB_IDLE_SECONDS=20). The exemption
// is only safe while no outside client reaches the server AS loopback: a container must keep real client source
// addresses.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Horizon.SERVER.Medius
{
    public static class AbuseLimits
    {
        public static Func<DateTime> Now = () => DateTime.UtcNow;   // tests replace the clock

        public static int MaxConnectionsPerIp = Env("GTB_MAX_CONN_PER_IP", 16);
        public static int MaxConnectionsTotal = Env("GTB_MAX_CONN_TOTAL", 512);
        public static int IdleSeconds = Env("GTB_IDLE_SECONDS", 120);
        public static int RegistrationsPerIpPerHour = Env("GTB_REG_PER_IP_HOUR", 3);
        public static int MaxAccounts = Env("GTB_MAX_ACCOUNTS", 2000);
        public static int LoginFailures = Env("GTB_LOGIN_FAILS", 5);
        public static int LoginWindowSeconds = Env("GTB_LOGIN_WINDOW_SECONDS", 600);
        public static int HashConcurrency = Env("GTB_HASH_CONCURRENCY", 2);
        public static int HashQueue = Env("GTB_HASH_QUEUE", 16);
        public static int RecvQueueCap = Env("GTB_RECV_QUEUE", 256);
        public static int SendQueueCap = Env("GTB_SEND_QUEUE", 1024);
        public static int MaxLobbies = Env("GTB_MAX_LOBBIES", 64);
        public static int LobbiesPerPlayer = Env("GTB_LOBBIES_PER_PLAYER", 2);
        public static int EmptyLobbySeconds = Env("GTB_LOBBY_EMPTY_SECONDS", 60);
        public static int ChatPer10s = Env("GTB_CHAT_PER_10S", 10);

        private static int Env(string name, int fallback)
            => int.TryParse(Environment.GetEnvironmentVariable(name), out int v) && v > 0 ? v : fallback;

        // ---------------------------------------------------------------- lobbies and chat
        /// <summary>Why a player may not make another lobby, or null when they may: byThisAccount = lobbies this account
        /// made that still exist, playerMade = lobbies players made in this application.</summary>
        public static string? LobbyRefusal(int playerMade, int byThisAccount)
        {
            if (byThisAccount >= LobbiesPerPlayer)
                return $"the account already has {byThisAccount} lobbies it made (GTB_LOBBIES_PER_PLAYER={LobbiesPerPlayer})";
            if (playerMade >= MaxLobbies)
                return $"players have made {playerMade} lobbies (GTB_MAX_LOBBIES={MaxLobbies})";
            return null;
        }

        private sealed class ChatWindow { public DateTime Start; public int Count; public int Dropped; }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ChatWindow> _chat = new();

        /// <summary>Count one chat message from this sender (its session object); false when it has sent ChatPer10s in
        /// the current 10 s window. The window starts at the first message after the last one ended. firstDrop is true
        /// for the first message dropped in a window (log that one only: a flood must not flood the log too).</summary>
        public static bool ChatAllowed(object sender, out bool firstDrop)
        {
            ChatWindow w = _chat.GetOrCreateValue(sender);
            lock (w)
            {
                DateTime now = Now();
                if ((now - w.Start).TotalSeconds >= 10)
                {
                    w.Start = now;
                    w.Count = 0;
                    w.Dropped = 0;
                }
                firstDrop = false;
                if (w.Count >= ChatPer10s)
                {
                    firstDrop = w.Dropped++ == 0;
                    return false;
                }
                w.Count++;
                return true;
            }
        }

        // ---------------------------------------------------------------- NAT answers (udp/10070)
        // The NAT service answers a 4-byte datagram with the sender's address and port, three times, to whatever source
        // address the datagram claims: 4 bytes in, 18 out, and one log line each. A source address gets NatPer10s answers
        // in a 10 s window (a game asks a few times when it logs in or joins a race); the rest are dropped unanswered.
        public static int NatPer10s = Env("GTB_NAT_PER_10S", 20);
        public const int NatSourcesTracked = 4096;      // then the table starts again: it cannot grow without bound
        private sealed class NatWindow { public DateTime Start; public int Count; }
        private static readonly Dictionary<string, NatWindow> _nat = new();

        /// <summary>Count one NAT request from this source address; false when it has had NatPer10s answers in the current
        /// 10 s window. first is true for a source's first request in a window (log that one only).</summary>
        public static bool NatAllowed(string sourceAddress, out bool first)
        {
            lock (_nat)
            {
                DateTime now = Now();
                if (!_nat.TryGetValue(sourceAddress ?? "", out NatWindow w))
                {
                    if (_nat.Count >= NatSourcesTracked)
                        _nat.Clear();
                    _nat[sourceAddress ?? ""] = w = new NatWindow { Start = now };
                }
                else if ((now - w.Start).TotalSeconds >= 10)
                {
                    w.Start = now;
                    w.Count = 0;
                }
                first = w.Count == 0;
                if (w.Count >= NatPer10s)
                    return false;
                w.Count++;
                return true;
            }
        }
        public static int NatSourcesNow { get { lock (_nat) return _nat.Count; } }

        // ---------------------------------------------------------------- connections
        private static readonly object _connLock = new();
        private static readonly Dictionary<string, int> _connPerIp = new();
        private static int _connTotal;

        /// <summary>Count a new connection; false (and nothing counted) when the IP or the server is at its cap.</summary>
        // true for a loopback address (127.0.0.0/8, ::1; an IPv4-mapped one is mapped first by the caller)
        public static bool IsInternal(string ip)
        {
            return IPAddress.TryParse(ip, out IPAddress? a) && IPAddress.IsLoopback(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a);
        }

        /// <summary>Whether MPS may act on a MediusServerJoinGameResponse. The DME answers
        /// from loopback. In a GT4 peer-to-peer room MPS sends the join request to the room's host player
        /// (GtbRaceJoin.Target: the game's DMEServer, else its Host), and that player answers over its own MPS connection,
        /// so a reply from outside loopback is accepted only from that room's DMEServer or Host connection, or a connection
        /// logged in as the host's account in the same application. Any other player may not answer for a room.</summary>
        public static bool HostReplyAllowed(bool fromLoopback, object? sender, object? dmeServer, object? host,
                                            int senderAccount, int senderApp, int hostAccount, int hostApp)
        {
            if (fromLoopback)
                return true;
            if (sender == null)
                return false;
            if (ReferenceEquals(sender, dmeServer) || ReferenceEquals(sender, host))
                return true;
            return host != null && hostAccount > 0 && senderAccount == hostAccount && senderApp == hostApp;
        }

        public static bool TryOpenConnection(string ip)
        {
            lock (_connLock)
            {
                _connPerIp.TryGetValue(ip, out int n);
                if (n >= MaxConnectionsPerIp || _connTotal >= MaxConnectionsTotal)
                    return false;
                _connPerIp[ip] = n + 1;
                _connTotal++;
                return true;
            }
        }

        public static void CloseConnection(string ip)
        {
            lock (_connLock)
            {
                if (!_connPerIp.TryGetValue(ip, out int n))
                    return;
                if (n <= 1) _connPerIp.Remove(ip); else _connPerIp[ip] = n - 1;
                if (_connTotal > 0) _connTotal--;
            }
        }

        public static int ConnectionsOf(string ip) { lock (_connLock) return _connPerIp.TryGetValue(ip, out int n) ? n : 0; }

        // ---------------------------------------------------------------- registrations
        private static readonly ConcurrentDictionary<string, Queue<DateTime>> _registrations = new();

        /// <summary>True, and the registration recorded, when this IP is under its hourly limit and the server under its
        /// account cap (accountsNow = accounts the server holds today).</summary>
        public static bool TryRegister(string ip, int accountsNow)
        {
            if (accountsNow >= MaxAccounts)
                return false;
            Queue<DateTime> q = _registrations.GetOrAdd(ip, _ => new Queue<DateTime>());
            lock (q)
            {
                DateTime now = Now();
                while (q.Count > 0 && now - q.Peek() >= TimeSpan.FromHours(1))
                    q.Dequeue();
                if (q.Count >= RegistrationsPerIpPerHour)
                    return false;
                q.Enqueue(now);
                return true;
            }
        }

        // ---------------------------------------------------------------- login failures
        private sealed class Failures { public readonly Queue<DateTime> Times = new(); public DateTime BlockedUntil; }
        private static readonly ConcurrentDictionary<string, Failures> _fails = new();

        private static bool Blocked(string key)
        {
            if (!_fails.TryGetValue(key, out Failures? f))
                return false;
            lock (f) return Now() < f.BlockedUntil;
        }

        /// <summary>True when logins from this IP, or for this account name, are refused for now.</summary>
        public static bool IsLoginThrottled(string ip, string account)
            => Blocked("ip:" + ip) || Blocked("acct:" + (account ?? string.Empty).ToLowerInvariant());

        public static void RecordLoginFailure(string ip, string account)
        {
            foreach (string key in new[] { "ip:" + ip, "acct:" + (account ?? string.Empty).ToLowerInvariant() })
            {
                Failures f = _fails.GetOrAdd(key, _ => new Failures());
                lock (f)
                {
                    DateTime now = Now();
                    TimeSpan window = TimeSpan.FromSeconds(LoginWindowSeconds);
                    while (f.Times.Count > 0 && now - f.Times.Peek() >= window)
                        f.Times.Dequeue();
                    f.Times.Enqueue(now);
                    if (f.Times.Count >= LoginFailures)
                    {
                        f.BlockedUntil = now + window;
                        f.Times.Clear();
                    }
                }
            }
        }

        /// <summary>A correct password clears the account name's failures (not the IP's: a guesser cycling names
        /// on one IP stays throttled).</summary>
        public static void RecordLoginSuccess(string account)
            => _fails.TryRemove("acct:" + (account ?? string.Empty).ToLowerInvariant(), out _);

        // ---------------------------------------------------------------- password hashing
        private static SemaphoreSlim? _hashSlots;
        private static int _hashWaiting;

        /// <summary>Run a password hash or verify with at most HashConcurrency at once and at most HashQueue waiting.
        /// Returns (false, default) when the queue is full: the caller answers the client with a failure.</summary>
        public static async Task<(bool ran, T result)> RunHash<T>(Func<T> work)
        {
            SemaphoreSlim slots = LazyInitializer.EnsureInitialized(ref _hashSlots, () => new SemaphoreSlim(HashConcurrency, HashConcurrency))!;
            if (Interlocked.Increment(ref _hashWaiting) > HashQueue + HashConcurrency)
            {
                Interlocked.Decrement(ref _hashWaiting);
                return (false, default!);
            }
            try
            {
                await slots.WaitAsync().ConfigureAwait(false);
                try { return (true, await Task.Run(work).ConfigureAwait(false)); }
                finally { slots.Release(); }
            }
            finally { Interlocked.Decrement(ref _hashWaiting); }
        }

        /// <summary>For tests: forget every count and record.</summary>
        public static void ResetForTests()
        {
            lock (_connLock) { _connPerIp.Clear(); _connTotal = 0; }
            _registrations.Clear();
            _fails.Clear();
            _hashSlots = null;
            _hashWaiting = 0;
        }
    }
}
