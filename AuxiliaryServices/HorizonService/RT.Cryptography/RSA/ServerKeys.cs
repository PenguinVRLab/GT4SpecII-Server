using CustomLogger;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using System;

namespace Horizon.RT.Cryptography.RSA
{
    /// <summary>
    /// The server's RSA key. This file is the only place a key is written in the source.
    ///
    /// THE PROJECT KEY BELOW IS PUBLIC ON PURPOSE AND GIVES NO SECRECY. Both halves are printed here. A PS2 game
    /// encrypts its first message (the key exchange) with a public key stored on its disc, and nothing the server sends
    /// can change which key that is. GT4SpecII-ServerPatch writes this key's public half onto the disc, and the server
    /// holds the matching private half so that it can read that first message. That is the key's whole job: it makes a
    /// patched disc and this server a matched pair. It hides nothing (anyone can read this file), it proves nobody's
    /// identity, and message encryption is off by default for every title (AppSettings.EnableEncryption, MUIS
    /// EncryptMessages). Do not treat traffic to this server as private.
    ///
    /// A disc that carries another key (an unpatched disc, or one patched for another server) cannot log in to a
    /// server using this key, and a disc patched for this key cannot log in to a server using another.
    ///
    /// An operator may put a key of their own in the settings files; then only discs carrying that key's public half
    /// can log in. All six key settings must hold the same key: MUIS, MAS and MLS read a game's key exchange with
    /// DefaultKey, MPS reads it with MPSKey, and the race host service starts its own connections to MPS and MAS with
    /// MPS.Key and MAS.Key. Configured() checks each of them and says what it finds.
    /// </summary>
    public static class ServerKeys
    {
        // 512-bit RSA, public exponent 17: the parameters the PS2 cipher uses. Generated once for this project.
        private const string ProjectModulus = "8085566350600265607153354653589250329387015178121343685605973819641303124426555382005627915655733375983238595471100746469552227667612790980239416821279921";
        private const string ProjectPrivateExponent = "4756215500353097415972561560934853134933538340071378638591749305671354779074338544471965145768356844918649130110117623513546290438664621542997239216718673";

        /// <summary>The project's own key: the default for every key setting.</summary>
        public static RsaKeyPair Project { get; } = new(new BigInteger(ProjectModulus, 10), BigInteger.ValueOf(17), new BigInteger(ProjectPrivateExponent, 10));

        /// <summary>A new random 512-bit RSA key pair with public exponent 17 (for an operator who wants a key of their own).</summary>
        public static RsaKeyPair Generate()
        {
            BigInteger e = BigInteger.ValueOf(17);
            RsaKeyPairGenerator generator = new();
            generator.Init(new RsaKeyGenerationParameters(e, new SecureRandom(), 512, 80));
            var pair = generator.GenerateKeyPair();
            var pub = (RsaKeyParameters)pair.Public;
            var priv = (RsaKeyParameters)pair.Private;
            return new RsaKeyPair(pub.Modulus, e, priv.Exponent);
        }

        /// <summary>A key the PS2 cipher can use: a 512-bit odd modulus, and a private exponent that undoes the public one.</summary>
        public static bool IsUsable(RsaKeyPair key)
        {
            if (key?.N == null || key.E == null || key.D == null)
                return false;
            if (key.N.BitLength != 512 || !key.N.TestBit(0) || key.E.SignValue <= 0 || key.D.SignValue <= 0)
                return false;
            BigInteger probe = BigInteger.ValueOf(0x47543453);
            return probe.ModPow(key.E, key.N).ModPow(key.D, key.N).Equals(probe);
        }

        public static bool IsProject(RsaKeyPair key)
            => key?.N != null && key.E != null && key.D != null && key.N.Equals(Project.N) && key.E.Equals(Project.E) && key.D.Equals(Project.D);

        /// <summary>Where Configured() writes its lines (the server's warning log; a check replaces it).</summary>
        public static Action<string> Warn = text => LoggerAccessor.LogWarn(text);

        private static readonly object _lock = new();
        private static RsaKeyPair _inUse;
        private static string _inUseFrom;

        /// <summary>
        /// The key to use for a key a settings file names, with one warning line for each thing an operator should know:
        /// a missing or unusable key (the project key is used instead: such a key failed every connection), a key that is
        /// not the project key (allowed; only discs carrying it can log in), and key settings that differ from each other
        /// (then a game is refused on some ports, or the race host service cannot reach MPS or MAS).
        /// </summary>
        public static RsaKeyPair Configured(string settingsName, RsaKeyPair key)
        {
            // The server reads its settings files again every few seconds, so this runs every few seconds: each line is
            // written when what it reports changes, not at every read.
            RsaKeyPair use = key;
            if (!IsUsable(key))
            {
                Say(settingsName, key == null ? "missing" : "unusable " + key.N + " " + key.E + " " + key.D,
                    $"[KEY] {settingsName}: the configured key is {(key == null ? "missing" : "not a usable 512-bit RSA key")}. The project key is used instead.");
                use = Project;
            }
            else if (!IsProject(key))
                Say(settingsName, "other " + key.N,
                    $"[KEY] {settingsName}: the configured key is not the project key. Only a disc that carries this key can log in; a disc patched with GT4SpecII-ServerPatch gets error 0:0:0:7 at server select. To go back to the project key, remove that entry from the settings file and start again (README).");
            else
                Say(settingsName, "project", null);

            lock (_lock)
            {
                if (_inUse != null && !_inUse.N.Equals(use.N))
                    Say("pair " + settingsName, _inUseFrom + " " + _inUse.N + " " + use.N,
                        $"[KEY] {settingsName} and {_inUseFrom} name different keys. Every key setting must hold the same key: with different ones a game is refused on some ports, or races cannot be hosted (README).");
                else
                    Say("pair " + settingsName, "same", null);
                _inUse = use;
                _inUseFrom = settingsName;
            }
            return use;
        }

        private static readonly System.Collections.Generic.Dictionary<string, string> _said = new();

        // Writes text when the state of this subject differs from the last one reported (null text: nothing to say).
        private static void Say(string subject, string state, string text)
        {
            lock (_lock)
            {
                if (_said.TryGetValue(subject, out string last) && last == state) /* gtb-key-line-once */
                    return;
                _said[subject] = state;
            }
            if (text != null)
                Warn(text);
        }

        /// <summary>Forget which key is in use (for checks).</summary>
        public static void Reset()
        {
            lock (_lock) { _inUse = null; _inUseFrom = null; _said.Clear(); }
        }
    }
}
