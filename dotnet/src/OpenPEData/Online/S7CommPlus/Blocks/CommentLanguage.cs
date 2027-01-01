using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>Reduces the multilingual comments of a CPU (<c>&lt;Comment&gt;&lt;DictEntry Language="de-DE"&gt;…</c>) to one language.</summary>
internal static class CommentLanguage
{
    /// <summary>Only the text in the language is left of every comment; where it has none, the English, else the first one.
    /// Without a language the texts stay as they are.</summary>
    public static string? Only(string? xml, string? language) => xml is null || language is null ? xml : Comment.Replace(xml, comment =>
    {
        var texts = Entry.Matches(comment.Groups[2].Value).Where(e => e.Groups[2].Length > 0).ToList();
        var text = texts.Find(e => e.Groups[1].Value == language) ?? texts.Find(e => e.Groups[1].Value == "en-US") ?? texts.FirstOrDefault();
        return comment.Groups[1].Value + text?.Value + "</Comment>";
    });

    /// <summary>The text of a multilingual attribute, with the same order of languages; null when there is none.</summary>
    public static string? Pick(IReadOnlyDictionary<string, string> texts, string language) =>
        texts.GetValueOrDefault(language) ?? texts.GetValueOrDefault("en-US") ?? texts.Values.FirstOrDefault();

    private static readonly Regex Comment = new("(<Comment\\b[^>]*(?<!/)>)(.*?)</Comment>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex Entry = new("<DictEntry\\b[^>]*Language=\"([^\"]*)\"[^>]*(?<!/)>(.*?)</DictEntry>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
}
