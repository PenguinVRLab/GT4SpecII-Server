using Horizon.LIBRARY.Database.Models;
using Horizon.RT.Common;

namespace Horizon.SERVER.Medius
{
    /// <summary>
    /// Password change for a logged-in account (MediusAccountUpdatePasswordRequest, handled by both MAS and MLS).
    /// Checks the old password against the stored hash, then stores a fresh salted hash of the new one.
    /// GT4SpecII-Server (session security): both hashes go through AbuseLimits.RunHash (at most
    /// GTB_HASH_CONCURRENCY at once, GTB_HASH_QUEUE waiting), and a wrong old password counts as a failed login for that
    /// IP and account (GTB_LOGIN_FAILS within GTB_LOGIN_WINDOW_SECONDS blocks further tries), so the request is neither an
    /// unthrottled password-guessing oracle nor a way to queue unbounded PBKDF2 work.
    /// </summary>
    public static class AccountPasswords
    {
        /// <summary>
        /// GT4SpecII-Server: checks a stored account's password, throttled and counted like a login (account deletion
        /// asks for it). An account id with no stored account (an anonymous session's) fails.
        /// </summary>
        public static async Task<MediusCallbackStatus> VerifyAsync(int accountId, string? accountName, string ip, string? password)
        {
            if (AbuseLimits.IsLoginThrottled(ip, accountName ?? string.Empty))
                return MediusCallbackStatus.MediusInvalidPassword;

            AccountDTO account = await HorizonServerConfiguration.Database.GetAccountById(accountId);
            if (account == null || !string.Equals(account.AccountName, accountName, StringComparison.OrdinalIgnoreCase))
                return MediusCallbackStatus.MediusRequestDenied;

            var verified = await AbuseLimits.RunHash(() => PasswordHasher.Verify(password, account.AccountPassword, out _));
            if (!verified.ran)
                return MediusCallbackStatus.MediusDBError;
            if (!verified.result)
            {
                AbuseLimits.RecordLoginFailure(ip, accountName ?? string.Empty);
                return MediusCallbackStatus.MediusInvalidPassword;
            }
            return MediusCallbackStatus.MediusSuccess;
        }

        public static async Task<MediusCallbackStatus> ChangeAsync(int accountId, string? accountName, string ip, string? oldPassword, string? newPassword)
        {
            if (AbuseLimits.IsLoginThrottled(ip, accountName ?? string.Empty))
                return MediusCallbackStatus.MediusInvalidPassword;

            AccountDTO account = await HorizonServerConfiguration.Database.GetAccountById(accountId);
            if (account == null)
                return MediusCallbackStatus.MediusDBError;

            var verified = await AbuseLimits.RunHash(() => PasswordHasher.Verify(oldPassword, account.AccountPassword, out _));
            if (!verified.ran)
                return MediusCallbackStatus.MediusDBError;   // hash queue full: refused, never queued without bound
            if (!verified.result)
            {
                AbuseLimits.RecordLoginFailure(ip, accountName ?? string.Empty);
                return MediusCallbackStatus.MediusInvalidPassword;
            }

            var hashed = await AbuseLimits.RunHash(() => PasswordHasher.Hash(newPassword));
            if (!hashed.ran)
                return MediusCallbackStatus.MediusDBError;

            return await HorizonServerConfiguration.Database.UpdateAccountPasswordHash(accountId, hashed.result)
                ? MediusCallbackStatus.MediusSuccess
                : MediusCallbackStatus.MediusDBError;
        }
    }
}
