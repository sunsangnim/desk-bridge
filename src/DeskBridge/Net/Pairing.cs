using System.Security.Cryptography;
using System.Text;

namespace DeskBridge.Net;

public sealed class PairingException(string message) : Exception(message);

public static class Pairing
{
    public const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public const string PcRole = "pc", LaptopRole = "laptop";

    /// <summary>Proves knowledge of the code for exactly these two certificates, so a relay in the middle cannot reuse it.</summary>
    public static byte[] Proof(string code, string role, string clientFingerprint, string hostFingerprint) =>
        HMACSHA256.HashData(Encoding.ASCII.GetBytes(Normalize(code)),
            Encoding.ASCII.GetBytes($"desk-bridge-v1|{role}|{clientFingerprint}|{hostFingerprint}"));

    public static string Normalize(string code) =>
        new(code.ToUpperInvariant().Where(c => Alphabet.Contains(c)).ToArray());
}

/// <summary>One offer to pair, shown on the laptop. 80 random bits, valid for 5 minutes, 5 attempts and one use.</summary>
public sealed class PairingSession
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    readonly object _lock = new();
    readonly TimeProvider _time;
    readonly DateTimeOffset _expires;
    int _attemptsLeft = 5;

    public string Code { get; }

    public PairingSession(TimeProvider time)
    {
        _time = time;
        _expires = time.GetUtcNow() + Lifetime;
        string raw = new(RandomNumberGenerator.GetItems<char>(Pairing.Alphabet, 16));
        Code = string.Join('-', raw.Chunk(4).Select(c => new string(c)));
    }

    public bool TryVerify(byte[] proof, string clientFingerprint, string hostFingerprint)
    {
        lock (_lock)
        {
            if (_attemptsLeft <= 0 || _time.GetUtcNow() >= _expires) return false;
            _attemptsLeft--;
            var expected = Pairing.Proof(Code, Pairing.PcRole, clientFingerprint, hostFingerprint);
            if (!CryptographicOperations.FixedTimeEquals(expected, proof)) return false;
            _attemptsLeft = 0;
            return true;
        }
    }
}
