# GT4SpecII-Server

The server side of **the Spec II v1.10 server patch**: login, lobbies and race matchmaking for Gran Turismo 4
Spec II v1.10 players using [GT4SpecII-ServerPatch](https://github.com/PenguinVRLab/GT4SpecII-ServerPatch). Players
on emulators and on real PlayStation 2 consoles can race each other through it.

It is a fork of [PSHome-MultiServer](https://github.com/GitHubProUser67/PSHome-MultiServer) at revision `8778e985`,
with the GT4 Online beta changes from Gran Turismo Bulgaria contributors, ported to .NET 10, with security fixes.
Only three of the repository's programs are used: **Horizon** (login and lobbies), **SVO** and **MitmDNS** (the DNS
answer a real PS2 needs). Upstream's README is kept as [README.upstream.md](README.upstream.md).

## Status

Tested on a local network. On 1.0.0, two-player online races on PenguinScreen2, between Windows and Linux, ran to the
finish, and the server saved the results and points. One of them had a player in VR mode with simulated head movement.
A three-player race that included a real PS2 has also been run.

Known limit: if the host leaves during a race, the room is not handed to another player, and it closes shortly
afterwards.

## Known issues in 1.0.0

Every player who is logged in is put on every other logged-in player's Friends List automatically, so there is nothing
to add by hand. Three items in a lobby's Player List and Friends List, and one in Profile, do not work in this release:

- **Delete from Friends List.** The game waits on "Processing..." and then shows "An error has occurred. Please wait
  10 seconds then retry, or press the RESET button to reboot the system." Press OK. You are still in the lobby and
  nothing is lost; the friend stays on the list.
- **Add to Ignore List.** The same message. Press OK. Nobody is ignored, so there is no way yet to stop seeing another
  player's messages.
- **[Add Player]** (adding a friend by typing a name). Not needed, and best left alone.
- **Ignore List** (Online Home, Profile). After about half a minute the game shows the same message. Press OK: the
  game goes back to the server selection screen, and you log in again. Nothing is lost.

Do not press RESET for these; OK is enough.

## Build

Needs the .NET 10 SDK. On Linux, from the repository root:

```
dotnet publish Servers/Horizon/Horizon.csproj -c Release -r linux-x64 --self-contained true -o out/Horizon
dotnet publish Servers/SVO/SVO.csproj -c Release -r linux-x64 --self-contained true -o out/SVO
dotnet publish Servers/MitmDNS/MitmDNS.csproj -c Release -r linux-x64 --self-contained true -o out/MitmDNS
```

## Run

Run each program from its own folder; on first start it writes its settings under `static/`. Settings for this fork,
as environment variables:

| Variable                      | Used by               | Meaning                                                                                                                                                                                                                                     |
| ----------------------------- | --------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `GTB_BIND_IP`                 | Horizon, SVO          | The LAN address the game ports listen on, and the address the server tells games to connect to. Set it.                                                                                                                                     |
| `GTB_EMBEDDED=1`              | Horizon, SVO, MitmDNS | Set it. Horizon's race host service then talks to MPS and MAS over loopback (needed when `GTB_BIND_IP` is set, or races cannot be created), metrics stay off, no Windows firewall rules are added, and there is no key menu on the console. |
| `GTB_UDP_BIND_IP`             | MitmDNS               | The address udp/53 listens on (needed beside systemd-resolved).                                                                                                                                                                             |
| `GTB_HTTP_BIND_IP`            | Horizon               | Expose the MUM and CRUD web APIs (10076, 61920 and 8443) on this address. Unset: loopback only.                                                                                                                                             |
| `GTB_GEOIP=1`                 | Horizon               | Download a GeoIP country database from a third-party site at start. Unset: no download.                                                                                                                                                     |
| `GTB_ACCOUNTS_PATH`           | Horizon               | Where accounts are saved. Unset: `gtb-accounts.json` beside `static/db.config.json`.                                                                                                                                                        |
| `GTB_ALLOW_GUESTS=1`          | Horizon               | Allow guest and anonymous logins (also needs `AllowGuests` true in `static/medius.json`). Unset: refused. GT4 does not need them.                                                                                                           |
| `GTB_MEDIUS_ALLOWLIST=log`    | Horizon               | Log, instead of refuse, Medius message types GT4 is not known to send (see Security). Only for finding a broken game menu on a trusted network; never on a server reachable from the internet. Any other value, or unset: refused.          |
| `GTB_ALLOW_APPS`              | Horizon               | Comma-separated application ids of other games to serve from outside the server machine. Unset: only GT4 (10782).                                                                                                                           |
| `GTB_FILE_SERVICES=1`         | Horizon               | Turn on Medius file services (also needs `EnableMediusFileServices` true in the application's settings). Unset: off. GT4 does not need them.                                                                                                |
| `GTB_DME_BIND_IP`             | Horizon               | The address the race host service (10073, tcp and udp) listens on. Unset: loopback only. Leave it unset: games never connect to that service, only Horizon itself does.                                                                     |
| `GTB_RACE_CREDENTIALS=legacy` | Horizon               | Give a player who joins a race the lobby's access key and the room's key, instead of the ones the race's host approved for that player. Leave it unset: it is only for comparing with the behaviour before that fix.                        |

Other `GTB_*` names in the code (`GTB_LOBBY_COMPAT`, `GTB_LEAVE_COMPAT`, `GTB_PRESENCE_COMPAT`, `GTB_SOCIAL_COMPAT`,
`GTB_AUTO_FRIENDS`, `GTB_CHANNEL_FILTER`, `GTB_PEER_ADDRESS`, `GTB_RACE_LIST`, `GTB_RACE_MEMBERSHIP`, `GTB_VPORT_RECORD`)
each change one GT4-specific behaviour, for comparison with how it worked before a fix; leave them unset. `GTB_TEST_SVO_PORT` is a
test hook; never set it on a server players use.

Abuse limits, also environment variables (defaults in brackets): connections per client IP (`GTB_MAX_CONN_PER_IP`,
16) and in all (`GTB_MAX_CONN_TOTAL`, 512); idle connections closed after `GTB_IDLE_SECONDS` (120); new accounts per IP
per hour (`GTB_REG_PER_IP_HOUR`, 3) and in all (`GTB_MAX_ACCOUNTS`, 2000); failed logins per IP or per account name
(`GTB_LOGIN_FAILS`, 5) within `GTB_LOGIN_WINDOW_SECONDS` (600); lobbies players make in Custom Races per account
(`GTB_LOBBIES_PER_PLAYER`, 2) and in all (`GTB_MAX_LOBBIES`, 64), a lobby with no player in it being removed after
`GTB_LOBBY_EMPTY_SECONDS` (60); chat messages one player sends in 10 seconds (`GTB_CHAT_PER_10S`, 10; more are dropped). The full list is at
the top of `Servers/Horizon/SERVER/Medius/AbuseLimits.cs`.

A player or a host in a race room who sends no status report for `GTB_REPORT_TIMEOUT_SECONDS` (600) is treated as
gone (the game sends one every 15 seconds, on its pause menu too; the limit is long so that a console or a connection
that stalls for a while keeps its race). A console that stops sending anything at all is dropped after
`GTB_IDLE_SECONDS` (120), and a host's room with it. The NAT service (udp/10070) answers one source address `GTB_NAT_PER_10S` (20) times in 10 seconds. MitmDNS answers
one source address `GTB_DNS_PER_10S` (100) times in 10 seconds. Two limits are
fixed: a connection is closed after 8 messages the server cannot read, and at a third key exchange (a game sends one
per connection). The log files in `logs/` are bounded: `GTB_LOG_FILE_MB` (64) per file, `GTB_LOG_FILES`
(8) kept, so 512 MiB at most; older lines are deleted.

Example, on a server whose LAN address is 192.168.1.50:

```
cd Horizon && GTB_BIND_IP=192.168.1.50 GTB_EMBEDDED=1 ./Horizon
cd SVO     && GTB_BIND_IP=192.168.1.50 GTB_EMBEDDED=1 ./SVO
cd MitmDNS && GTB_UDP_BIND_IP=192.168.1.50 GTB_EMBEDDED=1 ./MitmDNS
```

For a real PS2, set the console's DNS to the server and list the two game names in `MitmDNS/static/routes.txt` (the
shipped file has them commented out; remove the `;` and put in your address):

```
gt4-pubeta.muis.pdonline.scea.com,Redirect,<server LAN address>
gt4-pubeta.svo.pdonline.scea.com,Redirect,<server LAN address>
```

Emulators can map those two names to the server in their own network settings instead. In PenguinScreen2 (or
PCSX2): Settings, Network & HDD, enable the network adapter, use the Sockets mode, and add both names under Hosts with
the server's LAN address. No DNAS service is needed: the patched game skips that step.

At the game's login screen, a user name the server has not seen makes a new account. A mistyped name therefore logs
you in as a new player with no history: log off and log in again with the right name.

Players' machines must reach each other on udp/6000: during a race the games talk to each other directly, not through
the server.

### The key: this server and the patched disc are a matched pair

A PS2 game encrypts its first message to a server with a public key stored on its disc. The server must hold the
matching private key, or it cannot read that message and the game stops at server select with error 0:0:0:7.

- **This server's key is the project's own key.** Both halves are in the source
  (`AuxiliaryServices/HorizonService/RT.Cryptography/RSA/ServerKeys.cs`), and
  [GT4SpecII-ServerPatch](https://github.com/PenguinVRLab/GT4SpecII-ServerPatch) writes its public half onto the disc.
- **It is public on purpose and gives no secrecy.** Its only job is to let this server read the patched disc's first
  message. It hides nothing and proves nobody's identity, and message encryption is off by default. Do not treat
  traffic to this server as private.
- **Discs and servers do not mix.** A disc patched for this server cannot log in to a server that uses another key, and
  a disc that carries another key (an unpatched one, or one patched for another server) cannot log in here. When that
  happens the server logs a line starting `[KEY] the key exchange from ... could not be read`.
- **Settings files from an older build keep the key that build wrote.** On start the server then warns
  `[KEY] <file> <setting>: the configured key is not the project key`, and the patched disc cannot log in. Remove each
  entry the warnings name from its file and start again. There are six: `DefaultKey` in `muis.json`, `medius.json` and
  `dme.json`, `MPSKey` in `medius.json`, and the `Key` under `MPS` and under `MAS` in `dme.json`.
- **`static/horizon.json` holds the full paths of the other settings files.** A server folder that was copied or moved
  still reads its settings from the old place until those paths are changed; the `[KEY]` warnings name the file read.
- You may run a key of your own: put the same key in all six settings. Only discs that carry its public half can then
  log in, and the server says so at each start. If the six differ, a game is refused on some ports or races cannot be
  hosted, and the server warns which two differ.

When upgrading, back up each program's `static/` folder first and restore your own settings files afterwards. Copying
a new MitmDNS build over an old one replaces `static/routes.txt` with the default.

## Ports

| Port                   | Program                                            | Needed by players                                  |
| ---------------------- | -------------------------------------------------- | -------------------------------------------------- |
| 10071 tcp              | Horizon MUIS (server list)                         | Yes                                                |
| 10075 tcp              | Horizon MAS (login)                                | Yes                                                |
| 10077 tcp              | Horizon MPS                                        | Yes                                                |
| 10078 tcp              | Horizon MLS (lobby)                                | Yes                                                |
| 10070 udp              | Horizon NAT                                        | Yes                                                |
| 10058, 10060-10062 tcp | SVO                                                | Yes                                                |
| 53 udp                 | MitmDNS                                            | Real PS2 consoles only                             |
| 6000 udp               | the players' own games (peer-to-peer race traffic) | Between players                                    |
| 10073 tcp              | Horizon DME (race host service; talks to MPS)      | No: loopback only unless `GTB_DME_BIND_IP` is set  |
| 10076, 61920, 8443 tcp | MUM and CRUD web APIs (8443 is CRUD over HTTPS)    | No: loopback only unless `GTB_HTTP_BIND_IP` is set |
| 1234 tcp               | metrics                                            | No: off by default                                 |

## Security

**Run it on your local network or a VPN, not open to the internet,** unless you know why you are doing it. In
particular, never forward udp/53 to the internet.

This fork fixes the problems a security review found in the upstream code it uses:

- a root-CA private key that was hard-coded in the source; each install now makes its own;
- MitmDNS acting as an open resolver and a traffic amplifier;
- an unauthenticated metrics endpoint on every interface;
- login tickets accepted without a valid signature;
- admin web APIs reachable from the network, and a loose admin IP match;
- an unbounded upload, and file-path checks that could be escaped;
- a fixed certificate password, and passwords written to the logs.

Still to know:

- Game traffic is not encrypted by default, so logins, passwords included, cross the network readable by anyone on
  it. Use a password you use nowhere else.
- With `GTB_BIND_IP` set, every address the server gives to games (the universe, MEDIUS, DME and NAT addresses that
  the first start writes under `static/`) is that address, and the programs look nothing up on the internet. Settings
  files written by an earlier version keep their addresses: check them, or start from an empty `static/` folder.
- Without `GTB_BIND_IP`, at start the programs look up the machine's public address from icanhazip.com (ipify.org as a
  fallback) and briefly listen on tcp/65535 to test it. Horizon also looks up natservice.pdonline.scea.com in DNS at
  start: the universe server's (MUIS) default NAT address is that name's answer, or 34.199.94.233 when it has none.
  Set `NATIp` in the settings to choose the address yourself.
- Five wrong passwords for one account name within 10 minutes block further logins to that account for 10 minutes,
  so anyone can lock a player out for that time (`GTB_LOGIN_FAILS`, `GTB_LOGIN_WINDOW_SECONDS`).
- When you join a race, the server passes your session credentials (access token and session key) to the hosting
  player's game, as the game's protocol expects. A host could use them to act as you on the server until you log out,
  so race with players you trust.
- The server answers only the Medius message types GT4 sends, and only for GT4. Any other message from outside the
  server machine is refused before it is handled, and logged once per type and connection with the line
  `[Gate] <server>: refused <type> ...`. If a GT4 menu stops working, that line names what to look at.
- GT4 hosts each race room from the host player's own console. The server lets a console host a room only for a
  player logged in from the same address, so players behind one home router share that address and could host in each
  other's names.
- Friends List "Add Player" finds only players who are online. Anyone logged in can ask whether a named player is
  online and in which lobby or race. A lobby's password is needed to enter it, and only the players in a password lobby
  see who is in it.
- Anyone who reaches the server can register a name first.
- Accounts survive a restart: they are saved to `gtb-accounts.json` (passwords hashed), with the last three versions
  kept as `.1` to `.3`.

## License

GPL-3.0, as upstream (see [LICENSE](LICENSE)). The Gran Turismo Bulgaria changes are MIT-licensed; their notice is in
[NOTICE](NOTICE).

## Credits

GitHubProUser67 and the PSHome-MultiServer contributors; Gran Turismo Bulgaria contributors.

Not affiliated with or endorsed by Sony Interactive Entertainment or Polyphony Digital.
