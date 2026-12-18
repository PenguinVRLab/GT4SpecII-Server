using CustomLogger;
using Horizon.HTTPSERVICE;
using Horizon.LIBRARY.Database;
using Horizon.MUM;
using Horizon.PluginManager;
using Microsoft.Extensions.Logging;
using MultiServerLibrary;
using MultiServerLibrary.Extension;
using MultiServerLibrary.GeoLocalization;
using MultiServerLibrary.SNMP;
using Newtonsoft.Json.Linq;
using Prometheus;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime;
using System.Security.Cryptography;

public static class HorizonServerConfiguration
{
    public static string MediusPluginsFolder { get; set; } = $"{Directory.GetCurrentDirectory()}/static/medius_plugins";
    public static string DmePluginsFolder { get; set; } = $"{Directory.GetCurrentDirectory()}/static/dme_plugins";
    public static string DatabaseConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/db.config.json";
    public static string HTTPSCertificateFile { get; set; } = $"{Directory.GetCurrentDirectory()}/static/SSL/HorizonHTTPService.pfx";
    // GT4SpecII-Server: a random password, saved to the config on first run (was a fixed "qwerty").
    public static string HTTPSCertificatePassword { get; set; } = System.Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    public static HashAlgorithmName HTTPSCertificateHashingAlgorithm { get; set; } = HashAlgorithmName.SHA384;
    public static bool EnableMedius { get; set; } = true;
    // GT4SpecII-Server: GT4's measured port set by default (measured: GT4 clients contact only TCP 10071, 10075, 10077, 10078 and UDP 10070)
    public static bool EnableDME { get; set; } = true;    // REQUIRED: every race's game world is created on the DME (MPS.GetFreeDme); it listens on loopback only (DME TcpServer/UdpServer)
    public static bool EnableMuis { get; set; } = true;
    public static bool EnableBWPS { get; set; } = false;   // udp 50100, untouched by GT4
    public static bool EnableNAT { get; set; } = true;   // udp 10070: GT4 sends from 6000 here at login and uses the echoed external address
    public static bool EnableMetrics { get; set; } = false; // GT4SpecII-Server: off by default
    public static ushort MetricsPort { get; set; } = 1234;
    public static string MetricsUrl { get; set; } = "metrics/";
    public static string? PlayerAPIStaticPath { get; set; } = $"{Directory.GetCurrentDirectory()}/static/wwwroot";
    public static string? EBOOTDEFSConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/ebootdefs.json";
    public static string? DMEConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/dme.json";
    public static string? MEDIUSConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/medius.json";
    public static string? MUISConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/muis.json";
    public static string? BWPSConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/bwps.json";
    public static string? NATConfig { get; set; } = $"{Directory.GetCurrentDirectory()}/static/nat.json";
    public static string MediusAPIKey { get; set; } = StringUtils.GenerateRandomBase64KeyAsync().Result;
    public static string SSFWUrl { get; set; } = $"http://{(InternetProtocolUtils.TryGetServerIP(out _).Result ? InternetProtocolUtils.GetPublicIPAddress() : InternetProtocolUtils.GetLocalIPAddresses().First().ToString())}:8080";
    public static string[]? HTTPSDNSList { get; set; }

    public static DbController Database = new(DatabaseConfig);

