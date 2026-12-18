using Org.BouncyCastle.Math;
using Horizon.RT.Common;
using Horizon.LIBRARY.Common.Stream;
using System;
using CastleLibrary.Utils;
using CustomLogger;
using System.IO;

namespace Horizon.RT.Models
{
    [ScertMessage(RT_MSG_TYPE.RT_MSG_SERVER_HELLO)]
    public class RT_MSG_SERVER_HELLO : BaseScertMessage
    {
        public override RT_MSG_TYPE Id => RT_MSG_TYPE.RT_MSG_SERVER_HELLO;

        //PS2
        public ushort protocolVersion = 0x0071;
        public ushort encryptionVersion = 0x0001;

        //PS3 
        public bool MLS = false;
        public byte EncryptFlagDisable = 0x02;

        // PS3 (Medius 112/113) clients get a certificate in the server hello, with the server's RSA modulus written at
        // offset 0x194. This fork ships no such certificate (they are Sony identity material): an operator who needs PS3
        // encryption puts the two certificate files in static/scert/. Without them a PS3 112/113 client gets the plain
        // hello and a warning; PS2 clients (GT4) never receive a certificate either way.
        public static byte[]? Ps3MasCertificate = LoadCertificate("ps3-mas-cert.bin");
        public static byte[]? Ps3MlsCertificate = LoadCertificate("ps3-mls-cert.bin");
        private static bool _warnedNoCertificate;

        private static byte[]? LoadCertificate(string name)
        {
            string path = Path.Combine(Directory.GetCurrentDirectory(), "static", "scert", name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        public BigInteger RsaPublicKey = BigInteger.Zero;

        public RT_MSG_SERVER_HELLO()
        {

        }

        public override void Deserialize(MessageReader reader)
        {
            protocolVersion = reader.ReadUInt16();
            encryptionVersion = reader.ReadUInt16();
        }

        public override void Serialize(MessageWriter writer)
        {
            //If PS3 Medius Version 112/113, Send PS3 MAS Cert for Encryption/Decryption
            byte[]? ps3Certificate = MLS ? Ps3MlsCertificate : Ps3MasCertificate;
            if ((writer.MediusVersion == 112 || writer.MediusVersion == 113) && ps3Certificate == null)
            {
                if (!_warnedNoCertificate)
                {
                    _warnedNoCertificate = true;
                    LoggerAccessor.LogWarn("[RT_MSG_SERVER_HELLO] A PS3 Medius 112/113 client connected, but static/scert/ has no PS3 certificate: sending the plain hello.");
                }
                writer.Write(protocolVersion);
                writer.Write(encryptionVersion);
            }
            else if ((writer.MediusVersion == 112 || writer.MediusVersion == 113) && !MLS)
            {
                // serialize rsa modulus
                // this is sent in server hello at offset 0x194
                // we're going to overwrite the cert at that offset to store the rsa modulus
                var rsakey = RsaPublicKey.ToByteArrayUnsigned();

                // fix to 64 bytes (512 bit)
                Array.Resize(ref rsakey, 0x40);

                // copy to cert
                byte[] cert = (byte[])Ps3MasCertificate!.Clone();
                Array.Copy(rsakey, 0, cert, 0x194, rsakey.Length);

                // write
                writer.Write(cert);
            }
            //If PS3 Medius Version 112/113, and is MLS, Send PS3 MLS Cert for Encryption/Decryption
            else if ((writer.MediusVersion == 112 || writer.MediusVersion == 113) && MLS)
            {
                // serialize rsa modulus
                // this is sent in server hello at offset 0x194
                // we're going to overwrite the cert at that offset to store the rsa modulus
                var rsakey = RsaPublicKey.ToByteArrayUnsigned();

                // fix to 64 bytes (512 bit)
                Array.Resize(ref rsakey, 0x40);

                // copy to cert
                byte[] cert = (byte[])Ps3MlsCertificate!.Clone();
                Array.Copy(rsakey, 0, cert, 0x194, rsakey.Length);

                // write
                writer.Write(cert);
            }
            else //Send PS2 Server Hello
            {
                writer.Write(protocolVersion);
                writer.Write(encryptionVersion);
            }
        }

        public override string ToString()
        {
            return base.ToString() + " " +
                $"protocolVersion: {protocolVersion} " +
                $"encryptionVersion: {encryptionVersion} " +
                $"rsakey: {RsaPublicKey}";
        }
    }
}
