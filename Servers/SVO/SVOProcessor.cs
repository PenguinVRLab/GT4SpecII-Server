using CustomLogger;
using MultiServerLibrary.Extension;
using MultiServerLibrary.HTTP;
using SpaceWizards.HttpListener;
using SpaceWizards.HttpListener.CustomServers;
using Server.SVO_CLI.SVOGames;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SVO
{
    public class SVOProcessor
    {
        private readonly HTTPServer? _server;

        public SVOProcessor()
        {
            if (_server == null)
            {
                _server = new HTTPServer
                {
                    PreferHttpSys = false, // low priority TODO, make SVO more dynamic in that aspect (if it really matters...).
                    FireClientAsTask = false
                };
            }
        }

        public void Start(string host, X509Certificate2? certificate = null, int MaxConcurrentListeners = 10, CancellationToken token = default)
        {
            _server!.Host = host;
            ushort listenerPort = 10058;
            if (ushort.TryParse(Environment.GetEnvironmentVariable("GTB_TEST_SVO_PORT"), out ushort testPort))
                listenerPort = testPort;
            ushort startingSVOPort = (ushort)(listenerPort + 2);

            _ = _server.StartAsync(
                new Dictionary<ushort, bool>() { { listenerPort, false } }, // Prefer using a single listener (SVO is not performance critical), the rest will be populated later.
                MaxConcurrentListeners,
                (serverPort, listener) =>
                {
                    if (listener is HttpListener managed)
                    {
                        if (certificate != null)
                        {
                            System.Net.IPAddress hostAddr = System.Net.IPAddress.Parse(InternetProtocolUtils.GetFirstActiveIPAddress(host, System.Net.IPAddress.Any.ToString()));

                            managed.SetCertificate(hostAddr, startingSVOPort + 1, certificate);
                            managed.SetCertificate(hostAddr, startingSVOPort + 2, certificate);
                        }
#pragma warning disable
                        managed.SslProtocols = SslProtocols.Ssl2 | SslProtocols.Default | SslProtocols.Tls11 | SslProtocols.Tls12;
#pragma warning restore
                        for (byte i = 0; i < 3; i++)
                        {
                            int port = startingSVOPort + i;

                            string prefix = $"http{(i == 0 ? string.Empty : 's')}://{host}:{port}/";
                            managed.Prefixes.Add(prefix);
                            LoggerAccessor.LogInfo($"[SVO] - Added supplemental prefix: {prefix}.");
                        }
                    }
                },
                null,
                null,
                (serverPort, listenerCtx, remoteEP) =>
                {
                    _ = ProcessMessagesFromClient((HttpListenerContext)listenerCtx, remoteEP, token);
                },
                token
                );
        }

        public void Stop()
        {
            _server?.Stop();
        }

        private static Task ProcessMessagesFromClient(HttpListenerContext listenerCtx, System.Net.IPEndPoint remoteEP, CancellationToken token) =>
            Task.Run(async () =>
            {
                bool isAllowed = false;

                try
                {
                    listenerCtx.Response.KeepAlive = SVOServerConfiguration.EnableKeepAlive;

                    string absolutepath = listenerCtx.Request.Url.AbsolutePath;
                    string clientip = remoteEP.Address.ToString();
                    int clientport = remoteEP.Port;

                    if (!string.IsNullOrEmpty(absolutepath))
                    {
                        string? UserAgent = null;

                        if (!string.IsNullOrEmpty(listenerCtx.Request.UserAgent))
                            UserAgent = listenerCtx.Request.UserAgent.ToLower();

                        if (!string.IsNullOrEmpty(UserAgent) && UserAgent.Contains("bytespider")) // Get Away TikTok.
                            LoggerAccessor.LogInfo($"[SVO] - Client - {clientip}:{clientport} Requested the SVO Server while not being allowed!");
                        else
                        {
                            LoggerAccessor.LogInfo($"[SVO] - Client - {clientip}:{clientport} Requested the SVO Server with absolute URL : {absolutepath}");
                            isAllowed = true;
                        }
                    }

                    if (isAllowed)
                    {
                        // GT4SpecII-Server: GT4 only. The PlayStation 3 game handlers (Home, Warhawk, MotorStorm, Buzz,
                        // Starhawk, SOCOM, SingStar, Twisted Metal, Wipeout; RFOM and Killzone 2 were unreferenced) and
                        // Home's unauthenticated /dataloaderweb/queue upload were removed.
                        if (absolutepath.Contains("/GT4_XML/"))
                        {
                            GT4Beta.GT4_XML_SVO(listenerCtx);
                            return;
                        }
                        else
                        {
                            // Only meant to be used with fairly small files.
                            string filePath = Path.Combine(SVOServerConfiguration.SVOStaticFolder, absolutepath[1..]);

                            // GT4SpecII-Server: compare with the folder plus a separator, so a sibling folder whose name
                            // starts with the same text is not inside it.
                            if (
                                !Path.GetFullPath(
                                Path.Combine(SVOServerConfiguration.SVOStaticFolder, absolutepath[1..])
                            ).StartsWith(
                                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(SVOServerConfiguration.SVOStaticFolder)) + Path.DirectorySeparatorChar,
                                    StringComparison.Ordinal
                                )
                            )
                                listenerCtx.Response.StatusCode = (int)System.Net.HttpStatusCode.Forbidden;
                            else
                            {
                                if (File.Exists(filePath))
                                {
                                    listenerCtx.Response.StatusCode = (int)System.Net.HttpStatusCode.OK;
                                    listenerCtx.Response.ContentType = HTTPProcessor.GetMimeType(Path.GetExtension(filePath), HTTPProcessor.MimeTypes);

                                    listenerCtx.Response.Headers.Add("Access-Control-Allow-Origin", "*");
                                    listenerCtx.Response.Headers.Add("Date", DateTime.Now.ToString("r"));
                                    listenerCtx.Response.Headers.Add("ETag", Guid.NewGuid().ToString()); // Well, kinda wanna avoid client caching.
                                    listenerCtx.Response.Headers.Add("Last-Modified", File.GetLastWriteTime(filePath).ToString("r"));

                                    byte[] FileContent = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);

                                    if (listenerCtx.Response.OutputStream.CanWrite)
                                    {
                                        try
                                        {
                                            listenerCtx.Response.ContentLength64 = FileContent.Length;
                                            await listenerCtx.Response.OutputStream.WriteAsync(FileContent).ConfigureAwait(false);
                                        }
                                        catch
                                        {
                                            // Not Important.
                                        }
                                    }
                                }
                                else
                                    listenerCtx.Response.StatusCode = (int)System.Net.HttpStatusCode.NotFound;
                            }
                        }
                    }
                    else
                        listenerCtx.Response.StatusCode = (int)System.Net.HttpStatusCode.Forbidden;

                    if (listenerCtx.Response.StatusCode < 400)
                        LoggerAccessor.LogInfo($"[SVO] - {clientip}:{clientport} -> {listenerCtx.Response.StatusCode}");
                    else
                    {
                        switch (listenerCtx.Response.StatusCode)
                        {
                            case (int)System.Net.HttpStatusCode.NotFound:
                            case (int)System.Net.HttpStatusCode.NotImplemented:
                            case (int)System.Net.HttpStatusCode.RequestedRangeNotSatisfiable:
                                LoggerAccessor.LogWarn($"[SVO] - {clientip}:{clientport} -> {listenerCtx.Response.StatusCode}");
                                break;

                            default:
                                LoggerAccessor.LogError($"[SVO] - {clientip}:{clientport} -> {listenerCtx.Response.StatusCode}");
                                break;
                        }
                    }
                }
                catch (HttpListenerException e)
                {
                    // Unfortunately, some client side implementation of HTTP (like RPCS3) freeze the interface at regular interval.
                    // This will cause server to throw error 64 (network interface not openned anymore)
                    // In that case, we send internalservererror so client try again.

                    int errorCode = e.ErrorCode;

                    if (errorCode != 995 && errorCode != 64)
                        LoggerAccessor.LogError("[SVO] - HttpListenerException ERROR: " + e.Message);

                    listenerCtx.Response.StatusCode = (int)System.Net.HttpStatusCode.InternalServerError;
                }
                catch (Exception e)
                {
                    LoggerAccessor.LogError("[SVO] - Exception ERROR: " + e.Message);

                    listenerCtx.Response.StatusCode = (int)System.Net.HttpStatusCode.InternalServerError;
                }

                try
                {
                    listenerCtx.Response.OutputStream.Close();
                }
                catch
                {
                }
                listenerCtx.Response.Close();
            });
    }
}
