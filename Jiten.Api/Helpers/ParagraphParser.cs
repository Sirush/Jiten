using System.Text.RegularExpressions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

/// <summary>
/// Parses many short texts in one parser call and hands back the words of each. Sudachi context does not
/// leak across the stop token, and one call beats hundreds for subtitle-sized lines.
/// </summary>
public static partial class ParagraphParser
{
    private const string StopToken = "\n|\n";

    [GeneratedRegex(FuriganaHintExtractor.AnnotationPattern + "| ")]
    private static partial Regex AnnotationOrSpace();

    /// <summary>Texts may carry furigana annotations ({base'reading}); each word's OriginalText is a span of its text with the annotations stripped.</summary>
    public static async Task<List<List<DeckWord>>> ParseAsync(IDbContextFactory<JitenDbContext> contextFactory, string[] texts)
    {
        var parsedParagraphs = new List<List<DeckWord>>();
        if (texts.Length == 0)
            return parsedParagraphs;

        var cleanTexts = texts.Select(FuriganaHintExtractor.Strip).ToArray();
        var combinedText = string.Join(StopToken, cleanTexts);

        // Spaces become stop tokens for the parser only; the clean text keeps its positions for the mapping below
        var parsedText = AnnotationOrSpace().Replace(string.Join(StopToken, texts), match => match.Value == " " ? StopToken : match.Value);
        var allParsedWords = await Parser.Parser.ParseText(contextFactory, parsedText, preserveStopToken: true);

        var paragraphOffsets = new int[texts.Length];
        var currentOffset = 0;
        for (var i = 0; i < texts.Length; i++)
        {
            paragraphOffsets[i] = currentOffset;
            currentOffset += cleanTexts[i].Length + StopToken.Length;
        }

        var wordIndex = 0;
        var positionInCombined = 0;
        var positionCache = new Dictionary<int, int>();
        for (var i = 0; i < texts.Length; i++)
        {
            var paragraphWords = new List<DeckWord>();
            var paragraphEnd = paragraphOffsets[i] + cleanTexts[i].Length;

            while (wordIndex < allParsedWords.Count)
            {
                var word = allParsedWords[wordIndex];

                var searchFrom = Math.Max(positionInCombined, paragraphOffsets[i]);

                int wordPosition;
                if (positionCache.Remove(wordIndex, out var cached) && cached >= searchFrom)
                {
                    wordPosition = cached;
                }
                else
                {
                    (wordPosition, _) = TokenPositionHelper.FindTokenInSource(combinedText, word.OriginalText, searchFrom);
                }

                if (wordPosition < 0)
                {
                    wordIndex++;
                    continue;
                }

                var (_, wordSourceLength) = TokenPositionHelper.FindTokenInSource(combinedText, word.OriginalText, wordPosition);

                // A match far ahead is suspect when one of the next few words sits closer
                if (wordPosition - searchFrom > 10)
                {
                    var foundCloserWord = false;
                    for (var lookAhead = 1; lookAhead <= 5 && wordIndex + lookAhead < allParsedWords.Count; lookAhead++)
                    {
                        var futureIdx = wordIndex + lookAhead;
                        int futurePos;
                        if (positionCache.TryGetValue(futureIdx, out var cachedFuture) && cachedFuture >= searchFrom)
                        {
                            futurePos = cachedFuture;
                        }
                        else
                        {
                            var futureWord = allParsedWords[futureIdx];
                            (futurePos, _) = TokenPositionHelper.FindTokenInSource(combinedText, futureWord.OriginalText, searchFrom);
                            if (futurePos >= 0)
                                positionCache[futureIdx] = futurePos;
                        }

                        if (futurePos >= 0 && futurePos < wordPosition)
                        {
                            foundCloserWord = true;
                            break;
                        }
                    }

                    if (foundCloserWord)
                    {
                        wordIndex++;
                        continue;
                    }
                }

                if (wordPosition >= paragraphEnd)
                    break;

                if (wordPosition >= paragraphOffsets[i])
                {
                    if (wordSourceLength != word.OriginalText.Length)
                        word.OriginalText = combinedText.Substring(wordPosition, wordSourceLength);
                    paragraphWords.Add(word);
                    positionInCombined = wordPosition + wordSourceLength;
                }

                wordIndex++;
            }

            parsedParagraphs.Add(paragraphWords);
        }

        return parsedParagraphs;
    }
}
