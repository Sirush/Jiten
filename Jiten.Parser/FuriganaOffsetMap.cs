namespace Jiten.Parser;

/// <summary>Maps offsets in the clean text back onto the annotated text it was extracted from. Hints must be those of the extraction, sorted by offset.</summary>
public sealed class FuriganaOffsetMap
{
    private const int OpeningLength = 1;
    private const int ClosingLength = 2;

    private readonly FuriganaHint[] _hints;
    private readonly int[] _markupBeforeHint;

    public FuriganaOffsetMap(FuriganaHint[] hints)
    {
        _hints = hints;
        _markupBeforeHint = new int[hints.Length + 1];
        for (int i = 0; i < hints.Length; i++)
            _markupBeforeHint[i + 1] = _markupBeforeHint[i] + OpeningLength + hints[i].Reading.Length + ClosingLength;
    }

    public int ToAnnotated(int cleanOffset)
    {
        int startedHints = 0, afterLast = _hints.Length;
        while (startedHints < afterLast)
        {
            int mid = (startedHints + afterLast) >>> 1;
            if (_hints[mid].Offset <= cleanOffset) startedHints = mid + 1;
            else afterLast = mid;
        }

        if (startedHints == 0) return cleanOffset;

        var last = _hints[startedHints - 1];
        bool insideBase = cleanOffset < last.Offset + last.Length;
        return cleanOffset + (insideBase ? _markupBeforeHint[startedHints - 1] + OpeningLength : _markupBeforeHint[startedHints]);
    }

    /// <summary>The span runs from its first character to its last, so it holds the markup between them and none around them.</summary>
    public (int Start, int End) ToAnnotated(int cleanStart, int cleanEnd) =>
        cleanEnd > cleanStart
            ? (ToAnnotated(cleanStart), ToAnnotated(cleanEnd - 1) + 1)
            : (ToAnnotated(cleanStart), ToAnnotated(cleanStart));
}
