using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Horizon.SERVER.Medius
{
    /// <summary>
    /// Account password storage: salted PBKDF2-HMAC-SHA256.
    /// Stored form: <c>pbkdf2-sha256$&lt;iterations&gt;$&lt;salt base64&gt;$&lt;hash base64&gt;</c>.
    /// Accounts created before this change hold the upstream scheme, an unsalted SHA-256 hex digest of the password's
    /// UTF-8 bytes. Those still verify here, and <see cref="Verify"/> reports that they should be re-hashed, so the caller
    /// upgrades them on the next good login. Any other stored value (empty, "UNSET", malformed) never matches.
    /// </summary>
    public static class PasswordHasher
    {
        public const string Prefix = "pbkdf2-sha256$";

        /// <summary>PBKDF2-HMAC-SHA256 work factor (the OWASP 2023 figure). Raising it upgrades accounts on their next login.</summary>
        public const int Iterations = 600_000;

        private const int SaltBytes = 16;
        private const int HashBytes = 32;

        public static string Hash(string? password)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? string.Empty), salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
            return string.Create(CultureInfo.InvariantCulture, $"{Prefix}{Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
        }

        /// <summary>
        /// True when <paramref name="password"/> matches <paramref name="stored"/>. <paramref name="needsRehash"/> is true
        /// only on a match whose stored form is the legacy SHA-256 digest or uses fewer than <see cref="Iterations"/>.
        /// Comparisons are constant-time.
        /// </summary>
        public static bool Verify(string? password, string? stored, out bool needsRehash)
        {
            needsRehash = false;
            if (string.IsNullOrEmpty(stored))
                return false;

            byte[] passwordBytes = Encoding.UTF8.GetBytes(password ?? string.Empty);

            if (stored.StartsWith(Prefix, StringComparison.Ordinal))
            {
                string[] parts = stored.Split('$');
                if (parts.Length != 4
                    || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int iterations)
                    || iterations < 1)
                    return false;

                byte[] salt;
                byte[] expected;
                try
                {
                    salt = Convert.FromBase64String(parts[2]);
                    expected = Convert.FromBase64String(parts[3]);
                }
                catch (FormatException)
                {
                    return false;
                }
                if (salt.Length == 0 || expected.Length == 0)
                    return false;

                byte[] actual = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
                bool match = CryptographicOperations.FixedTimeEquals(actual, expected);
                needsRehash = match && iterations < Iterations;
                return match;
            }

            if (IsLegacySha256Hex(stored))
            {
                byte[] expected = Convert.FromHexString(stored);
                byte[] actual = SHA256.HashData(passwordBytes);
                bool match = CryptographicOperations.FixedTimeEquals(actual, expected);
                needsRehash = match;
                return match;
            }

            return false;
        }

        private static bool IsLegacySha256Hex(string value)
        {
            if (value.Length != 64)
                return false;
            foreach (char c in value)
            {
                if (!Uri.IsHexDigit(c))
                    return false;
            }
            return true;
        }
    }
}
