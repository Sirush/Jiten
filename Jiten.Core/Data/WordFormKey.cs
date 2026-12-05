namespace Jiten.Core.Data;

/// <summary>Packs a word form into one long: WordId in the high bits, ReadingIndex in the low byte.</summary>
public static class WordFormKey
{
    public static long Encode(int wordId, byte readingIndex) => ((long)wordId << 8) | readingIndex;

    public static (int WordId, byte ReadingIndex) Decode(long key) => ((int)(key >> 8), (byte)(key & 0xFF));
}
