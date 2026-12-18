using CustomLogger;
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Net;
using System.Text.RegularExpressions;
using MultiServerLibrary.AdBlocker;
using DNS.Protocol;
using System.Linq;
using MultiServerLibrary.Extension;
using DNSLibrary;
using System.Threading.Tasks;

namespace MitmDNS
{
    public static class DNSResolver
    {
        public static string ServerIp = "127.0.0.1";

        public static AdGuardFilterChecker AdChecker { get; set; } = new AdGuardFilterChecker();
        public static DanPollockChecker DanChecker { get; set; } = new DanPollockChecker();

        // GT4SpecII-Server: the upstream pool is built on the first FORWARDED question (allow_unsafe_requests on and a
        // name no rule answers), never at start, so with forwarding off no upstream socket is ever opened. Its size is
        // fixed: 4 x the core count was 512 sockets on a 128-core host, and the pool's fill loop never ended there.
        private const int UpstreamPoolSize = 8;
        private static readonly object _upstreamLock = new object();
        private static UdpClientService _udpClientService = null;

        private static UdpClientService Upstream
        {
            get
            {
                lock (_upstreamLock)
                    return _udpClientService ??= new UdpClientService(
                        (int)TimeSpan.FromSeconds(5).TotalMilliseconds,
                        (int)TimeSpan.FromSeconds(15).TotalMilliseconds,
                        UpstreamPoolSize);
            }
        }

        // GT4SpecII-Server: answers per source address. The source of a datagram can be forged, every question is
        // answered and logged, and there is no connection to count: one address gets GTB_DNS_PER_10S (100) answers in a
        // 10 s window (a console asks a handful of names when it goes online), the rest are dropped unanswered and
        // unlogged. The table of sources is bounded.
        public static readonly int PerSource10s = int.TryParse(Environment.GetEnvironmentVariable("GTB_DNS_PER_10S"), out int perSource) && perSource > 0 ? perSource : 100;
        private const int SourcesTracked = 4096;
        private sealed class SourceWindow { public DateTime Start; public int Count; }
        private static readonly Dictionary<string, SourceWindow> _sources = new();

        public static bool SourceAllowed(IPAddress source)
        {
            string key = source?.ToString() ?? "";
            lock (_sources)
            {
                DateTime now = DateTime.UtcNow;
                if (!_sources.TryGetValue(key, out SourceWindow w))
                {
                    if (_sources.Count >= SourcesTracked)
                        _sources.Clear();
                    _sources[key] = w = new SourceWindow { Start = now };
                }
                else if ((now - w.Start).TotalSeconds >= 10)
                {
                    w.Start = now;
                    w.Count = 0;
                }
                if (w.Count >= PerSource10s) /* gtb-dns-per-source */
                    return false;
                w.Count++;
                return true;
            }
        }

        // GT4SpecII-Server: a name as it may be written to the log. A DNS label can hold any byte, so a question could
        // carry a line break and write a line of its own into the log.
        public static string Printable(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            var sb = new System.Text.StringBuilder(Math.Min(name.Length, 255));
            foreach (char c in name)
            {
                if (sb.Length >= 255)
                    break;
                sb.Append(c > ' ' && c < (char)0x7F ? c : '?'); /* gtb-dns-printable */
            }
            return sb.ToString();
        }

