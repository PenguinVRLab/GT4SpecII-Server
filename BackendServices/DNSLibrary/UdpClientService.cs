/* From: https://github.com/colt-1/dns-over-https/blob/main/Dependencies/UdpClientService.cs

MIT License

Copyright (c) 2021 Spacedog Labs

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace DNSLibrary
{
    public class UdpClientService
    {
        public int SendTimeoutMs { get; }
        public int ReceiveTimeoutMs { get; }

        private int _currentDnsIndex = 0;

        private readonly Random _random = new Random();

        private readonly object _dnsLock = new object(); // lock for rotating providers

        private readonly string[] DNSServers = GetAvailableDNSServers();

        private string CurrentDnsServer
        {
            get
            {
                lock (_dnsLock)
                    return DNSServers[_currentDnsIndex];
            }
        }

        private readonly ConcurrentQueue<UdpClient> UdpClientQueue = new ConcurrentQueue<UdpClient>();

        // GT4SpecII-Server: the pool is bounded. _maxClients caps the clients that exist at once (queued or lent out);
        // _liveClients counts them. After CreationFailuresBeforeBackoff failed creations in a row, no creation is tried
        // until _retryAfterTicks (1 s, doubling to 30 s), so a host that refuses sockets is not hammered in a loop.
        private readonly int _maxClients;
        private int _liveClients = 0;
        private int _creationFailures = 0;
        private long _retryAfterTicks = 0;
        private const int CreationFailuresBeforeBackoff = 3;

        public UdpClientService(int SendTimeoutMs, int ReceiveTimeoutMs, int MaxConcurrentListeners = 10)
        {
            this.SendTimeoutMs = SendTimeoutMs;
            this.ReceiveTimeoutMs = ReceiveTimeoutMs;
            _maxClients = Math.Max(1, MaxConcurrentListeners);
            AddToClientQueue(_maxClients);
        }

        public (bool, UdpClient) Dequeue(int maxRetries = 20)
        {
            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                if (UdpClientQueue.TryDequeue(out UdpClient selectedClient))
                    return (true, selectedClient);
                // GT4SpecII-Server: an empty queue (all lent out, or earlier creations failed) gets a new client while
                // the pool is under its cap and not backing off
                if (attempt == 0)
                {
                    UdpClient created = TryCreateClient();
                    if (created != null)
                        return (true, created);
                }
                Thread.Sleep(1); // sleep for a milisecond
            }

            return (false, null);
        }

        /// <summary>
        /// Returns the UDP client to the queue.
        /// If renewClient is true, the existing client is disposed and replaced with a new instance.
        /// </summary>
        public void ReturnToQueue(UdpClient udpClient, bool renewClient)
        {
            // GT4SpecII-Server: a missing client is never queued (Dequeue would hand it out and the caller would throw)
            if (udpClient == null)
                return;

            if (renewClient)
            {
                try
                {
                    udpClient.Close();
                }
                catch { }
                Interlocked.Decrement(ref _liveClients);

                UdpClient renewed = TryCreateClient();
                if (renewed != null)
                    UdpClientQueue.Enqueue(renewed);
            }
            else
                UdpClientQueue.Enqueue(udpClient);
        }

        public void RotateDnsServer()
        {
            lock (_dnsLock)
            {
                int nextIndex;
                int sizeOfDNSServers = DNSServers.Length;
                do
                {
                    nextIndex = _random.Next(sizeOfDNSServers);
                } while (nextIndex == _currentDnsIndex && sizeOfDNSServers > 1); // ensure different server if possible

                _currentDnsIndex = nextIndex;

                CustomLogger.LoggerAccessor.LogWarn($"[UdpClientService] - Rotating DNS provider to {DNSServers[_currentDnsIndex]}.");
            }
        }

        // Returns available system DNS entries or defaults to google.
        private static string[] GetAvailableDNSServers()
        {
            string[] dnsServers = NetworkInterface.GetAllNetworkInterfaces()
                .Where(i => i.OperationalStatus == OperationalStatus.Up)
                .SelectMany(i => i.GetIPProperties()?.DnsAddresses ?? Enumerable.Empty<System.Net.IPAddress>())
                .Select(ip => ip.ToString())
                .Distinct() // remove duplicates
                .ToArray();

            if (dnsServers.Length == 0)
            {
                // Fallback to public DNS servers
                dnsServers = new string[]
                {
                    "8.8.8.8", // Google
                    "8.8.4.4", // Google secondary
                    "1.1.1.1", // Cloudflare
                    "1.0.0.1", // Cloudflare secondary
                    "9.9.9.9", // Quad9
                    "208.67.222.222" // OpenDNS
                };
            }

            return dnsServers;
        }


        private void AddToClientQueue(int MaxConcurrentListeners)
        {
            // GT4SpecII-Server: an int counter (a byte counter wrapped at 255, so any count over 255, e.g. 4 x 64 cores,
            // never ended and opened sockets until the host ran out), and a failed creation ends the fill instead of
            // queueing null; Dequeue creates the rest on demand
            for (int i = 0; i < MaxConcurrentListeners; i++)
            {
                UdpClient client = TryCreateClient();
                if (client == null)
                    break;
                UdpClientQueue.Enqueue(client);
            }
        }

        // GT4SpecII-Server: creates a client when the pool is under its cap and not backing off; null otherwise
        private UdpClient TryCreateClient()
        {
            if (Environment.TickCount64 < Interlocked.Read(ref _retryAfterTicks))
                return null;
            if (Interlocked.Increment(ref _liveClients) > _maxClients)
            {
                Interlocked.Decrement(ref _liveClients);
                return null;
            }

            UdpClient client = CreateNewUdpClient();
            if (client == null)
            {
                Interlocked.Decrement(ref _liveClients);
                int failures = Interlocked.Increment(ref _creationFailures);
                if (failures >= CreationFailuresBeforeBackoff)
                {
                    long waitMs = Math.Min(30000L, 1000L << Math.Min(failures - CreationFailuresBeforeBackoff, 5));
                    Interlocked.Exchange(ref _retryAfterTicks, Environment.TickCount64 + waitMs);
                    CustomLogger.LoggerAccessor.LogWarn($"[UdpClientService] - {failures} UDP client creations failed in a row, not retrying for {waitMs} ms.");
                }
            }
            else
                Interlocked.Exchange(ref _creationFailures, 0);

            return client;
        }

        private UdpClient CreateNewUdpClient()
        {
            UdpClient client = null;

            try
            {
                // GT4SpecII-Server: create, then connect, so the socket is ours to close when the connect fails (the
                // UdpClient(host, port) constructor left it open until the finalizer ran)
                System.Net.IPAddress server = System.Net.IPAddress.Parse(CurrentDnsServer);
                client = new UdpClient(server.AddressFamily);

                client.Client.SendTimeout = SendTimeoutMs;
                client.Client.ReceiveTimeout = ReceiveTimeoutMs;

                client.Connect(server, 53);
            }
            catch (SocketException ex)
            {
                CustomLogger.LoggerAccessor.LogError($"[UdpClientService] - A Socket Exception was thrown while creating UDP client, returning null state. (Exception:{ex})");
                client?.Dispose();
                client = null;
            }
            catch (Exception ex)
            {
                CustomLogger.LoggerAccessor.LogError($"[UdpClientService] - An exception was thrown while creating UDP client, returning null state. (Exception:{ex})");
                client?.Dispose();
                client = null;
            }

            return client;
        }
    }
}
