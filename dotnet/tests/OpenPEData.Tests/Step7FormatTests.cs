using OpenPEData.Projects.Step7.Dbf;
using OpenPEData.Projects.Step7.Structure;

namespace OpenPEData.Tests;

/// <summary>Table and memo files of a STEP 7 V5 project (samples\step7\basic300, written by STEP 7 V5.7).</summary>
public static class Step7FormatTests
{
    static string Sample(params string[] parts) =>
        Path.Combine([Program.Root, "samples", "step7", "basic300", .. parts]);

    [Test]
    public static void TableWithMemoFile()
    {
        var c = new Check("STEP 7 table with memo file");
        var t = DbfTable.Read(Sample("ombstx", "offline", "00000001", "SUBBLK.DBF"));
        c.Eq((byte)0x8B, t.Version, "version byte");
        c.Eq(25, t.Fields.Count, "columns");
        c.Eq("OBJECTID", t.Fields[0].Name, "first column");
        c.Eq('M', t.Fields[^1].Type, "last column is a memo");
        c.Eq(31, t.Records.Count, "records");
        c.True(t.Records.All(r => !r.Deleted), "no deleted record");

        // every memo is as long as the length column next to it says
        var memos = 0;
        foreach (var r in t.Records)
            foreach (var (memo, length) in new[] { ("MC5CODE", "MC5LEN"), ("SSBPART", "SSBLEN"), ("ADDINFO", "ADDLEN") })
            {
                var data = r.Memo(memo);
                if (data is null)
                    continue;
                memos++;
                c.Eq(r.Int(length), data.Length, $"record {r.Index} {memo}");
            }
        c.True(memos >= 60, $"{memos} memos read");

        var ob1 = t.Records.Single(r => r.Text("SUBBLKTYP") == "00008");
        c.Eq("00001", ob1.Text("BLKNUMBER"), "number of the organization block");
        c.Eq(132, ob1.Int("MC5LEN"), "code length of the organization block");
        c.Eq(6, ob1.Bytes("TIMESTAMP1").Length, "time stamp bytes");
        c.Done();
    }

    [Test]
    public static void TableWithoutMemoFile()
    {
        var c = new Check("STEP 7 table without memo file");
        var t = DbfTable.Read(Sample("ombstx", "offline", "BSTCNTOF.DBF"));
        c.Eq((byte)0x03, t.Version, "version byte");
        c.Eq(1, t.Records.Count, "records");
        var r = t.Records[0];
        c.Eq(1L, r.Number("ID"), "id");
        c.Eq(null, r.Memo("ID"), "no memo without memo file");
        c.True(t.HasField("ANZFC") && !t.HasField("NOSUCH"), "column lookup");

        var sources = DbfTable.Read(Sample("s7asrcom", "00000001", "S7CONTAI.DBF"));
        var names = sources.Records.Where(x => !x.Deleted).Select(x => x.Text("NAME")).Order(StringComparer.Ordinal).ToArray();
        c.Eq("basic_en,graphic_en", string.Join(",", names), "sources that are not deleted");
        c.True(sources.Records.Any(x => x.Deleted), "the deleted source is still in the file");
        c.Done();
    }

    [Test]
    public static void BrokenTableFiles()
    {
        var c = new Check("STEP 7 broken table files");
        var dir = Path.Combine(Path.GetTempPath(), "openpedata-step7-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var good = File.ReadAllBytes(Sample("ombstx", "offline", "00000001", "SUBBLK.DBF"));

            var empty = Path.Combine(dir, "EMPTY.DBF");
            File.WriteAllBytes(empty, []);
            c.True(Throws(() => DbfTable.Read(empty)), "empty file is rejected");

            var noHeader = Path.Combine(dir, "NOHEADER.DBF");
            File.WriteAllBytes(noHeader, new byte[64]);
            c.True(Throws(() => DbfTable.Read(noHeader)), "file without header is rejected");

            // cut in the middle of a record: the complete records are still read; without the memo file memos are null
            var cut = Path.Combine(dir, "CUT.DBF");
            File.WriteAllBytes(cut, good[..(833 + 192 * 3 + 50)]);
            var t = DbfTable.Read(cut);
            c.Eq(3, t.Records.Count, "records of the cut file");
            c.Eq(null, t.Records[0].Memo("MC5CODE"), "memo without memo file");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
        c.Done();
    }

    [Test]
    public static void LinksOfTheProgram()
    {
        var c = new Check("STEP 7 link file");
        var program = DbfTable.Read(Sample("hrs", "S7RESOFF.DBF")).Records.Single();
        c.Eq("S7 Program(1)", program.Text("NAME"), "program name");
        var links = LinkFile.Read(Sample("hrs", "linkhrs.lnk")).At(program.Number("RSRVD4_L") ?? 0);
        c.Eq(5, links.Count, "relations of the program");
        c.Eq(1, links.Single(l => l.TargetType == ObjectType.BlockFolder).TargetId, "block folder");
        c.Eq(1, links.Single(l => l.TargetType == ObjectType.SourceFolder).TargetId, "source folder");
        var symbols = links.Single(l => l.TargetType == ObjectType.SymbolTable).TargetId;
        c.True(Directory.Exists(Sample("YDBs", symbols.ToString())), "folder of the symbol table");
        c.Eq(0, LinkFile.Read(Sample("hrs", "linkhrs.lnk")).At(4096).Count, "no block at this offset");
        c.True(Throws(() => LinkFile.Read(Sample("hrs", "S7RESOFF.DBF"))), "a table is no link file");
        c.Done();
    }

    static bool Throws(Action a)
    {
        try
        {
            a();
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }
}
