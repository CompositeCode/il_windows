namespace InterlinedList.FakeServer;

/// <summary>Prefixed, ULID-shaped ids (`m_01J…`) so client-side patterns still match.</summary>
public static class FakeIds
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static long _counter;

    public static string New(string prefix)
    {
        var n = Interlocked.Increment(ref _counter);
        var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Span<char> chars = stackalloc char[26];
        // 10 chars of time, 16 chars of counter + randomness; first char 0–7.
        for (var i = 9; i >= 0; i--) { chars[i] = Alphabet[(int)(time % 32)]; time /= 32; }
        chars[0] = '0';
        var rand = Random.Shared.NextInt64() ^ (n << 20);
        for (var i = 25; i >= 10; i--) { chars[i] = Alphabet[(int)(Math.Abs(rand) % 32)]; rand /= 32; if (rand == 0) rand = n * 7919 + i; }
        return prefix + new string(chars);
    }
}
