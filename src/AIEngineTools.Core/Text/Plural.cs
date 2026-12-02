using System.Globalization;

namespace AIEngineTools.Core.Text;

public static class Plural
{
    // "1 file", "3 files", "2 fixes". Only the last word changes, so "pending item" becomes "pending items".
    public static string Count(long count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? noun : Of(noun));

    public static string Of(string noun) =>
        noun.EndsWith('s') || noun.EndsWith('x') || noun.EndsWith("ch", StringComparison.Ordinal) || noun.EndsWith("sh", StringComparison.Ordinal)
            ? noun + "es"
            : noun + "s";
}
