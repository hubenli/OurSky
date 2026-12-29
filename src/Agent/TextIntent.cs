using System.Text.RegularExpressions;

namespace OurSky.Agent;

/// <summary>
/// 意图判定的公共文本工具：按子句拆分、识别否定子句、判断是否存在肯定动作子句。
/// 避免"不要打开记事本，打开计算器"这类复合句被整句否定判成只读。
/// </summary>
internal static partial class TextIntent
{
    [GeneratedRegex(@"[，,;；。!！?？\n\r]+|\s*(?:然后|接着|并且|另外|顺便|之后|完成后)\s*")]
    private static partial Regex ClauseSeparator();

    public static string[] SplitClauses(string text)
        => ClauseSeparator().Split(text).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToArray();

    /// <summary>子句是否带有否定（"不要/别/不用/先别/无需/不需要/别把"）。</summary>
    public static bool IsNegatedClause(string clause)
        => new[] { "不要", "别", "不用", "先别", "无需", "不需要", "别把", "不要把" }
            .Any(w => clause.Contains(w, StringComparison.Ordinal));

    /// <summary>整句是否存在肯定（未否定）的指定词。</summary>
    public static bool HasAffirmative(string text, params string[] words)
    {
        foreach (var clause in SplitClauses(text))
        {
            if (IsNegatedClause(clause)) continue;
            if (words.Any(w => clause.Contains(w, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    /// <summary>整句是否存在肯定（未否定）的动作词。</summary>
    public static bool HasAffirmative(string text, IEnumerable<string> words) => HasAffirmative(text, words.ToArray());
}
