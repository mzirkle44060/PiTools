using System.Net;
using System.Net.Sockets;

namespace DotnetLinuxWeb.Accounts;

/// <summary>
/// Stops password guessing. Counts wrong passwords for each address and for each account name, and after a few makes
/// that address or name wait, twice as long each time.
/// </summary>
/// <remarks>
/// Counting names as well catches guessing from many addresses at once. Names that don't exist are treated the same, so
/// a wait doesn't reveal which ones do. Only this app is affected: a blocked account can still use SSH.
/// </remarks>
public sealed class LoginGuard(TimeProvider time)
{
    private const int AddressFailures = 5;
    private const int AccountFailures = 10;
    private const int MaxEntries = 10_000;

    private static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(2);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = [];

    private sealed class Entry
    {
        public int Failures;
        public DateTimeOffset LastAttempt;
        public DateTimeOffset BlockedUntil;
    }

    /// <summary>
    /// Call before checking a password. Returns how long to wait first, or null to go ahead. Counts the attempt as
    /// wrong until <see cref="Succeeded"/> is called, so that many attempts at the same moment can't slip through.
    /// </summary>
    public TimeSpan? Begin(IPAddress? address, string account)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var byAddress = Find(AddressKey(address), now);
            var byAccount = Find(AccountKey(account), now);

            var until = byAddress.BlockedUntil > byAccount.BlockedUntil ? byAddress.BlockedUntil : byAccount.BlockedUntil;
            if (until > now)
                return until - now;

            Count(byAddress, AddressFailures, now);
            Count(byAccount, AccountFailures, now);
            return null;
        }
    }

    /// <summary>Call when the password was right.</summary>
    public void Succeeded(IPAddress? address, string account)
    {
        lock (_lock)
        {
            _entries.Remove(AddressKey(address));
            _entries.Remove(AccountKey(account));
        }
    }

    private static void Count(Entry entry, int allowed, DateTimeOffset now)
    {
        entry.Failures++;
        entry.LastAttempt = now;
        if (entry.Failures >= allowed)
        {
            // 1, 2, 4, 8... minutes. The limit on the exponent only prevents overflow.
            var wait = FirstWait * Math.Pow(2, Math.Min(entry.Failures - allowed, 20));
            entry.BlockedUntil = now + (wait < LongestWait ? wait : LongestWait);
        }
    }

    private Entry Find(string key, DateTimeOffset now)
    {
        if (_entries.TryGetValue(key, out var entry) && now - entry.LastAttempt < ForgetAfter)
            return entry;

        // Keeps somebody who tries endless names from filling the memory.
        if (_entries.Count >= MaxEntries)
            foreach (string old in _entries.OrderBy(e => e.Value.LastAttempt).Take(MaxEntries / 10).Select(e => e.Key).ToList())
                _entries.Remove(old);

        return _entries[key] = new Entry { LastAttempt = now };
    }

    private static string AccountKey(string account) => "account " + account;

    private static string AddressKey(IPAddress? address)
    {
        if (address is null)
            return "address unknown";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return "address " + address;

        // One device can use any address in its IPv6 network, so count the network: the first 64 bits.
        byte[] bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return "address " + new IPAddress(bytes);
    }
}