    /// <summary>
    /// Tries to load the specified configuration file.
    /// Throws an exception if it fails to find the file.
    /// </summary>
    /// <param name="configPath"></param>
    /// <exception cref="FileNotFoundException"></exception>
    public static void RefreshVariables(string configPath)
    {
        // Make sure the file exists
        if (!File.Exists(configPath))
        {
            LoggerAccessor.LogWarn($"Could not find the configuration file:{configPath}, writing and using server's default.");

            Directory.CreateDirectory(Path.GetDirectoryName(configPath) ?? Directory.GetCurrentDirectory() + "/static");

            // Write the JObject to a file
            File.WriteAllText(configPath, new JObject(
                new JProperty("config_version", (ushort)4),
                new JProperty("medius", new JObject(
                    new JProperty("enabled", EnableMedius),
                    new JProperty("config", MEDIUSConfig)
                )),
                new JProperty("dme", new JObject(
                    new JProperty("enabled", EnableDME),
                    new JProperty("config", DMEConfig)
                )),
                new JProperty("muis", new JObject(
                    new JProperty("enabled", EnableMuis),
                    new JProperty("config", MUISConfig)
                )),
                new JProperty("nat", new JObject(
                    new JProperty("enabled", EnableNAT),
                    new JProperty("config", NATConfig)
                )),
                new JProperty("bwps", new JObject(
                    new JProperty("enabled", EnableBWPS),
                    new JProperty("config", BWPSConfig)
                )),
                new JProperty("eboot_defs_config", EBOOTDEFSConfig),
                new JProperty("https_dns_list", HTTPSDNSList ?? Array.Empty<string>()),
                new JProperty("certificate_file", HTTPSCertificateFile),
                new JProperty("certificate_password", HTTPSCertificatePassword),
                new JProperty("certificate_hashing_algorithm", HTTPSCertificateHashingAlgorithm.Name),
                new JProperty("player_api_static_path", PlayerAPIStaticPath),
                new JProperty("medius_api_key", MediusAPIKey),
                new JProperty("ssfw_url", SSFWUrl),
                new JProperty("medius_plugins_folder", MediusPluginsFolder),
                new JProperty("dme_plugins_folder", DmePluginsFolder),
                new JProperty("database", DatabaseConfig),
                new JProperty("prometheus", new JObject(
                    new JProperty("enabled", EnableMetrics),
                    new JProperty("url", MetricsUrl),
                    new JProperty("port", MetricsPort)
                ))
            ).ToString());

            return;
        }

        try
        {
            // Parse the JSON configuration
            dynamic config = JObject.Parse(File.ReadAllText(configPath));

            ushort config_version = GetValueOrDefault(config, "config_version", (ushort)0);
            if (config_version > 1)
            {
                if (config_version > 2)
                {
                    EnableMetrics = GetValueOrDefault(config.prometheus, "enabled", EnableMetrics);
                    MetricsUrl = GetValueOrDefault(config.prometheus, "url", MetricsUrl);
                    MetricsPort = GetValueOrDefault(config.prometheus, "port", MetricsPort);
                }

                EnableMedius = GetValueOrDefault(config.medius, "enabled", EnableMedius);
                EnableDME = GetValueOrDefault(config.dme, "enabled", EnableDME);
                EnableMuis = GetValueOrDefault(config.muis, "enabled", EnableMuis);
                EnableNAT = GetValueOrDefault(config.nat, "enabled", EnableNAT);
                EnableBWPS = GetValueOrDefault(config.bwps, "enabled", EnableBWPS);
                HTTPSCertificateFile = GetValueOrDefault(config, "certificate_file", HTTPSCertificateFile);
                HTTPSCertificatePassword = GetValueOrDefault(config, "certificate_password", HTTPSCertificatePassword);
                HTTPSCertificateHashingAlgorithm = new HashAlgorithmName(GetValueOrDefault(config, "certificate_hashing_algorithm", HTTPSCertificateHashingAlgorithm.Name));
                PlayerAPIStaticPath = GetValueOrDefault(config, "player_api_static_path", PlayerAPIStaticPath);
                HTTPSDNSList = GetValueOrDefault(config, "https_dns_list", HTTPSDNSList);
                DMEConfig = GetValueOrDefault(config.dme, "config", DMEConfig);
                MEDIUSConfig = GetValueOrDefault(config.medius, "config", MEDIUSConfig);
                MUISConfig = GetValueOrDefault(config.muis, "config", MUISConfig);
                NATConfig = GetValueOrDefault(config.nat, "config", NATConfig);
                BWPSConfig = GetValueOrDefault(config.bwps, "config", BWPSConfig);
                EBOOTDEFSConfig = GetValueOrDefault(config, "eboot_defs_config", EBOOTDEFSConfig);
                string APIKey = GetValueOrDefault(config, "medius_api_key", MediusAPIKey);
                if (APIKey.IsBase64().Item1)
                    MediusAPIKey = APIKey;
                string ssfwADR = GetValueOrDefault(config, "ssfw_url", SSFWUrl);
                if (!string.IsNullOrEmpty(ssfwADR) && ssfwADR.StartsWith("http", StringComparison.InvariantCultureIgnoreCase))
                    SSFWUrl = ssfwADR;
                if (config_version > 3)
                {
                    MediusPluginsFolder = GetValueOrDefault(config, "medius_plugins_folder", MediusPluginsFolder);
                    DmePluginsFolder = GetValueOrDefault(config, "dme_plugins_folder", MediusPluginsFolder);
                }
                else
                    DmePluginsFolder = MediusPluginsFolder = GetValueOrDefault(config, "plugins_folder", MediusPluginsFolder);
                DatabaseConfig = GetValueOrDefault(config, "database", DatabaseConfig);
            }
            else
                LoggerAccessor.LogWarn($"{configPath} file is outdated, using server's default.");
        }
        catch (Exception ex)
        {
            LoggerAccessor.LogWarn($"{configPath} file is malformed (exception: {ex}), using server's default.");
        }
    }

