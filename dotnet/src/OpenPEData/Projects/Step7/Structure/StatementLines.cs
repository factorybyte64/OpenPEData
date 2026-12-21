using OpenPEData.Blocks.Mc7;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Turns the statements of a network into the lines the editor shows: block calls with their parameters, the
/// opening of a data block and the access that follows as one statement (L DB1.DBW 0), with the comments of the lines.</summary>
internal static class StatementLines
{
    /// <param name="named">The statements of the network with the names of the variables.</param>
    /// <param name="plain">The same statements with addresses only.</param>
    public static IReadOnlyList<Mc7Statement> Build(IReadOnlyList<Mc7Statement> named, IReadOnlyList<Mc7Statement> plain,
        IReadOnlyList<LineComment> comments, CallContext context)
    {
        (named, plain) = ParameterAccess.Fold(named, plain, context);
        var statements = BlockCalls.Fold(named, plain, context);
        // a block call that could not be read: its lines are not known
        if (statements.Any(s => s.Operation == "BLD"))
            comments = [];
        var lines = new List<Mc7Statement>(statements.Count);
        var next = 0;
        void CommentLines(int line)
        {
            for (; next < comments.Count && comments[next].Line <= line; next++)
                if (!comments[next].BehindStatement && !comments[next].OpensBlockAlone)
                    lines.Add(new Mc7Statement { Offset = lines.Count > 0 ? lines[^1].Offset + lines[^1].Length : 0, Comment = comments[next].Text });
        }

        CommentLines(0);
        var number = 0;
        for (var i = 0; i < statements.Count; i++)
        {
            var s = statements[i];
            number++;
            var comment = "";
            var alone = false;
            for (var k = next; k < comments.Count && comments[k].Line <= number; k++)
            {
                if (comments[k].Line != number)
                    continue;
                alone |= comments[k].OpensBlockAlone;
                if (comments[k].BehindStatement && comments[k].Text.Length > 0)
                    comment = comments[k].Text;
            }
            if (!alone && i + 1 < statements.Count && Access(s, statements[i + 1]) is { } operand)
            {
                var access = statements[++i];
                s = new Mc7Statement
                {
                    Offset = s.Offset,
                    Length = s.Length + access.Length,
                    Label = s.Label,
                    Operation = access.Operation,
                    Operand = operand,
                    Comment = comment,
                };
            }
            else if (comment.Length > 0)
                s = new Mc7Statement
                {
                    Offset = s.Offset,
                    Length = s.Length,
                    Label = s.Label,
                    Operation = s.Operation,
                    Operand = s.Operand,
                    Parameters = s.Parameters,
                    IsKnown = s.IsKnown,
                    JumpTarget = s.JumpTarget,
                    Comment = comment,
                };
            lines.Add(s);
            CommentLines(number);
        }
        CommentLines(int.MaxValue);
        return lines;
    }

    /// <summary>DB1.DBW 0 when the first statement opens a data block and the second accesses its data directly.</summary>
    private static string? Access(Mc7Statement open, Mc7Statement access)
    {
        if (open.Operation != "OPN" || !open.Operand.StartsWith("DB ", StringComparison.Ordinal) || access.Label.Length > 0)
            return null;
        var operand = access.Operand;
        if (operand.Length < 5 || !operand.StartsWith("DB", StringComparison.Ordinal) || operand[2] is not ('X' or 'B' or 'W' or 'D')
            || operand[3] != ' ' || !char.IsAsciiDigit(operand[4]))
            return null;
        return "DB" + open.Operand[3..] + "." + operand;
    }
}
