using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HereSprint;

internal sealed class AppLock(string root) : IDisposable
{
    private const int Iterations = 600_000;
    private static readonly byte[] Magic = "HS01"u8.ToArray();
    private const string Slot = "HereSprint password slot v1";
    private string Metadata => Path.Combine(root, "privacy.json");
    private byte[]? _key;
    private readonly object _files = new();
    public static AppLock? Current { get; set; }
    public static AppLock? ForRoot(string path) => Current is { } active &&
        string.Equals(Path.GetFullPath(path), Path.GetFullPath(active.Root), StringComparison.OrdinalIgnoreCase) ? active : null;
    public string Root => root;
    public bool Enabled => File.Exists(Metadata);
    public bool HelloEnabled => Enabled && ReadConfig().Hello is not null;
    public string? DatabasePassword => Enabled ? Convert.ToHexString(RequireKey()) : null;

    private sealed record Config(byte[] Salt, byte[] Password, byte[]? Hello);

    private Config ReadConfig() => JsonSerializer.Deserialize<Config>(File.ReadAllText(Metadata), Json.Web)
        ?? throw new UserError("The app lock configuration could not be read.");

    public void Enroll(string password, bool verifiedHello)
    {
        if (Enabled) throw new UserError("The app lock is already enabled.");
        if (password.Length is < 10 or > 256) throw new UserError("Use a password with 10 to 256 characters.");
        Directory.CreateDirectory(root);
        byte[] salt = RandomNumberGenerator.GetBytes(24);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] wrapper = Derive(password, salt);
        try
        {
            var config = new Config(salt, Seal(key, wrapper, Slot),
                verifiedHello ? ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser) : null);
            AtomicWrite(Metadata, JsonSerializer.SerializeToUtf8Bytes(config, Json.Web));
            _key = key;
        }
        catch { CryptographicOperations.ZeroMemory(key); throw; }
        finally { CryptographicOperations.ZeroMemory(wrapper); }
    }

    public bool OpenPassword(string password)
    {
        var config = ReadConfig();
        byte[] wrapper = Derive(password, config.Salt);
        try { SetKey(Unseal(config.Password, wrapper, Slot)); return true; }
        catch (CryptographicException) { return false; }
        finally { CryptographicOperations.ZeroMemory(wrapper); }
    }

    // Call only after UserConsentVerifier returns Verified for this window.
    public void OpenVerifiedHello()
    {
        var hello = ReadConfig().Hello ?? throw new UserError("Windows Hello is not enabled for this app.");
        SetKey(ProtectedData.Unprotect(hello, null, DataProtectionScope.CurrentUser));
    }

    private void SetKey(byte[] key)
    {
        ClearKey();
        _key = key;
    }

    public void ClearKey()
    {
        if (_key is { } key) CryptographicOperations.ZeroMemory(key);
        _key = null;
    }

    public void Dispose() => ClearKey();

    private byte[] RequireKey() => _key ?? throw new UserError("Unlock HereSprint to access this data.");
    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Seal(byte[] bytes, byte[] key, string purpose)
    {
        byte[] result = new byte[32 + bytes.Length];
        Magic.CopyTo(result, 0);
        RandomNumberGenerator.Fill(result.AsSpan(4, 12));
        using var cipher = new AesGcm(key, 16);
        cipher.Encrypt(result.AsSpan(4, 12), bytes, result.AsSpan(32), result.AsSpan(16, 16), Encoding.UTF8.GetBytes(purpose));
        return result;
    }

    private static byte[] Unseal(byte[] bytes, byte[] key, string purpose)
    {
        if (bytes.Length < 32 || !IsSealed(bytes)) throw new CryptographicException("Unrecognized protected data.");
        byte[] result = new byte[bytes.Length - 32];
        using var cipher = new AesGcm(key, 16);
        cipher.Decrypt(bytes.AsSpan(4, 12), bytes.AsSpan(32), bytes.AsSpan(16, 16), result, Encoding.UTF8.GetBytes(purpose));
        return result;
    }

    public static bool IsSealed(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Magic);
    public byte[] Protect(byte[] bytes, string purpose) => Seal(bytes, RequireKey(), purpose);
    public byte[] Unprotect(byte[] bytes, string purpose) => Unseal(bytes, RequireKey(), purpose);

    private static void AtomicWrite(string target, byte[] bytes)
    {
        string part = target + ".saving";
        try
        {
            using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(part, target, overwrite: true);
        }
        finally { File.Delete(part); }
    }

    public void EnsureProtected()
    {
        if (!Enabled) return;
        SqliteConnection.ClearAllPools();
        var password = DatabasePassword;
        string db = Path.Combine(root, "heresprint.db");
        if (File.Exists(db) && IsPlainSqlite(db)) ConvertDatabase(db, password!);
        string avatars = Path.Combine(root, "avatars");
        if (Directory.Exists(avatars))
        {
            foreach (string file in Directory.EnumerateFiles(avatars, "*.image"))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                var bytes = File.ReadAllBytes(file);
                if (!IsSealed(bytes)) AtomicWrite(file, Protect(bytes, "avatar/" + Path.GetFileName(file)));
            }
        }
        foreach (string log in new[] { "diagnostics.log", "diagnostics.log.old" })
        {
            string file = Path.Combine(root, log);
            if (!File.Exists(file)) continue;
            var bytes = File.ReadAllBytes(file);
            if (!IsSealed(bytes)) AtomicWrite(file, Protect(bytes, "diagnostics"));
        }
    }

    public void Log(string line)
    {
        lock (_files)
        {
            string file = Path.Combine(root, "diagnostics.log");
            byte[] current = File.Exists(file) ? Unprotect(File.ReadAllBytes(file), "diagnostics") : [];
            if (current.Length > 1_048_576) { File.Move(file, file + ".old", true); current = []; }
            AtomicWrite(file, Protect([.. current, .. Encoding.UTF8.GetBytes(line)], "diagnostics"));
        }
    }

    private static bool IsPlainSqlite(string file)
    {
        Span<byte> header = stackalloc byte[16];
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return stream.ReadAtLeast(header, header.Length, false) == 0 || header.SequenceEqual("SQLite format 3\0"u8);
    }

    private static void ConvertDatabase(string database, string password)
    {
        SqliteConnection.ClearAllPools();
        string copy = database + ".protecting";
        try
        {
            foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" }) File.Delete(copy + suffix);
            using (var original = Connection(database))
            {
                original.Open();
                using var checkpoint = original.CreateCommand();
                checkpoint.CommandText = "PRAGMA journal_mode=DELETE";
                if (!Equals(checkpoint.ExecuteScalar(), "delete")) throw new UserError("Close other HereSprint windows before enabling encryption.");
            }
            File.Copy(database, copy);
            using (var staged = Connection(copy))
            {
                staged.Open();
                using var rekey = staged.CreateCommand();
                // The passphrase is the internally generated hex encoding of a random key.
                rekey.CommandText = "PRAGMA rekey='" + password + "'";
                rekey.ExecuteNonQuery();
            }
            if (IsPlainSqlite(copy)) throw new UserError("Database encryption could not be verified.");
            using (var verify = Connection(copy, password))
            {
                verify.Open();
                using var check = verify.CreateCommand();
                check.CommandText = "PRAGMA integrity_check";
                if (!Equals(check.ExecuteScalar(), "ok")) throw new UserError("The encrypted database did not pass its integrity check.");
            }
            File.Move(copy, database, overwrite: true);
        }
        finally
        {
            foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" }) File.Delete(copy + suffix);
        }
    }

    private static SqliteConnection Connection(string path, string? password = null) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Password = password ?? "", Pooling = false }.ToString());
}
