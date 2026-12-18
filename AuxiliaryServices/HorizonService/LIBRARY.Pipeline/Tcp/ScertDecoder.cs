using CustomLogger;
using DotNetty.Buffers;
using DotNetty.Codecs;
using DotNetty.Transport.Channels;
using Horizon.LIBRARY.Pipeline.Attribute;
using Horizon.RT.Common;
using Horizon.RT.Models;
using System;
using System.Collections.Generic;

namespace Horizon.LIBRARY.Pipeline.Tcp
{
    public class ScertDecoder : MessageToMessageDecoder<IByteBuffer>
    {
        /// <summary>
        ///     Create a new instance.
        /// </summary>
        public ScertDecoder()
        {

        }

        // GT4SpecII-Server: what one connection may cost before it is closed. A game sends no frame the server cannot read
        // and one key exchange per connection. Anyone can send both without logging in: each unreadable frame cost an RSA
        // operation and a log line (some with a stack trace), each key exchange an RSA operation, a new session key and
        // a reply, all without limit.
        public const int MaxBadFrames = 8;        // then the connection is closed
        public const int LoggedBadFrames = 2;     // the first ones are logged; the rest of a connection's are silent
        public const int MaxKeyExchanges = 2;     // a third closes the connection

        protected override void Decode(IChannelHandlerContext context, IByteBuffer input, List<object> output)
        {
            if (!context.HasAttribute(Constants.SCERT_CLIENT))
                context.GetAttribute(Constants.SCERT_CLIENT).Set(new ScertClientAttribute());
            ScertClientAttribute scertClient = context.GetAttribute(Constants.SCERT_CLIENT).Get();
            if (scertClient.GtbClosing)
                return;     // dropped unread: this connection is being closed

            byte first = input.ReadableBytes > 0 ? input.GetByte(input.ReaderIndex) : (byte)0;
            int unreadableBefore = BaseScertMessage.GtbUnreadable;
            bool bad = false;
            BaseScertMessage.GtbQuiet = scertClient.GtbBadFrames >= LoggedBadFrames;
            BaseScertMessage.GtbOneLinePerFrame = true;
            try
            {
                object decoded = Decode(context, input);
                if (decoded is RT_MSG_CLIENT_CRYPTKEY_PUBLIC && ++scertClient.GtbKeyExchanges > MaxKeyExchanges)
                {
                    CloseForCost(context, scertClient, $"key exchange number {scertClient.GtbKeyExchanges} on one connection");
                    return;
                }
                if (decoded != null)
                    output.Add(decoded);
            }
            catch (Exception ex)
            {
                bad = true;
                if (!BaseScertMessage.GtbQuiet)
                    LoggerAccessor.LogWarn($"[ScertDecoder] - Tcp: Failed to decode a SCERT message. (Exception:{ex.GetType().FullName}: {ex.Message})");
            }
            finally
            {
                BaseScertMessage.GtbQuiet = false;
                BaseScertMessage.GtbOneLinePerFrame = false;
            }
            bad |= BaseScertMessage.GtbUnreadable != unreadableBefore;
            if (!bad)
                return;

            // the first frame of a game whose disc carries another key than this server's is exactly this
            if (scertClient.GtbBadFrames == 0 && (first & 0x7F) == (byte)RT_MSG_TYPE.RT_MSG_CLIENT_CRYPTKEY_PUBLIC)
                LoggerAccessor.LogWarn($"[KEY] the key exchange from {context.Channel.RemoteAddress} could not be read: that game's disc carries another key than this server's. A patched disc and a server work only as a matched pair (README).");
            if (++scertClient.GtbBadFrames >= MaxBadFrames)
                CloseForCost(context, scertClient, $"{scertClient.GtbBadFrames} frames the server could not read");
        }

        private static void CloseForCost(IChannelHandlerContext context, ScertClientAttribute scertClient, string why)
        {
            scertClient.GtbClosing = true;
            LoggerAccessor.LogWarn($"[ScertDecoder] - Tcp: closing {context.Channel.RemoteAddress}: {why}.");
            context.CloseAsync();
        }

        /// <summary>
        ///     Create a frame out of the <see cref="IByteBuffer" /> and return it.
        /// </summary>
        /// <param name="context">
        ///     The <see cref="IChannelHandlerContext" /> which this <see cref="ByteToMessageDecoder" /> belongs
        ///     to.
        /// </param>
        /// <param name="input">The <see cref="IByteBuffer" /> from which to read data.</param>
        /// <returns>The <see cref="IByteBuffer" /> which represents the frame or <c>null</c> if no frame could be created.</returns>
        protected virtual object Decode(IChannelHandlerContext context, IByteBuffer input)
        {
            byte id = input.GetByte(input.ReaderIndex);
            byte[] hash = null;
            long frameLength = input.GetShortLE(input.ReaderIndex + 1);
            int totalLength = 3;

            if (!context.HasAttribute(Constants.SCERT_CLIENT))
                context.GetAttribute(Constants.SCERT_CLIENT).Set(new ScertClientAttribute());
            ScertClientAttribute scertClient = context.GetAttribute(Constants.SCERT_CLIENT).Get();

            if (frameLength <= 0)
                return BaseScertMessage.Instantiate((RT_MSG_TYPE)(id & 0x7F), null, Array.Empty<byte>(), scertClient.MediusVersion != null ? (int)scertClient.MediusVersion : 108, scertClient.ApplicationID, scertClient.CipherService);

            if (id >= 0x80)
            {
                hash = new byte[4];
                input.GetBytes(input.ReaderIndex + 3, hash);
                totalLength += 4;
                id &= 0x7F;
            }

            if (frameLength < 0)
                throw new InvalidOperationException("negative pre-adjustment length field: " + frameLength);

            // never overflows because it's less than maxFrameLength
            int frameLengthInt = (int)frameLength;
            if (input.ReadableBytes < frameLengthInt)
                return null;

            // extract frame
            byte[] messageContents = new byte[frameLengthInt];
            input.GetBytes(input.ReaderIndex + totalLength, messageContents);

            input.SetReaderIndex(input.ReaderIndex + totalLength + frameLengthInt);
            return BaseScertMessage.Instantiate((RT_MSG_TYPE)id, hash, messageContents, scertClient.MediusVersion != null ? (int)scertClient.MediusVersion : 108, scertClient.ApplicationID, scertClient.CipherService);
        }
    }
}
