using System.Collections.Generic;

namespace Horizon.LIBRARY.Pipeline.Udp
{
    /// <summary>
    /// GT4SpecII-Server: splits a run of encoded messages into datagrams. Messages stay in order; a batch grows while the
    /// total length of its messages stays below the limit, and a message that would reach the limit starts the next batch
    /// (a single message longer than the limit is a batch of its own). Replaces the helper the datagram encoders used
    /// from a file this fork does not ship.
    /// </summary>
    public static class ScertPacketBatches
    {
        public static IEnumerable<List<byte[]>> BySize(IEnumerable<byte[]> messages, int maxLength)
        {
            List<byte[]> batch = new();
            int total = 0;
            foreach (byte[] message in messages)
            {
                if (batch.Count > 0 && total + message.Length >= maxLength)
                {
                    yield return batch;
                    batch = new List<byte[]>();
                    total = 0;
                }
                batch.Add(message);
                total += message.Length;
            }
            if (batch.Count > 0)
                yield return batch;
        }
    }
}