        public static async Task<byte[]> ProcRequest(byte[] DnsReq)
        {
            // GT4SpecII-Server: drop anything that is not a query. A packet with the QR bit set is a response; answering
            // it lets a spoofed packet bounce between two servers.
            if (DnsReq == null || DnsReq.Length < 12 || (DnsReq[2] & 0x80) != 0)
                return null;

            bool treated = false;

            try
            {
                Request Req = Request.FromArray(DnsReq);

                if (Req.OperationCode == OperationCode.Query)
                {
                    Question question = Req.Questions.FirstOrDefault();

                    if (question == null)
                        return null;

                    string fullname = question.Name.ToString();

                    string shown = Printable(fullname);
                    LoggerAccessor.LogInfo($"[DNSResolver] - Host: {shown} was Requested.");

                    string url = null;

                    if (fullname.Length > 13 && fullname.EndsWith("in-addr.arpa") && IPAddress.TryParse(fullname[..^13], out IPAddress arparuleaddr)) // IPV4 Only.
                    {
                        if (arparuleaddr != null && arparuleaddr.AddressFamily == AddressFamily.InterNetwork)
                        {
                            // Split the IP address into octets
                            string[] octets = arparuleaddr.ToString().Split('.');

                            // Reverse the order of octets
                            Array.Reverse(octets);

                            // Join the octets back together
                            url = string.Join(".", octets);

                            treated = true;
                        }
                    }
                    else
                    {
                        if (MitmDNSServerConfiguration.EnableAdguardFiltering && AdChecker.isLoaded && AdChecker.IsDomainRefused(fullname))
                        {
                            url = "0.0.0.0";
                            treated = true;
                        }
                        else if (MitmDNSServerConfiguration.EnableDanPollockHosts && DanChecker.isLoaded)
                        {
                            IPAddress danAddr = DanChecker.GetDomainIP(fullname);
                            if (danAddr != null)
                            {
                                url = danAddr.ToString();
                                treated = true;
                            }
                        }

                        if (!treated && DNSConfigProcessor.DicRules != null && DNSConfigProcessor.DicRules.TryGetValue(fullname, out DnsSettings value))
                        {
                            if (value.Mode == HandleMode.Allow) url = fullname;
                            else if (value.Mode == HandleMode.Redirect) url = value.Address ?? "127.0.0.1";
                            else if (value.Mode == HandleMode.Deny) url = "NXDOMAIN";
                            treated = true;
                        }

                        if (!treated && DNSConfigProcessor.StarRules != null)
                        {
                            foreach (KeyValuePair<string, DnsSettings> rule in DNSConfigProcessor.StarRules)
                            {
                                Regex regex = new Regex(rule.Key);
                                if (!regex.IsMatch(fullname))
                                    continue;

                                if (rule.Value.Mode == HandleMode.Allow) url = fullname;
                                else if (rule.Value.Mode == HandleMode.Redirect) url = rule.Value.Address ?? "127.0.0.1";
                                else if (rule.Value.Mode == HandleMode.Deny) url = "NXDOMAIN";
                                treated = true;
                                break;
                            }
                        }
                    }

                    if (!treated && MitmDNSServerConfiguration.DNSAllowUnsafeRequests)
                    {
#if DEBUG
                        LoggerAccessor.LogInfo($"[DNSResolver] - Issuing mitm request for domain: {shown}");
#endif
                        UdpClientService upstream = Upstream;
                        var queueRes = upstream.Dequeue();
                        if (queueRes.Item1)
                        {
                            bool error = false;
                            var udpClient = queueRes.Item2;
                            try
                            {
                                await udpClient.SendAsync(DnsReq, DnsReq.Length).ConfigureAwait(false);

                                var res = udpClient.BeginReceive(null, null);
                                // begin recieve right after request
                                if (res.AsyncWaitHandle.WaitOne(upstream.SendTimeoutMs))
                                {
                                    IPEndPoint remoteEP = udpClient.Client.RemoteEndPoint as IPEndPoint;
#if DEBUG
                                    LoggerAccessor.LogInfo($"[DNSResolver] - Recieved message from endpoint:{remoteEP}, returning...");
#endif
                                    return udpClient.EndReceive(res, ref remoteEP);
                                }
                                else
                                    LoggerAccessor.LogWarn($"[DNSResolver] - No Bytes Recieved from UdpRequest.");
                            }
                            catch
                            {
                                error = true;
                            }
                            finally
                            {
                                upstream.ReturnToQueue(udpClient, error);
                            }
                        }
                    }
                    else
                    {
                        List<IPAddress> Ips = new();

                        if (!string.IsNullOrEmpty(url) && url != "NXDOMAIN")
                        {
                            try
                            {
                                if (!IPAddress.TryParse(url, out IPAddress address))
                                {
                                    foreach (var extractedIp in Dns.GetHostEntry(url).AddressList)
                                    {
                                        Ips.Add(extractedIp);
                                    }
                                }
                                else Ips.Add(address);
                            }
                            catch
                            {
                                Ips.Clear();
                            }
#if DEBUG
                            LoggerAccessor.LogInfo($"[DNSResolver] - Resolved: {shown} to: {string.Join(", ", Ips)}");
#endif
                            return Response.MakeType0DnsResponsePacket(DnsReq.Trim(), Ips);
                        }
                        else
                        {
                            LoggerAccessor.LogWarn($"[DNSResolver] - No domain found for: {shown}");

                            return Response.MakeType0DnsResponsePacket(DnsReq.Trim(), Ips);
                        }
                    }
                }
                else
                    LoggerAccessor.LogWarn($"[DNSResolver] - The requested OperationCode: {Req.OperationCode} is not yet supported, report to GITHUB!");
            }
            catch (Exception e)
            {
                // GT4SpecII-Server: the exception's type and message, not its stack trace (any packet can cause this line)
                LoggerAccessor.LogError($"[DNSResolver] - An assertion was thrown, not returning any results. (Exception:{e.GetType().FullName}: {Printable(e.Message)})");
            }

            return null;
        }
    }
}
