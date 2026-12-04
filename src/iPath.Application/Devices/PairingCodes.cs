using System.Security.Cryptography;
using System.Text;

namespace iPath.Application.Devices;

public sealed record IssuedPairingCode(string Code, DateTimeOffset ExpiresOn);

// The pending pairing codes, in memory (one process, ADR 0001): 8 symbols from 32, single use, five minutes, bound to the account that
// created it. Only the SHA-256 of a code is held, one live code per account (a new one replaces the old), so the store is as small as
// the number of people pairing right now. A wrong, a used and an expired code are all "not there": one answer, one cost. A restart
// loses the pending codes; the person creates a new one.
public sealed class PairingCodes(TimeProvider time)
{
    public const int Length = 8;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    // No I, O, 0 or 1: they are read wrongly from a screen.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly Dictionary<string, (Guid AccountId, DateTimeOffset ExpiresOn)> _byHash = [];
    private readonly Dictionary<Guid, string> _byAccount = [];
    private readonly Lock _lock = new();

    public IssuedPairingCode Create(Guid accountId)
    {
        var chars = new char[Length];
        for (var i = 0; i < Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        var code = new string(chars);
        var now = time.GetUtcNow();
        var expires = now + Lifetime;
        lock (_lock)
        {
            foreach (var stale in _byHash.Where(e => e.Value.ExpiresOn <= now).Select(e => e.Key).ToList())
            {
                _byAccount.Remove(_byHash[stale].AccountId);
                _byHash.Remove(stale);
            }

            if (_byAccount.Remove(accountId, out var previous))
            {
                _byHash.Remove(previous);
            }

            var hash = Hash(code);
            _byHash[hash] = (accountId, expires);
            _byAccount[accountId] = hash;
        }

        return new IssuedPairingCode(code, expires);
    }

    // Looks without using the code up; the pairing endpoint needs the account to take its turn first.
    public Guid? Peek(string? code)
    {
        if (!TryHash(code, out var hash))
        {
            return null;
        }

        lock (_lock)
        {
            return _byHash.TryGetValue(hash, out var entry) && entry.ExpiresOn > time.GetUtcNow() ? entry.AccountId : null;
        }
    }

    // Uses the code up: the one caller that gets the account id is the only one that ever will.
    public Guid? Take(string? code)
    {
        if (!TryHash(code, out var hash))
        {
            return null;
        }

        lock (_lock)
        {
            if (!_byHash.Remove(hash, out var entry))
            {
                return null;
            }

            _byAccount.Remove(entry.AccountId);
            return entry.ExpiresOn > time.GetUtcNow() ? entry.AccountId : null;
        }
    }

    public int Pending
    {
        get
        {
            lock (_lock)
            {
                return _byHash.Count;
            }
        }
    }

    // Spaces and hyphens (the code is shown in groups) and case do not matter; anything else that is not a symbol does.
    private static bool TryHash(string? code, out string hash)
    {
        hash = string.Empty;
        if (code is null || code.Length > 32)
        {
            return false;
        }

        var normalized = code.Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (normalized.Length != Length || normalized.Any(c => !Alphabet.Contains(c, StringComparison.Ordinal)))
        {
            return false;
        }

        hash = Hash(normalized);
        return true;
    }

    private static string Hash(string code) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(code)));
}

// The shared shape of the bearer tokens (devices "ipd_", API tokens "ipt_"): a fixed prefix, 256 random bits in base64url, the
// SHA-256 of the whole string stored. A token that long needs no slow hash; SHA-256 makes the stored value useless to a reader of the table.
public static class BearerTokens
{
    public const int MaxLength = 128;
    public const string Scheme = "Bearer ";

    public static (string Token, string Hash) Generate(string prefix)
    {
        var token = prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (token, Hash(token));
    }

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // The value after "Bearer ", only when it has the shape of a token with this prefix (so the database is never asked about arbitrary input).
    public static string? FromAuthorizationHeader(string? header, string prefix)
    {
        if (ValueOf(header) is not { } token)
        {
            return null;
        }

        return token.Length is > 0 and <= MaxLength && token.StartsWith(prefix, StringComparison.Ordinal) ? token : null;
    }

    public static bool HasBearerScheme(string? header) => header?.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) == true;

    // The trimmed value after "Bearer ", whatever it looks like; null when the header is not a bearer header.
    public static string? ValueOf(string? header) =>
        HasBearerScheme(header) ? header![Scheme.Length..].Trim() : null;
}

public static class DeviceTokens
{
    public const string Prefix = "ipd_";
    public const int MaxLength = BearerTokens.MaxLength;

    public static (string Token, string Hash) Generate() => BearerTokens.Generate(Prefix);

    public static string Hash(string token) => BearerTokens.Hash(token);

    public static string? FromAuthorizationHeader(string? header) => BearerTokens.FromAuthorizationHeader(header, Prefix);

    public static bool HasBearerScheme(string? header) => BearerTokens.HasBearerScheme(header);
}
