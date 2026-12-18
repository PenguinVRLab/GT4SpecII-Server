namespace Horizon.MUM.Models
{
    // Only GT4 USA Online Beta: never relax authentication or race filters.
    public static class GtbLobbyPolicy
    {
        public static bool MeetsListingPopulation(int appId, bool staging, int players, int minimum)
        {
            string mode = System.Environment.GetEnvironmentVariable("GTB_LOBBY_COMPAT") ?? "active-rooms";
            return appId == 10782 && mode != "strict" && (staging || mode != "staging-only") ? players > 0 : players >= minimum;
        }

        public static bool ShouldUsePlayerReportTimeout(int appId, bool inGame, bool inParty)
        {
            return appId != 10782 || inGame || inParty;
        }

        // How long a GT4 race room may go without its reports before the server treats the silence as a departure. Two
        // upstream rules, 30 s each: a player in a room who sends no MediusPlayerReport has their session ended
        // (PlayerReportTimeoutSeconds), and a peer-to-peer room whose host sends no MediusServerWorldReportOnMe is closed
        // (GameTimeoutSeconds). Neither tells the players: the session or the room is gone, the other player races on,
        // and no result can be saved.
        // What the game sends (2026-12-16, an emulator at full speed, hosting a race): a player report every 15 s, while
        // racing and on the pause menu alike (paused for 6 minutes, every report on time). Its world reports were not
        // observed. So a healthy console is in no danger from either rule. A console or a connection that stalls is: on
        // a test machine that fell to a fraction of full speed for 30 to 60 s at a time, the same game's reports came up
        // to 45 s apart and each rule fired in turn (first read, wrongly, as an effect of the pause menu). Thirty
        // seconds is short for a game that is still there.
        // A console that has really gone is found by another rule, which stays as it is: a connection that sends
        // nothing for GTB_IDLE_SECONDS (120) is closed, and that ends the player's session and a host's room. (The echo
        // rule, ClientTimeoutSeconds = 40, only asks the client to disconnect: with the whole emulator frozen for 63 s
        // the server logged "Force disconnecting client" every 5 s and the session stayed until the game came back.)
        // For GT4 both report rules use GTB_REPORT_TIMEOUT_SECONDS, 600 by default.
        public static readonly int Gt4ReportTimeoutSeconds =
            int.TryParse(System.Environment.GetEnvironmentVariable("GTB_REPORT_TIMEOUT_SECONDS"), out int seconds) && seconds >= 10 ? seconds : 600;

        public static int PlayerReportTimeoutSeconds(int appId, int configured)
        {
            return appId == 10782 ? Gt4ReportTimeoutSeconds : configured; /* gtb-report-timeout */
        }

        public static int GameTimeoutSeconds(int appId, int configured)
        {
            return appId == 10782 ? Gt4ReportTimeoutSeconds : configured; /* gtb-room-timeout */
        }
    }
}
