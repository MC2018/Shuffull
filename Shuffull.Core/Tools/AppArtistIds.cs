using System.Text;

namespace Shuffull.Core.Tools;

/// <summary>
/// The artist id the app gives an artist. The API sends artist names only, so the app derives its own ids from them
/// (<c>deterministicId("artist", name)</c> in ShuffullApp's <c>app/tools/pure.ts</c>), and a saved Genre Jam's artist
/// filters hold those ids, not the server's. Running a jam on the server (Shuffull#157) means mapping them back.
///
/// <para>The hash is FNV-1a 64 over the UTF-16 code units of <c>"artist " + name</c>, written in base 36, exactly as
/// the app computes it. Two server artists with one name share one app id, as they do in the app.</para>
/// </summary>
public static class AppArtistIds
{
    private const ulong OffsetBasis = 0xcbf29ce484222325UL;
    private const ulong Prime = 0x100000001b3UL;
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

    public static string For(string artistName)
    {
        var hash = OffsetBasis;
        foreach (var codeUnit in "artist " + artistName)
        {
            hash ^= codeUnit;
            hash = unchecked(hash * Prime);
        }

        return ToBase36(hash);
    }

    private static string ToBase36(ulong value)
    {
        if (value == 0)
        {
            return "0";
        }

        var digits = new StringBuilder();
        while (value > 0)
        {
            digits.Insert(0, Digits[(int)(value % 36)]);
            value /= 36;
        }

        return digits.ToString();
    }
}
