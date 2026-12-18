using DotNetty.Handlers.Logging;
using DotNetty.Transport.Bootstrapping;
using DotNetty.Transport.Channels;
using DotNetty.Transport.Channels.Sockets;
using Horizon.LIBRARY.Pipeline.Udp;
using System.Net;
using CustomLogger;
using DotNetty.Buffers;
using System.Text;
using MultiServerLibrary.Extension;

namespace Horizon.NAT
{
    /// <summary>
    /// SCE-RT NAT.
    /// </summary>
    public class NAT
    {
        public int Port => NATClass.Settings.Port;

        protected IEventLoopGroup? _workerGroup = null;
        protected IChannel? _boundChannel = null;
        protected SimpleDatagramHandler? _scertHandler = null;

        public NAT()
        {

        }

        /// <summary>
        /// Start the SCE-RT Server.
        /// </summary>
        public async Task Start()
        {
            _workerGroup = new MultithreadEventLoopGroup();

            _scertHandler = new SimpleDatagramHandler();

            // Queue all incoming messages
            _scertHandler.OnChannelMessage += (channel, message) =>
            {
                if (message.Sender is IPEndPoint sender && sender.Port != 0)
                {
                    IByteBuffer directBuf = message.Content;
                    if (directBuf.HasArray)
                    {
                        byte[] MsgArray = new byte[directBuf.ReadableBytes];
                        directBuf.GetBytes(directBuf.ReaderIndex, MsgArray);

                        // message has 4 bytes
                        if (MsgArray.Length == 4)
                        {
                            // get last byte in message
                            switch (MsgArray[3])
                            {
                                case 0xD4:
                                    // Not answear messages ending with 0xD4.
                                    break;
                                default:
                                    // get sender address and port
                                    byte[] senderAddress;
                                    ushort DestPort = (ushort)sender.Port;

                                    if (sender.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                                        senderAddress = sender.Address.MapToIPv4().GetAddressBytes();
                                    else
                                        senderAddress = sender.Address.GetAddressBytes();

                                    // GT4SpecII-Server: a source address gets a bounded number of answers (the source of a
                                    // datagram can be forged, and each request was answered three times and logged)
                                    if (!Horizon.SERVER.Medius.AbuseLimits.NatAllowed(sender.Address.ToString(), out bool firstInWindow)) /* gtb-nat-limit */
                                        break;

                                    // log to console (the first request of a source in each 10 s)
                                    if (firstInWindow)
                                        LoggerAccessor.LogInfo($"[NAT] - Received External IP {sender.Address} & Port {DestPort} request, sending their IP & Port as response!");

                                    // write response message
                                    IByteBuffer buffer = channel.Allocator.Buffer(6);
                                    buffer.WriteBytes(senderAddress);
                                    buffer.WriteUnsignedShort(DestPort);

                                    // send response message 3 times
                                    for (byte i = 0; i < 3; i++)
                                    {
                                        channel.WriteAsync(new DatagramPacket(buffer.Copy(), sender));
                                    }

                                    // flush channel
                                    channel.Flush();
                                    break;
                            }
                        }
                    }
                }
            };

            var bootstrap = new Bootstrap();
            bootstrap
                .Group(_workerGroup)
                .Channel<SocketDatagramChannel>()
                .Handler(new LoggingHandler(LogLevel.INFO))
                .Handler(new ActionChannelInitializer<IChannel>(channel =>
                {
                    IChannelPipeline pipeline = channel.Pipeline;

                    pipeline.AddLast(_scertHandler);
                }));

            _boundChannel = await bootstrap.BindAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Parse(System.Environment.GetEnvironmentVariable("GTB_BIND_IP") ?? "0.0.0.0"), Port));
        }

        /// <summary>
        /// Stop the server.
        /// </summary>
        public virtual async Task Stop()
        {
            try
            {
                if (_boundChannel != null)
                {
                    await _boundChannel.CloseAsync();
                    _boundChannel = null;
                }
            }
            finally
            {
                if (_workerGroup != null)
                    await Task.WhenAll(
                        _workerGroup.ShutdownGracefullyAsync(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1)));
            }
        }
    }
}
