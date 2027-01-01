using OpenPEData.Online.S7CommPlus.Blocks;

namespace OpenPEData.Tests.Online;

/// <summary>Tag tables and tag comments from the texts a CPU holds.</summary>
public static class TagTableTests
{
    [Test]
    public static void OnlineTagTables()
    {
        var c = new Check("online tag tables");
        var tables = TagTableReader.Tables("""
            <?xml version="1.0" encoding="utf-8"?><PlcContentInfo><Entity Id="Target" Rid="0"><TagTables><TagTables><Container Unit="">
              <TagTable Name="Valves" Default="False"><Area Val="2"><T N="V1" LID="9" /></Area></TagTable>
              <TagTable Name="Drives" Default="False"><LastModified Area="1" /><Area Val="1"><T N="D1" LID="9" /></Area><Area Val="3"><T N="D2" LID="10" /><T N="bad" LID="x" /></Area></TagTable>
              <TagTable Name="Tags" Default="True"><Area Val="3"><T N="A" LID="11" /></Area><Area Val="9"><T N="B" LID="12" /></Area></TagTable>
              <TagTable Name="Empty" Default="False" />
            </Container></TagTables></TagTables><GroupStructureV2><Unit Name=""><ProgramBlocks /><PlcTagTables /></Unit></GroupStructureV2></Entity></PlcContentInfo>
            """);
        c.Eq("Tags*:M11|Drives:I9,M10|Empty:|Valves:Q9", string.Join("|", tables.Select(t => t.Name + (t.IsDefault ? "*" : "") + ":" + string.Join(",", t.Tags.Order(StringComparer.Ordinal)))), "tables");
        c.True(tables.All(t => t.Groups.Count == 0), "no groups");
        c.Eq(0, TagTableReader.Tables("").Count, "no content information");
        c.Eq(0, TagTableReader.Tables("<PlcContentInfo><Entity").Count, "incomplete content information");

        var comments = TagTableReader.Comments("""
            <CommentDictionary><TagLineComments><Comment RefID="15"><DictEntry Language="fr-FR">un</DictEntry></Comment>
            <Comment RefID="16"><DictEntry Language="fr-FR">deux</DictEntry><DictEntry Language="en-US">two</DictEntry></Comment>
            <Comment RefID="17"><DictEntry Language="en-US"></DictEntry></Comment></TagLineComments></CommentDictionary>
            """);
        c.Eq("15", string.Join(",", comments.Where(x => x.Value == "un").Select(x => x.Key)), "the only language");
        c.True(comments.ContainsKey(16) && !comments.ContainsKey(17), "empty comments are left out");
        c.Done();
    }

    [Test]
    public static void OnlineTextLanguage()
    {
        var c = new Check("language of the texts");
        const string titles = "<Comment RefID=\"1\"><DictEntry Language=\"de-DE\">eins</DictEntry><DictEntry Language=\"en-US\">one</DictEntry></Comment>"
            + "<Comment RefID=\"2\"/><Comment RefID=\"3\"><DictEntry Language=\"de-DE\">drei</DictEntry><DictEntry Language=\"en-US\"></DictEntry></Comment>"
            + "<Comment RefID=\"4\"><DictEntry Language=\"en-US\"/></Comment>";
        c.Eq(titles, CommentLanguage.Only(titles, null), "no language: unchanged");
        string Titles(string language) => string.Join("|", SclRenderer.ParseNetworkTitles(CommentLanguage.Only(titles, language)).Select(t => t.Key + t.Value));
        c.Eq("1eins|3drei", Titles("de-DE"), "German");
        c.Eq("1one|3drei", Titles("en-US"), "English, else the language there is");
        c.Eq("1one|3drei", Titles("fr-FR"), "a language without texts");
        c.Eq("zwei", TagTableReader.Comments("<R><Comment RefID=\"2\"><DictEntry Language=\"en-US\">two</DictEntry><DictEntry Language=\"de-DE\">zwei</DictEntry></Comment></R>", "de-DE")[2], "comment of a tag");

        var block = new OpenPEData.Online.S7CommPlus.BlockInfo("FB", 1, "B", 1, 1, "a | b") { Comments = new Dictionary<string, string> { ["en-US"] = "a", ["de-DE"] = "b" } };
        string? Comment(string? language) => OpenPEData.Online.S7CommPlus.S7CommPlusConnection.ToPublic(block, language).Comment;
        c.Eq("a | b/b/a", $"{Comment(null)}/{Comment("de-DE")}/{Comment("fr-FR")}", "comment of a block");
        c.Done();
    }
}
