using CustomLogger;
using DotNetty.Handlers.Logging;
using DotNetty.Handlers.Timeout;
using DotNetty.Transport.Bootstrapping;
using DotNetty.Transport.Channels;
using DotNetty.Transport.Channels.Sockets;
using Horizon.RT.Common;
using Horizon.RT.Models;
using Horizon.RT.Cryptography.RC;
using Horizon.SERVER.PluginArgs;
using Horizon.LIBRARY.Pipeline.Tcp;
using System.Collections.Concurrent;
using System.Net;
using Horizon.MUM.Models;
using MultiServerLibrary.Extension;

namespace Horizon.SERVER.Medius
{
    public abstract class BaseMediusComponent : IMediusComponent
    {
        public static Random RNG = new();

        public enum ClientState
        {
            DISCONNECTED,
            CONNECTED,
            HELLO,
            HANDSHAKE,
            CONNECT_1,
            AUTHENTICATED
        }

        public abstract int TCPPort { get; set; }
        public abstract int UDPPort { get; set; }

        public IPAddress IPAddress => MediusClass.SERVER_IP;

        protected IEventLoopGroup? _bossGroup = null;
        protected IEventLoopGroup? _workerGroup = null;
        protected ConcurrentBag<IChannel?>? _boundChannel = null;
        protected ScertServerHandler? _scertHandler = null;
        private uint _clientCounter = 0;

        public class ChannelData
        {
            public int ApplicationId { get; set; } = 0;
            public ClientObject? ClientObject { get; set; } = null;
            public ClientObject? MeClientObject { get; set; } = null;
            public string? MachineId { get; set; } = null;
            public ConcurrentQueue<BaseScertMessage> RecvQueue { get; } = new ConcurrentQueue<BaseScertMessage>();
            public ConcurrentQueue<BaseScertMessage> SendQueue { get; } = new ConcurrentQueue<BaseScertMessage>();

            public ClientState State { get; set; } = ClientState.DISCONNECTED;

            // GT4SpecII-Server (session security): set by the first RT_MSG_CLIENT_CONNECT_TCP on this connection;
            // MAS, MLS and MPS drop any later one (each repeat used to create and register another ClientObject)
            public bool GtbConnectSeen { get; set; } = false;

            public bool? IsBanned { get; set; } = null;

            /// <summary>
            /// When true, all messages from this client will be ignored.
            /// </summary>
            public bool Ignore { get; set; } = false;
            public DateTime TimeConnected { get; set; } = DateTimeUtils.GetHighPrecisionUtcTime();


            /// <summary>
            /// Timesout client if they haven't authenticated after a given number of seconds.
            /// </summary>
            public bool ShouldDestroy => ClientObject == null && (DateTimeUtils.GetHighPrecisionUtcTime() - TimeConnected).TotalSeconds > MediusClass.GetAppSettingsOrDefault(ApplicationId).ClientTimeoutSeconds;
        }

        protected ConcurrentQueue<IChannel> _forceDisconnectQueue = new ConcurrentQueue<IChannel>();
        protected ConcurrentDictionary<string, ChannelData> _channelDatas = new ConcurrentDictionary<string, ChannelData>();

        // GT4SpecII-Server: every open connection of every Medius component (MAS, MLS, MPS, ...), by channel id. A player
        // moves from MAS to the lobby on a NEW connection, and the session then belongs to that one. Upstream marked the
        // session as having no connection whenever ANY of its connections closed, so when the old MAS connection's close
        // was handled after the lobby connection had attached (a late close; observed on a server a few seconds old and
        // reproduced by a client that closes MAS half a second after attaching to the lobby), the player was logged out
        // with a live lobby connection. A connection's close now ends the session's connection only when no other open
        // connection holds the same session. (Upstream knew the order could happen: MLS.cs held every lobby connect for
        // 500 ms "in case" MAS cut the connection late, for a Ratchet beta. That delay was removed here earlier because
        // it stalled every player on the connection; this is the cause it covered.)
        // A session is attached by its access token and session key, on MAS, MLS or MPS alike, so only their holder can
        // keep a second connection on it. The game holds two only during a hop: MAS then the lobby for the player, MAS
        // then MPS for a host's server session.
        private static readonly ConcurrentDictionary<string, ChannelData> _allChannelDatas = new ConcurrentDictionary<string, ChannelData>();

