namespace Horizon.RT.Common
{
    /// <summary>
    /// Text for log lines built from client messages. A message's ToString() is logged (MEDIUS RECV with message logging
    /// on, and the "INVALID OPERATION ... sent {request}" lines), so a secret it carries is written as "[redacted]" when
    /// present and "" when empty: the log still shows whether one was sent, never what it was.
    /// </summary>
    public static class LogText
    {
        public static string Secret(object? value)
        {
            string? s = value switch
            {
                null => null,
                char[] chars => new string(chars),
                _ => value.ToString(),
            };
            return string.IsNullOrEmpty(s?.TrimEnd('\0')) ? string.Empty : "[redacted]";
        }
    }
}
