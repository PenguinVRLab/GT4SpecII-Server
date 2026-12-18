using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Math;
using System;

namespace Horizon.RT.Cryptography.RSA
{
    [JsonConverter(typeof(RsaKeyPairConverter))]
    public class RsaKeyPair
    {
        public BigInteger N { get; protected set; }
        public BigInteger E { get; protected set; }
        public BigInteger D { get; protected set; }

        public RsaKeyPair()
        {

        }

        public RsaKeyPair(BigInteger n, BigInteger e, BigInteger d)
        {
            N = n;
            E = e;
            D = d;
        }

        public PS2_RSA ToPS2() => new PS2_RSA(N, E, D);
        public PS3_RSA ToPS3() => new PS3_RSA(N, E, D);
    }

    public class RsaKeyPairConverter : JsonConverter
    {
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            RsaKeyPair rsa = (RsaKeyPair)value;

            writer.WriteStartObject();
            writer.WritePropertyName("n");
            serializer.Serialize(writer, rsa.N.ToString());
            writer.WritePropertyName("e");
            serializer.Serialize(writer, rsa.E.ToString());
            writer.WritePropertyName("d");
            serializer.Serialize(writer, rsa.D.ToString());
            writer.WriteEndObject();
        }

        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            // GT4SpecII-Server: a key entry that cannot be read (null, not an object, a part missing or not a number) gives
            // a key ServerKeys.Configured reports as unusable and replaces, where it threw and stopped the settings load.
            if (reader.TokenType == JsonToken.Null)
                return null;
            JToken token = JToken.Load(reader);
            try
            {
                return new RsaKeyPair(new BigInteger((string)token["n"], 10), new BigInteger((string)token["e"], 10), new BigInteger((string)token["d"], 10));
            }
            catch (Exception)
            {
                return new RsaKeyPair(BigInteger.Zero, BigInteger.Zero, BigInteger.Zero);
            }
        }

        public override bool CanConvert(Type objectType)
        {
            return objectType == typeof(RsaKeyPair);
        }
    }
}