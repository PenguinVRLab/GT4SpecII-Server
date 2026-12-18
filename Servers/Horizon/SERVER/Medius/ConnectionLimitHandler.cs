// GT4SpecII-Server: the first handler of every public Medius/MUIS TCP pipeline. It counts the connection against
// AbuseLimits (per client IP and in total) and closes it at once when either cap is reached, before any message is
// read; a counted connection is released when it closes. One instance per channel (it remembers what it counted).
// A loopback connection (the server's own DME, AbuseLimits.IsInternal) is passed through uncounted.
using System.Net;
using CustomLogger;
using DotNetty.Transport.Channels;

namespace Horizon.SERVER.Medius
{
    public sealed class ConnectionLimitHandler : ChannelHandlerAdapter
    {
        private string? _countedIp;
        private bool _internal;

        public static string IpOf(EndPoint? remote)
        {
            if (remote is IPEndPoint ep)
                return (ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address).ToString();
            return remote?.ToString() ?? "unknown";
        }

        public override void ChannelActive(IChannelHandlerContext context)
        {
            string ip = IpOf(context.Channel.RemoteAddress);
            if (AbuseLimits.IsInternal(ip))
            {
                _internal = true;
                context.FireChannelActive();
                return;
            }
            if (!AbuseLimits.TryOpenConnection(ip))
            {
                LoggerAccessor.LogWarn($"[LIMIT] Refused a connection from {ip}: {AbuseLimits.ConnectionsOf(ip)} open from it " +
                                       $"(cap {AbuseLimits.MaxConnectionsPerIp} per IP, {AbuseLimits.MaxConnectionsTotal} in all).");
                context.CloseAsync();
                return;                       // never reaches the Medius handler: no client state is created
            }
            _countedIp = ip;
            context.FireChannelActive();
        }

        public override void ChannelInactive(IChannelHandlerContext context)
        {
            if (_internal)
            {
                _internal = false;
                context.FireChannelInactive();
                return;
            }
            if (_countedIp != null)
            {
                AbuseLimits.CloseConnection(_countedIp);
                _countedIp = null;
                context.FireChannelInactive();
            }
            // an uncounted (refused) connection never fired Active downstream, so it does not fire Inactive either
        }
    }
}
