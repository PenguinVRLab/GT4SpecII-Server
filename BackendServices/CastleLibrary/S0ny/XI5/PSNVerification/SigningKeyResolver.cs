using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.OpenSsl;
using System.Collections.Generic;
using System.IO;

namespace CastleLibrary.S0ny.XI5.PSNVerification
{
    public static class SigningKeyResolver
    {
#if !DISABLE_PSN_XI5_VERIFICATION
        // Map Title IDs to PSN signing keys
        private static readonly Dictionary<string, List<ITicketPublicSigningKey>> PsnKeys = new Dictionary<string, List<ITicketPublicSigningKey>>(System.StringComparer.OrdinalIgnoreCase)
        {
            // GT4SpecII-Server: no game signing keys ship (GT4 is a PS2 title and never sends a PSN ticket), so every
            // PS3 ticket login is refused. An operator who needs one adds the title's public key here.
        };
#endif
        /// <summary>
        /// Returns the appropriate signing key based on the issuer and title ID.
        /// </summary>
        public static List<ITicketPublicSigningKey> GetSigningKeys(string issuer, string titleId)
        {
#if !DISABLE_PSN_XI5_VERIFICATION
            // psn game signing key
            lock (PsnKeys)
            {
                if (!string.IsNullOrWhiteSpace(titleId) && PsnKeys.TryGetValue(titleId, out List<ITicketPublicSigningKey> psnKeys))
                    return new List<ITicketPublicSigningKey>(psnKeys);
            }

            // no default signing key ships: the caller treats null as "cannot verify" and refuses the ticket
            return null;
#else
            return null;
#endif
        }

        public static bool VerifyTicketSignature(byte[] hashedMessage, string pemStr, DerSequence seq)
        {
            using (PemReader pr = new PemReader(new StringReader(pemStr)))
            {
                ECDsaSigner ECDsaPSN = new ECDsaSigner();
                ECDsaPSN.Init(false, (ECPublicKeyParameters)pr.ReadObject());
                return ECDsaPSN.VerifySignature(hashedMessage, ((DerInteger)seq[0]).Value, ((DerInteger)seq[1]).Value);
            }
        }
    }
}
