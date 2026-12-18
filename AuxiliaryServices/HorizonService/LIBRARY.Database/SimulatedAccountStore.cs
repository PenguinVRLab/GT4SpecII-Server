using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Horizon.LIBRARY.Database.Models;
using Newtonsoft.Json;

namespace Horizon.LIBRARY.Database
{
    /// <summary>
    /// GT4SpecII-Server (persistent accounts): the simulated
    /// database's accounts in one JSON file, so a restart keeps every account, password hash, friends list and ladder stat.
    /// Not stored, by design: the client's IP address and machine id (personal data; the only use of the IP is the
    /// same-IP guest login), clan membership (clans stay in memory in version 1), pending buddy invitations.
    /// Writes are atomic: the file is written beside the old one as .tmp, flushed to disk, then renamed over it; the last
    /// three versions are kept as .1 to .3. A file that does not parse is an error, never an empty store: replacing it
    /// would delete every account.
    /// </summary>
    public sealed class SimulatedAccountStore
    {
        public const int Version = 1;
        private const int KeepVersions = 3;

        public sealed class PersistedAccount
        {
            public int AccountId { get; set; }
            public string? AccountName { get; set; }
            public string? AccountPassword { get; set; }   // the PasswordHasher hash, never a password
            public AccountRelationDTO[]? Friends { get; set; }
            public AccountRelationDTO[]? Ignored { get; set; }
            public int[]? AccountStats { get; set; }
            public int[]? AccountWideStats { get; set; }
            public int[]? AccountCustomWideStats { get; set; }
            public string? MediusStats { get; set; }
            public bool IsBanned { get; set; }
            public int? AppId { get; set; }
            public string? Metadata { get; set; }
        }

        public sealed class FileModel
        {
            public int Version { get; set; } = SimulatedAccountStore.Version;
            public int NextAccountId { get; set; } = 1;
            public List<PersistedAccount> Accounts { get; set; } = new();
        }

        public string Path { get; }

        public SimulatedAccountStore(string path) => Path = path;

        /// <summary>The stored accounts and the next free id; an empty store when no file exists yet.
        /// Throws InvalidDataException when the file exists but cannot be read as a store.</summary>
        public (List<AccountDTO> accounts, int nextAccountId) Load()
        {
            if (!File.Exists(Path))
                return (new List<AccountDTO>(), 1);

            FileModel? model;
            try { model = JsonConvert.DeserializeObject<FileModel>(File.ReadAllText(Path)); }
            catch (Exception e) { throw new InvalidDataException($"account store {Path} does not parse: {e.Message}", e); }
            if (model == null || model.Accounts == null)
                throw new InvalidDataException($"account store {Path} is empty or has no account list");
            if (model.Version != Version)
                throw new InvalidDataException($"account store {Path} is version {model.Version}; this server reads version {Version}");

            List<AccountDTO> accounts = model.Accounts.Select(a => new AccountDTO
            {
                AccountId = a.AccountId,
                AccountName = a.AccountName,
                AccountPassword = a.AccountPassword,
                Friends = a.Friends ?? Array.Empty<AccountRelationDTO>(),
                Ignored = a.Ignored ?? Array.Empty<AccountRelationDTO>(),
                AccountStats = a.AccountStats,
                AccountWideStats = a.AccountWideStats,
                AccountCustomWideStats = a.AccountCustomWideStats,
                MediusStats = a.MediusStats,
                IsBanned = a.IsBanned,
                AppId = a.AppId,
                Metadata = a.Metadata
            }).ToList();
            int next = Math.Max(model.NextAccountId, accounts.Count == 0 ? 1 : accounts.Max(a => a.AccountId) + 1);
            return (accounts, next);
        }

        public void Save(IEnumerable<AccountDTO> accounts, int nextAccountId)
        {
            var model = new FileModel
            {
                NextAccountId = nextAccountId,
                Accounts = accounts.Select(a => new PersistedAccount
                {
                    AccountId = a.AccountId,
                    AccountName = a.AccountName,
                    AccountPassword = a.AccountPassword,
                    Friends = a.Friends,
                    Ignored = a.Ignored,
                    AccountStats = a.AccountStats,
                    AccountWideStats = a.AccountWideStats,
                    AccountCustomWideStats = a.AccountCustomWideStats,
                    MediusStats = a.MediusStats,
                    IsBanned = a.IsBanned,
                    AppId = a.AppId,
                    Metadata = a.Metadata
                }).ToList()
            };
            byte[] bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(model, Formatting.Indented));

            string? directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string temporary = Path + ".tmp";
            using (var fs = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);   // on disk before the rename makes it the store
            }

            if (File.Exists(Path))
            {
                for (int i = KeepVersions - 1; i >= 1; i--)
                    if (File.Exists($"{Path}.{i}"))
                        File.Move($"{Path}.{i}", $"{Path}.{i + 1}", true);
                File.Copy(Path, $"{Path}.1", true);
            }
            File.Move(temporary, Path, true);
        }
    }
}