    // Helper method to get a value or default value if not present
    private static T GetValueOrDefault<T>(dynamic obj, string propertyName, T defaultValue)
    {
        try
        {
            if (obj != null)
            {
                if (obj is JObject jObject)
                {
                    if (jObject.TryGetValue(propertyName, out JToken? value))
                    {
                        T? returnvalue = value.ToObject<T>();
                        if (returnvalue != null)
                            return returnvalue;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LoggerAccessor.LogError($"[Program] - GetValueOrDefault thrown an exception: {ex}");
        }

        return defaultValue;
    }
}

class Program
{
    public static string configDir = Directory.GetCurrentDirectory() + "/static/";
    private static string configPath = configDir + "horizon.json";
    private static string configMultiServerLibraryPath = configDir + "MultiServerLibrary.json";
    private static SnmpTrapSender? trapSender = null;
    private static ConcurrentBag<CrudServerHandler>? HTTPBag;
    private static MumServerHandler? MUMServer;
    private static MetricServer? metricsServer;

    private static async Task HorizonStarter()
    {
        metricsServer?.Dispose();

        if (HorizonServerConfiguration.EnableMetrics)
        {
            // GT4SpecII-Server: loopback only. The endpoint has no authentication.
            metricsServer = new MetricServer("127.0.0.1", HorizonServerConfiguration.MetricsPort, HorizonServerConfiguration.MetricsUrl);
            metricsServer.Start();
        }

        if (HorizonServerConfiguration.EnableMedius)
        {
            try
            {
                // GT4SpecII-Server: the MUM and CRUD web APIs are not used by the game and have unauthenticated routes
                // They listen on loopback unless GTB_HTTP_BIND_IP names an address.
                string embeddedBind = Environment.GetEnvironmentVariable("GTB_HTTP_BIND_IP") ?? "127.0.0.1";
                MUMServer = new MumServerHandler(embeddedBind, 10076);

                HTTPBag = new ConcurrentBag<CrudServerHandler>
                {
                    new(embeddedBind, 61920),
                    new(embeddedBind, NetworkPorts.Http.SslAux, HorizonServerConfiguration.HTTPSCertificateFile, HorizonServerConfiguration.HTTPSCertificatePassword)
                };
            }
            catch (Exception ex)
            {
                LoggerAccessor.LogError("[HTTPSERVICE] - An exception was thrown while starting the Medius HTTP Services: " + ex);
            }
        }

        if (HorizonServerConfiguration.EnableMedius)
        {
            // Stored accounts first (persistent accounts; gtb-accounts.json beside db.config.json, or GTB_ACCOUNTS_PATH).
            // A store that exists but cannot be read stops the start: starting empty would delete every account.
            try
            {
                HorizonServerConfiguration.Database.LoadPersistedAccounts();
            }
            catch (InvalidDataException ex)
            {
                LoggerAccessor.LogError($"[DbController] - {ex.Message}. Not starting: fix or restore the file (the last three versions are kept as .1 to .3).");
                Environment.Exit(3);
            }

            // The GT4 race history keeps per-player stats by account id. Start new ids above every id the history knows
            // as well, so a new account never inherits another player's stats.
            int highestKnownAccountId = Horizon.SERVER.GtbOnlineHistory.HighestAccountId();
            HorizonServerConfiguration.Database.ReserveSimulatedAccountIdsUpTo(highestKnownAccountId);
            LoggerAccessor.LogInfo($"[GTB History] New simulated account ids start above {highestKnownAccountId}.");
            Horizon.SERVER.MediusClass.StartServer();
        }

        if (HorizonServerConfiguration.EnableNAT)
            Horizon.NAT.NATClass.StartServer();

        if (HorizonServerConfiguration.EnableBWPS)
            Horizon.BWPS.BWPSClass.StartServer();

        if (HorizonServerConfiguration.EnableMuis)
            Horizon.MUIS.MuisClass.StartServer();

        if (HorizonServerConfiguration.EnableDME)
		{
           // Wait a bit of time for medius to properly start.
           await Task.Delay(5000).ConfigureAwait(false);
		   
           Horizon.DME.DmeClass.StartServer();
		}
    }

    private static void StartOrUpdateServer()
    {
        if (Horizon.DME.DmeClass.IsStarted)
            Horizon.DME.DmeClass.StopServer();

        if (Horizon.MUIS.MuisClass.IsStarted)
            Horizon.MUIS.MuisClass.StopServer();

        if (Horizon.BWPS.BWPSClass.IsStarted)
            Horizon.BWPS.BWPSClass.StopServer();

        if (Horizon.NAT.NATClass.IsStarted)
            Horizon.NAT.NATClass.StopServer();

        if (Horizon.SERVER.MediusClass.IsStarted)
            Horizon.SERVER.MediusClass.StopServer();

        MUMServer?.StopServer();

        if (HTTPBag != null)
        {
            foreach (var httpBag in HTTPBag)
            {
                httpBag.StopServer();
            }
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        if (HorizonServerConfiguration.EnableMedius)
            MultiServerLibrary.SSL.CertificateHelper.InitializeSSLChainSignedCertificates(HorizonServerConfiguration.HTTPSCertificateFile, HorizonServerConfiguration.HTTPSCertificatePassword,
                    HorizonServerConfiguration.HTTPSDNSList, HorizonServerConfiguration.HTTPSCertificateHashingAlgorithm);

        HorizonStarter().Wait();
    }

    static void Main()
    {
        if (!MultiServerLibrary.Extension.Microsoft.Win32API.IsWindows)
            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        else if (Environment.GetEnvironmentVariable("GTB_EMBEDDED") != "1")
        {
            TechnitiumLibrary.Net.Firewall.FirewallHelper.CheckFirewallEntries(Process.GetCurrentProcess().MainModule.FileName,
                null);
        }

        LoggerAccessor.SetupLogger("Horizon", Directory.GetCurrentDirectory());

#if DEBUG
        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            LoggerAccessor.LogError("[Program] - A FATAL ERROR OCCURED!");
            LoggerAccessor.LogError(args.ExceptionObject as Exception);
        };

        TaskScheduler.UnobservedTaskException += (sender, args) =>
        {
            LoggerAccessor.LogError("[Program] - A task has thrown a Unobserved Exception!");
            LoggerAccessor.LogError(args.Exception);
            args.SetObserved();
        };
#endif

        // GT4SpecII-Server: GeoIP downloads its database from a third-party site, so it runs only when asked for
        // (GTB_GEOIP=1). Without it the region lookups return nothing and the server runs the same.
        if (Environment.GetEnvironmentVariable("GTB_GEOIP") == "1")
            _ = Task.Run(GeoIP.Initialize);

        MultiServerLibraryConfiguration.RefreshVariables(configMultiServerLibraryPath);

        if (MultiServerLibraryConfiguration.EnableSNMPReports)
        {
            trapSender = new SnmpTrapSender(MultiServerLibraryConfiguration.SNMPHashAlgorithm.Name, MultiServerLibraryConfiguration.SNMPTrapHost, MultiServerLibraryConfiguration.SNMPUserName,
                    MultiServerLibraryConfiguration.SNMPAuthPassword, MultiServerLibraryConfiguration.SNMPPrivatePassword,
                    MultiServerLibraryConfiguration.SNMPEnterpriseOid);

            if (trapSender.report != null)
            {
                LoggerAccessor.RegisterPostLogAction(LogLevel.Information, (msg, args) =>
                {
                    if (MultiServerLibraryConfiguration.EnableSNMPReports)
                        trapSender!.SendInfo(msg);
                });

                LoggerAccessor.RegisterPostLogAction(LogLevel.Warning, (msg, args) =>
                {
                    if (MultiServerLibraryConfiguration.EnableSNMPReports)
                        trapSender!.SendWarn(msg);
                });

                LoggerAccessor.RegisterPostLogAction(LogLevel.Error, (msg, args) =>
                {
                    if (MultiServerLibraryConfiguration.EnableSNMPReports)
                        trapSender!.SendCrit(msg);
                });

                LoggerAccessor.RegisterPostLogAction(LogLevel.Critical, (msg, args) =>
                {
                    if (MultiServerLibraryConfiguration.EnableSNMPReports)
                        trapSender!.SendCrit(msg);
                });
#if DEBUG
                LoggerAccessor.RegisterPostLogAction(LogLevel.Debug, (msg, args) =>
                {
                    if (MultiServerLibraryConfiguration.EnableSNMPReports)
                        trapSender!.SendInfo(msg);
                });
#endif
            }
        }

        HorizonServerConfiguration.RefreshVariables(configPath);

        // GT4SpecII-Server: with GTB_EMBEDDED=1 the Prometheus metrics listener stays off, so no extra port is opened and a
        // local port collision cannot stop the server.
        if (Environment.GetEnvironmentVariable("GTB_EMBEDDED") == "1")
            HorizonServerConfiguration.EnableMetrics = false;

        StartOrUpdateServer();

        // GT4SpecII-Server: the key menu runs only on an interactive console: never with GTB_EMBEDDED=1, in a container,
        // or with no console input (a service, a redirected stdin), where reading keys would end or spin the program.
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true"
            && Environment.GetEnvironmentVariable("GTB_EMBEDDED") != "1" && !Console.IsInputRedirected)
        {
            while (true)
            {
                LoggerAccessor.LogInfo("Press any keys to access server actions...");

                Console.ReadLine();

                LoggerAccessor.LogInfo("Press one of the following keys to trigger an action: [R (Reboot),S (Shutdown)]");

                switch (char.ToLower(Console.ReadKey().KeyChar))
                {
                    case 's':
                        LoggerAccessor.LogWarn("Are you sure you want to shut down the server? [y/N]");

                        if (char.ToLower(Console.ReadKey().KeyChar) == 'y')
                        {
                            LoggerAccessor.LogInfo("Shutting down. Goodbye!");
                            Environment.Exit(0);
                        }
                        break;
                    case 'r':
                        LoggerAccessor.LogWarn("Are you sure you want to reboot the server? [y/N]");

                        if (char.ToLower(Console.ReadKey().KeyChar) == 'y')
                        {
                            LoggerAccessor.LogInfo("Rebooting!");

                            HorizonServerConfiguration.RefreshVariables(configPath);

                            StartOrUpdateServer();
                        }
                        break;
                }
            }
        }
        else
        {
            LoggerAccessor.LogWarn("\nConsole Inputs are locked while server is running. . .");

            Thread.Sleep(Timeout.Infinite);
        }
    }
}
