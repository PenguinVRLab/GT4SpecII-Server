using System.Text;

namespace Horizon.LIBRARY.Common.Stream
{
    public class MessageReader : System.IO.BinaryReader
    {
        public int MediusVersion { get; set; }
        public int AppId { get; set; }
        public MessageReader(System.IO.Stream input) : base(input) { }
        public MessageReader(System.IO.Stream input, Encoding encoding) : base(input, encoding) { }
        public MessageReader(System.IO.Stream input, Encoding encoding, bool leaveOpen) : base(input, encoding, leaveOpen) { }

        // GT4SpecII-Server (session security): message classes read a count or length from the wire and then allocate or
        // loop that many times. A malformed message claiming ~4 billion entries made Horizon allocate gigabytes and spin in
        // the network decoder.

        /// <summary>Bytes left in the message (int.MaxValue when the stream cannot tell).</summary>
        public long Remaining => BaseStream.CanSeek ? BaseStream.Length - BaseStream.Position : int.MaxValue;

        /// <summary>Never allocate more than the message still holds: BinaryReader.ReadBytes allocates the requested size first.</summary>
        public override byte[] ReadBytes(int count)
            => base.ReadBytes(count < 0 ? count : (int)System.Math.Min(count, Remaining));

        /// <summary>The same for chars (BinaryReader.ReadChars also allocates the requested size first); every char takes at
        /// least one byte.</summary>
        public override char[] ReadChars(int count)
            => base.ReadChars(count < 0 ? count : (int)System.Math.Min(count, Remaining));

        /// <summary>A count read from the wire, checked against the bytes left: each entry takes at least minBytesEach.</summary>
        public int BoundCount(long count, int minBytesEach)
        {
            if (count < 0 || count * System.Math.Max(1, minBytesEach) > Remaining)
                throw new System.IO.InvalidDataException($"count {count} does not fit the {Remaining} bytes left in the message");
            return (int)count;
        }
    }
}