        private static bool HeldByAnotherConnection(ClientObject client, ChannelData closing)
        {
            foreach (var other in _allChannelDatas.Values)
                if (!ReferenceEquals(other, closing) && other.State != ClientState.DISCONNECTED && ReferenceEquals(other.ClientObject, client))
                    return true; /* gtb-late-close */
            return false;
        }

        protected PS2_RC4? _sessionCipher = null;

        protected DateTime _timeLastEcho = DateTimeUtils.GetHighPrecisionUtcTime();


        public virtual async void Start()
        {
            _bossGroup = new MultithreadEventLoopGroup(1);
            _workerGroup = new MultithreadEventLoopGroup();

            _scertHandler = new ScertServerHandler();

            // Add client on connect
            _scertHandler.OnChannelActive += (channel) =>
            {
                string key = channel.Id.AsLongText();
                var data = new ChannelData()
                {
                    State = ClientState.CONNECTED
                };
                _channelDatas.TryAdd(key, data);
                _allChannelDatas.TryAdd(key, data);

                OnConnected(channel);
            };

            // Remove client on disconnect
            _scertHandler.OnChannelInactive += (channel) => SafeAsync.Fire(async () =>
            {
                // out of the shared list first, before anything that can fail or wait: an entry left behind would count
                // as a live holder and keep its session "connected" after every other close
                string key = channel.Id.AsLongText();
                _allChannelDatas.TryRemove(key, out _);
                await Tick(channel);
                if (_channelDatas.TryRemove(key, out var data))
                {
                    data.State = ClientState.DISCONNECTED;
                    if (data.ClientObject != null && !HeldByAnotherConnection(data.ClientObject, data))
                        data.ClientObject.OnDisconnected();
                }

                await OnDisconnected(channel);
            }, "BaseMediusComponent.OnChannelInactive");

            // Queue all incoming messages
            _scertHandler.OnChannelMessage += (channel, message) =>
            {
                string key = channel.Id.AsLongText();
                if (_channelDatas.TryGetValue(key, out var data))
                {
                    // Don't queue message if client is ignored
                    if (!data.Ignore)
                    {
                        // Don't queue if banned
                        if (data.IsBanned == null || data.IsBanned == false)
                        {
                            // GT4SpecII-Server (session security): a bounded queue per connection (AbuseLimits.RecvQueueCap)
                            if (data.RecvQueue.Count >= AbuseLimits.RecvQueueCap)
                            {
                                LoggerAccessor.LogWarn($"[{GetType().Name}] - {channel.RemoteAddress} has {data.RecvQueue.Count} messages waiting (GTB_RECV_QUEUE); closing it");
                                data.Ignore = true;
                                _ = channel.CloseAsync();
                                return;
                            }
                            data.RecvQueue.Enqueue(message);

                            if (message is RT_MSG_SERVER_ECHO serverEcho)
                                data.ClientObject?.OnRecvServerEcho(serverEcho);
                            else if (message is RT_MSG_CLIENT_ECHO clientEcho)
                                data.ClientObject?.OnRecvClientEcho(clientEcho);

                            data.ClientObject?.OnRecv(message);
                        }
                    }
                }

                // Log if id is set
                if (message.CanLog())
                    LoggerAccessor.LogInfo($"MEDIUS RECV {data?.ClientObject},{channel}: {message}");
            };

            var bootstrap = new ServerBootstrap();
                bootstrap
                    .Group(_bossGroup, _workerGroup)
                    .Channel<TcpServerSocketChannel>()
                    .Handler(new LoggingHandler(LogLevel.INFO))
                    .ChildHandler(new ActionChannelInitializer<ISocketChannel>(channel =>
                    {
                        IChannelPipeline pipeline = channel.Pipeline;

                        // GT4SpecII-Server: connection caps per IP and in total, and an idle timeout (AbuseLimits)
                        pipeline.AddLast(new Horizon.SERVER.Medius.ConnectionLimitHandler());
                        pipeline.AddLast(new ReadTimeoutHandler(Horizon.SERVER.Medius.AbuseLimits.IdleSeconds));
                        pipeline.AddLast(new WriteTimeoutHandler(60 * 15));
                        pipeline.AddLast(new ScertEncoder());
                        pipeline.AddLast(new ScertIEnumerableEncoder());
                        pipeline.AddLast(new ScertTcpFrameDecoder(DotNetty.Buffers.ByteOrder.LittleEndian, 2048, 1, 2, 0, 0, false));
                        pipeline.AddLast(new ScertDecoder());
                        pipeline.AddLast(new ScertMultiAppDecoder());
                        pipeline.AddLast(_scertHandler);
                    }))
                    .ChildOption(ChannelOption.TcpNodelay, true)
                    .ChildOption(ChannelOption.SoTimeout, 1000 * 60 * 15);

                System.Net.IPAddress bindAddress = System.Net.IPAddress.Parse(System.Environment.GetEnvironmentVariable("GTB_BIND_IP") ?? "0.0.0.0");
                _boundChannel = new ConcurrentBag<IChannel?> { await bootstrap.BindAsync(new System.Net.IPEndPoint(bindAddress, TCPPort)), (UDPPort != 0) ? await bootstrap.BindAsync(new System.Net.IPEndPoint(bindAddress, UDPPort)) : null };
                // Overlay adapters such as ZeroTier can deliberately reject a host
                // connecting back to its own overlay address.  Keep public game
                // traffic bound only to the selected interface and provide a second,
                // local-only listener for the DME's authenticated MAS/MPS clients.
                // GT4SpecII-Server: not when the main listener already takes every address (GTB_BIND_IP unset = 0.0.0.0, as in
                // a container): that listener includes loopback, and a second bind of the same port crashed Horizon with
                // "Address already in use".
                if (System.Environment.GetEnvironmentVariable("GTB_EMBEDDED") == "1" && !System.Net.IPAddress.IsLoopback(bindAddress)
                    && !bindAddress.Equals(System.Net.IPAddress.Any) && !bindAddress.Equals(System.Net.IPAddress.IPv6Any))
                    _boundChannel.Add(await bootstrap.BindAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, TCPPort)));
        }

        public void Log()
        {

        }

        public virtual async Task Stop()
        {
            try
            {
                if (_boundChannel != null)
                {
                    foreach (var boundChannel in _boundChannel)
                    {
                        if (boundChannel != null)
                            await boundChannel.CloseAsync();
                    }

                    _boundChannel = null;
                }
            }
            finally
            {
                if (_bossGroup != null && _workerGroup != null)
                    await Task.WhenAll(
                        _bossGroup.ShutdownGracefullyAsync(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1)),
                        _workerGroup.ShutdownGracefullyAsync(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1)));
            }
        }

        public async Task Tick()
        {
            if (_scertHandler == null || _scertHandler.Group == null)
                return;

            // Tick clients
#if NET8_0_OR_GREATER
            /* ToArray() is necessary, else, weird issues happens in NET8.0+ (https://github.com/dotnet/runtime/issues/105576) */
            await TickChannels(_scertHandler.Group.ToArray());
#else
            await TickChannels(_scertHandler.Group.ToArray());
#endif
            // Disconnect and remove timedout unauthenticated channels
            while (_forceDisconnectQueue.TryDequeue(out var channel))
            {
                // Send disconnect message
                _ = ForceDisconnectClient(channel);

                // Remove
                _channelDatas.TryRemove(channel.Id.AsLongText(), out var d);
                _allChannelDatas.TryRemove(channel.Id.AsLongText(), out _);

                // Logout
                d?.ClientObject?.Logout();

                LoggerAccessor.LogWarn($"REMOVING CHANNEL {channel},{d},{d?.ClientObject}");

                // close after 5 seconds
                _ = Task.Run(async () =>
                {
                    await Task.Delay(5000);
                    try { await channel.CloseAsync(); } catch { }
                });
            }
        }

        // GT4SpecII-Server (session security): the global tick used to await every channel's tick, so one client
        // whose handler waited (a password hash, a database call) held every other player until it finished. Each channel's
        // tick now runs on its own: a channel whose previous tick is still running is skipped this round (its messages stay
        // in order, one tick at a time), and a round waits at most RoundWaitMs for the others.
        private readonly ConcurrentDictionary<string, Task> _channelTicks = new();
        private const int RoundWaitMs = 50;

        private async Task TickChannels(IChannel[] channels)
        {
            List<Task> started = new();
            foreach (IChannel c in channels)
            {
                string k = c.Id.AsLongText();
                if (_channelTicks.TryGetValue(k, out Task? running) && !running.IsCompleted)
                    continue;
                Task t = Tick(c);
                if (t.IsCompleted)
                    _channelTicks.TryRemove(k, out _);
                else
                {
                    _channelTicks[k] = t;
                    started.Add(t);
                }
            }
            // forget finished ticks (closed channels never tick again)
            foreach (var kv in _channelTicks)
                if (kv.Value.IsCompleted)
                    _channelTicks.TryRemove(kv.Key, out _);
            if (started.Count > 0)
                await Task.WhenAny(Task.WhenAll(started), Task.Delay(RoundWaitMs));
        }

        protected virtual Task OnConnected(IChannel clientChannel)
        {
            return Task.CompletedTask;
        }

        protected virtual Task OnDisconnected(IChannel clientChannel)
        {
            return Task.CompletedTask;
        }

        protected virtual async Task Tick(IChannel clientChannel)
        {
            if (clientChannel == null)
                return;

            List<BaseScertMessage> responses = new List<BaseScertMessage>();
            string key = clientChannel.Id.AsLongText();

            try
            {
                if (_channelDatas.TryGetValue(key, out var data))
                {
                    // Destroy
                    if (data.ShouldDestroy)
                    {
                        _forceDisconnectQueue.Enqueue(clientChannel);
                        return;
                    }

                    // Ignore
                    if (data.Ignore)
                        return;

                    // Process all messages in queue
                    while (data.RecvQueue.TryDequeue(out var message))
                    {
                        try
                        {
                            // Send to plugins
                            // Ignore if ignored
                            if (!await PassMessageToPlugins(clientChannel, data, message, true) && data.State != ClientState.DISCONNECTED)
                                await ProcessMessage(message, clientChannel, data);
                        }
                        catch (Exception e)
                        {
                            LoggerAccessor.LogError($"[BaseMediusComponent] - clientChannel ticking thrown an assertion while processing the message queue, FORCE DISCONNECTING CLIENT {data} || {data.ClientObject}. (Exception:{e})");
                            _ = ForceDisconnectClient(clientChannel);
                            data.Ignore = true;
                        }
                    }

                    // Send if writeable
                    if (clientChannel.IsWritable)
                    {
                        // Add send queue to responses
                        while (data.SendQueue.TryDequeue(out var message))
                        {
                            // Send to plugins
                            // Ignore if ignored
                            if (!await PassMessageToPlugins(clientChannel, data, message, false))
                                responses.Add(message);
                        }

                        if (data.ClientObject != null)
                        {
                            // Echo
                            if (data.ClientObject.MediusVersion > 108 && (DateTimeUtils.GetHighPrecisionUtcTime() - data.ClientObject.UtcLastServerEchoSent).TotalSeconds > MediusClass.GetAppSettingsOrDefault(data.ClientObject.ApplicationId).ServerEchoIntervalSeconds)
                                data.ClientObject.QueueServerEcho();

                            // Add client object's send queue to responses
                            while (data.ClientObject.SendMessageQueue.TryDequeue(out var message))
                            {
                                // Send to plugins
                                // Ignore if ignored
                                if (!await PassMessageToPlugins(clientChannel, data, message, false))
                                    responses.Add(message);
                            }
                        }

                        if (responses.Count > 0)
                            _ = clientChannel.WriteAndFlushAsync(responses);
                    }
                    else
                    {
                        // GT4SpecII-Server (session security): a client that sends requests but never reads its
                        // replies keeps the socket unwritable, and the replies piled up here without bound.
                        int waiting = data.SendQueue.Count + (data.ClientObject?.SendMessageQueue.Count ?? 0);
                        if (waiting > AbuseLimits.SendQueueCap)
                        {
                            LoggerAccessor.LogWarn($"[{GetType().Name}] - {clientChannel.RemoteAddress} is not reading: {waiting} replies waiting (GTB_SEND_QUEUE); closing it");
                            data.Ignore = true;
                            _ = clientChannel.CloseAsync();
                        }
                    }
                }
            }
            catch (Exception e)
            {
                LoggerAccessor.LogError($"[BaseMediusComponent] - clientChannel ticking thrown an assertion. (Exception:{e})");
                _forceDisconnectQueue.Enqueue(clientChannel);
            }
        }

        protected virtual Task QueueBanMessage(ChannelData? data, string msg = "You have been banned!")
        {
            // Send ban message
            data?.SendQueue.Enqueue(new RT_MSG_SERVER_SYSTEM_MESSAGE()
            {
                Severity = (byte)MediusClass.GetAppSettingsOrDefault(data.ApplicationId).BanSystemMessageSeverity,
                EncodingType = DME_SERVER_ENCODING_TYPE.DME_SERVER_ENCODING_UTF8,
                LanguageType = DME_SERVER_LANGUAGE_TYPE.DME_SERVER_LANGUAGE_US_ENGLISH,
                EndOfMessage = true,
                Message = msg
            });

            return Task.CompletedTask;
        }

        protected virtual void QueueClanKickMessage(ChannelData data, string msg)
        {
            // Send clan kick message
            data.SendQueue.Enqueue(new RT_MSG_SERVER_SYSTEM_MESSAGE()
            {
                Severity = (byte)MediusClass.GetAppSettingsOrDefault(data.ApplicationId).BanSystemMessageSeverity,
                EncodingType = DME_SERVER_ENCODING_TYPE.DME_SERVER_ENCODING_UTF8,
                LanguageType = DME_SERVER_LANGUAGE_TYPE.DME_SERVER_LANGUAGE_US_ENGLISH,
                EndOfMessage = true,
                Message = msg
            });
        }

        protected abstract Task ProcessMessage(BaseScertMessage message, IChannel clientChannel, ChannelData data);

        #region Channel

        protected async Task ForceDisconnectClient(IChannel channel)
        {
            try
            {
                // send force disconnect message
                await channel.WriteAndFlushAsync(new RT_MSG_SERVER_FORCED_DISCONNECT()
                {
                    Reason = SERVER_FORCE_DISCONNECT_REASON.SERVER_FORCED_DISCONNECT_ERROR
                });

                // close channel
                await channel.CloseAsync();
            }
            catch
            {
                // Silence exception since the client probably just closed the socket before we could write to it
            }
        }

        #endregion

        #region Queue

        public void Queue(BaseScertMessage message, params IChannel[]? clientChannels)
        {
            Queue(message, (IEnumerable<IChannel>?)clientChannels);
        }

        public void Queue(BaseScertMessage message, IEnumerable<IChannel>? clientChannels)
        {
            if (clientChannels != null)
            {
                foreach (IChannel clientChannel in clientChannels)
                    if (clientChannel != null)
                        if (_channelDatas.TryGetValue(clientChannel.Id.AsLongText(), out ChannelData? data))
                            data.SendQueue.Enqueue(message);
            }
        }

        public void Queue(IEnumerable<BaseScertMessage> messages, params IChannel[] clientChannels)
        {
            Queue(messages, (IEnumerable<IChannel>)clientChannels);
        }

        public void Queue(IEnumerable<BaseScertMessage> messages, IEnumerable<IChannel> clientChannels)
        {
            foreach (IChannel clientChannel in clientChannels)
                if (clientChannel != null)
                    if (_channelDatas.TryGetValue(clientChannel.Id.AsLongText(), out ChannelData? data))
                        foreach (var message in messages)
                            data.SendQueue.Enqueue(message);
        }

        #endregion

        #region Plugins

        protected async Task<bool> PassMessageToPlugins(IChannel clientChannel, ChannelData data, BaseScertMessage message, bool isIncoming)
        {
            OnMessageArgs onMsg = new(isIncoming)
            {
                Player = data.ClientObject,
                Channel = clientChannel,
                Message = message
            };

            // Send to plugins
            await MediusClass.Plugins.OnMessageEvent(message.Id, onMsg);
            if (onMsg.Ignore)
                return true;

            // Send medius message to plugins
            if (message is RT_MSG_CLIENT_APP_TOSERVER clientApp)
            {
                OnMediusMessageArgs onMediusMsg = new(isIncoming)
                {
                    Player = data.ClientObject,
                    Channel = clientChannel,
                    Message = clientApp.Message
                };
                if (clientApp.Message != null)
                    await MediusClass.Plugins.OnMediusMessageEvent(clientApp.Message.PacketClass, clientApp.Message.PacketType, onMediusMsg);
                if (onMediusMsg.Ignore)
                    return true;
            }
            else if (message is RT_MSG_SERVER_APP serverApp)
            {
                OnMediusMessageArgs onMediusMsg = new(isIncoming)
                {
                    Player = data.ClientObject,
                    Channel = clientChannel,
                    Message = serverApp.Message
                };
                if (serverApp.Message != null)
                    await MediusClass.Plugins.OnMediusMessageEvent(serverApp.Message.PacketClass, serverApp.Message.PacketType, onMediusMsg);
                if (onMediusMsg.Ignore)
                    return true;
            }

            return false;
        }

        #endregion

        protected uint GenerateNewScertClientId()
        {
            return _clientCounter++;
        }
    }
}
