using System.Globalization;
using System.Text;

namespace Horizon.SERVER.Medius
{
    /// <summary>
    /// Client-supplied text (account names, debug messages) before the server stores or logs it.
    /// The protocol reader keeps every byte up to the first NUL, so a 32-byte name can carry newlines, escape codes
    /// and other control characters.
    /// </summary>
    public static class ClientText
    {
        /// <summary>
        /// True for a name the server will create or log in: not empty, and no control characters (C0, DEL, C1),
        /// U+FFFD (bytes that were not valid UTF-8), line/paragraph separators, or bidirectional override/isolate
        /// characters. Deliberately not an allow-list, so the names GT4's own keyboard produces still pass.
        /// </summary>
        public static bool IsAcceptableAccountName(string? name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            foreach (char c in name)
            {
                if (IsUnsafe(c))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Client text for one log line: unsafe characters become escapes (\n, \r, \t, \uXXXX), so a client cannot
        /// start a new log line, send terminal escape codes or reorder the line. Text without them comes back
        /// unchanged. Null renders as "(null)".
        /// </summary>
        public static string ForLog(string? text)
        {
            if (text == null)
                return "(null)";

            StringBuilder? sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (!IsUnsafe(c))
                {
                    sb?.Append(c);
                    continue;
                }
                sb ??= new StringBuilder(text.Length + 16).Append(text, 0, i);
                switch (c)
                {
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                }
            }
            return sb?.ToString() ?? text;
        }

        private static bool IsUnsafe(char c) =>
            char.IsControl(c)
            || c == (char)0xFFFD                          // replacement char: bytes that were not valid UTF-8
            || c == (char)0x2028 || c == (char)0x2029     // line / paragraph separator
            || (c >= (char)0x202A && c <= (char)0x202E)   // bidi embedding / override
            || (c >= (char)0x2066 && c <= (char)0x2069);  // bidi isolate
    }
}
