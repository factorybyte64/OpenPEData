namespace OpenPEData.Tests.Online;

static class H
{
    public static string Hex(byte[]? b) => b is null ? "<null>" : Convert.ToHexString(b);

    public static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    public static void Bytes(Check c, byte[] expected, byte[]? actual, string what) => c.Eq(Hex(expected), Hex(actual), what);

    public static void Contains(Check c, string text, string part) => c.True(text.Contains(part, StringComparison.Ordinal), "contains " + part);

    public static void Throws<T>(Check c, Action a, string what) where T : Exception
    {
        try
        {
            a();
            c.Fail($"{what}: {typeof(T).Name} expected, nothing thrown");
        }
        catch (T)
        {
            c.True(true, what);
        }
        catch (Exception e)
        {
            c.Fail($"{what}: {typeof(T).Name} expected, got {e.GetType().Name}: {e.Message}");
        }
    }

    public static bool Fails<T>(Action a) where T : Exception
    {
        try
        {
            a();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    public static int IndexOf(byte[] hay, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= hay.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle))
                return i;
        return -1;
    }
}
