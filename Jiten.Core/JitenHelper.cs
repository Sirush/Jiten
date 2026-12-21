using System.Diagnostics;
using System.Text;
using System.Threading;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.MetadataEdits;
using Jiten.Core.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Jiten.Core;

public static class JitenHelper
{
    // Cap concurrent PostgreSQL COPY operations to reduce server pressure/timeouts
    private static readonly SemaphoreSlim CopySemaphore = new SemaphoreSlim(6);

    /// <summary>Mirrors CK_DeckTitles_Title_Length; longer provider aliases are dropped rather than failing the whole insert.</summary>
    private const int DeckTitleMaxLength = 200;

    private static string? StripNul(string? value) =>
        value != null && value.Contains('\0') ? value.Replace("\0", "") : value;

    private static string? CleanText(string? value) => StripNul(value)?.Trim() is { Length: > 0 } cleaned ? cleaned : null;

    private static void SanitizeDeckStrings(Deck deck)
    {
        deck.OriginalTitle = CleanText(deck.OriginalTitle) ?? deck.OriginalTitle;
        deck.RomajiTitle = CleanText(deck.RomajiTitle);
        deck.EnglishTitle = CleanText(deck.EnglishTitle);
        deck.Description = CleanText(deck.Description);

        foreach (var title in deck.Titles)
            title.Title = CleanText(title.Title) ?? "";

        deck.Titles = deck.Titles.Where(t => t.Title.Length is > 0 and <= DeckTitleMaxLength)
                          .DistinctBy(t => (t.TitleType, t.Title))
                          .ToList();

        foreach (var link in deck.Links)
            link.Url = StripNul(link.Url) ?? link.Url;

        if (deck.RawText != null)
            deck.RawText.RawText = StripNul(deck.RawText.RawText) ?? deck.RawText.RawText;

        if (deck.ExampleSentences != null)
            foreach (var sentence in deck.ExampleSentences)
                sentence.Text = StripNul(sentence.Text) ?? sentence.Text;

        foreach (var child in deck.Children)
            SanitizeDeckStrings(child);
    }

    /// <summary>Errors are logged, not thrown; returns false when the deck could not be written, in which case DeckId must not be trusted.</summary>
    public static async Task<bool> InsertDeck(IDbContextFactory<JitenDbContext> contextFactory, Deck deck, byte[] cover, bool update = false)
    {
        var totalTimer = Stopwatch.StartNew();
        SanitizeDeckStrings(deck);
        Console.WriteLine($"[{DateTime.UtcNow:O}] Inserting deck {deck.OriginalTitle}...");

        byte[]? optimizedCoverBytes = null;
        try
        {
            if (cover.Length > 0)
                optimizedCoverBytes = CoverImage.Normalize(cover);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{DateTime.UtcNow:O}] Warning: cover processing failed: {ex.Message}. Continuing without optimized cover.");
        }

        // Create a context for the transactional metadata update and to get DeckId
        await using var context = await contextFactory.CreateDbContextAsync();
        // start a transaction only around the initial deck insert/update metadata
        await using var transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var existingDeckQuery = context.Decks.Include(d => d.RawText);

            var existingDeck = deck.DeckId > 0
                ? await existingDeckQuery.FirstOrDefaultAsync(d => d.DeckId == deck.DeckId)
                : await existingDeckQuery.OrderBy(d => d.DeckOrder)
                             .FirstOrDefaultAsync(d => d.OriginalTitle == deck.OriginalTitle && d.MediaType == deck.MediaType);

            if (existingDeck != null)
            {
                deck.DeckId = existingDeck.DeckId;

                if (!update || (update && existingDeck.LastUpdate >= deck.LastUpdate))
                {
                    Console.WriteLine($"[{DateTime.UtcNow:O}] Deck {deck.OriginalTitle} already exists, no update flag or deck not changed, skipping.");
                    await transaction.RollbackAsync();
                    return true;
                }

                Console.WriteLine($"[{DateTime.UtcNow:O}] Deck {deck.OriginalTitle} exists, updating metadata...");

                // Phase 1: Update metadata and delete old data (within transaction)
                var (deckWords, exampleSentences) = UpdateDeckMetadata(context, existingDeck, deck);

                var (childBulkData, clearedChildIds, removedChildIds) =
                    await CollectChildDeckUpdates(context, existingDeck, deck.Children);

                await DeleteDeckData(context, clearedChildIds.Prepend(existingDeck.DeckId).ToArray());
                if (removedChildIds.Count > 0)
                {
                    var removedIds = removedChildIds.ToArray();
                    await context.Database.ExecuteSqlAsync($@"DELETE FROM jiten.""Decks"" WHERE ""DeckId"" = ANY({removedIds})");
                    Console.WriteLine($"Deleted {removedIds.Length} child decks.");
                }

                await context.SaveChangesAsync();
                await transaction.CommitAsync();

                // Phase 2: Bulk insert new data (after transaction commit to avoid lock conflicts)
                var treeData = new List<(int DeckId, List<DeckWord> Words, List<ExampleSentence> Sentences)>(childBulkData.Count + 1)
                {
                    (existingDeck.DeckId, deckWords, exampleSentences)
                };
                treeData.AddRange(childBulkData.Select(c => (c.deckId, c.deckWords, c.exampleSentences)));
                await BulkInsertDeckTree(contextFactory, treeData);

                await SaveSentenceProfiles(contextFactory, existingDeck.DeckId,
                    childBulkData.Select(c => (c.deckId, c.sentenceProfile)).Append((existingDeck.DeckId, deck.SentenceProfile)));

                Console.WriteLine($"[{DateTime.UtcNow:O}] Update completed.");
                return true;
            }
            else
            {
                // New deck: detach deckwords and example sentences so EF doesn't attempt to cascade insert them
                deck.SetParentsAndDeckWordDeck(deck);
                deck.ParentDeckId = null;

                var deckWordsToInsert = deck.DeckWords?.ToList() ?? new List<DeckWord>();
                deck.DeckWords = new List<DeckWord>();

                var exampleSentencesToInsert = deck.ExampleSentences?.ToList() ?? new List<ExampleSentence>();
                if (deck.ExampleSentences != null) deck.ExampleSentences = new List<ExampleSentence>();

                var childrenToInsert = deck.Children?.ToList() ?? new List<Deck>();
                deck.Children = new List<Deck>();

                // Add minimal deck entity
                context.Decks.Add(deck);
                context.Entry(deck).State = EntityState.Added;
                context.Entry(deck).Collection(d => d.Children).IsModified = false;
                context.Entry(deck).Collection(d => d.DeckWords).IsModified = false;
                context.Entry(deck).Collection(d => d.ExampleSentences!).IsModified = false;

                // Hint PostgreSQL to skip fsync for this small transaction; reduces latency for large row inserts
                await context.Database.ExecuteSqlRawAsync(@"SET LOCAL synchronous_commit = OFF");

                // Persist the deck so we have deck.DeckId for foreign keys/paths
                var saveTimer = Stopwatch.StartNew();
                var prevDetect = context.ChangeTracker.AutoDetectChangesEnabled;
                try
                {
                    context.ChangeTracker.AutoDetectChangesEnabled = false;
                    await context.SaveChangesAsync();
                }
                finally
                {
                    context.ChangeTracker.AutoDetectChangesEnabled = prevDetect;
                }

                Console.WriteLine($"[{DateTime.UtcNow:O}] SaveChanges (new deck) took {saveTimer.ElapsedMilliseconds} ms. DeckId={deck.DeckId}");

                // Commit the transactional metadata now so we don't hold it while doing large COPYs
                await transaction.CommitAsync();

                // Upload the cover (network) after committing -- use optimizedCoverBytes
                if (optimizedCoverBytes != null)
                {
                    try
                    {
                        var coverUrl = await BunnyCdnHelper.UploadFile(optimizedCoverBytes, $"{deck.DeckId}/cover.jpg");
                        deck.CoverName = coverUrl;

                        // The pull-zone cache isn't purged when a file is overwritten, so refresh this single URL.
                        await BunnyCdnHelper.PurgeUrl(coverUrl);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[{DateTime.UtcNow:O}] Warning: cover upload failed: {ex.Message}");
                    }
                }

                // Bulk insert the deck words for this deck (using a separate connection)
                var deckWordTask = BulkInsertDeckWords(contextFactory, deckWordsToInsert, deck.DeckId);

                // Bulk insert example sentences
                Task exampleSentencesTask = Task.CompletedTask;
                if (exampleSentencesToInsert.Any())
                    exampleSentencesTask = BulkInsertExampleSentences(contextFactory, exampleSentencesToInsert, deck.DeckId);

                // Insert child decks: we will add rows to the DB (get their IDs) then perform their heavy COPYs in parallel.
                var childBulkTasks = InsertChildDecks(contextFactory, childrenToInsert, deck.DeckId);

                // Wait for all bulk operations (deck words, sentences, children) to finish
                await Task.WhenAll(deckWordTask, exampleSentencesTask, childBulkTasks);

                await SaveSentenceProfiles(contextFactory, deck.DeckId,
                    childrenToInsert.Select(c => (c.DeckId, c.SentenceProfile)).Append((deck.DeckId, deck.SentenceProfile)));

                // Update deck entity to reflect cover url if any
                await using var updateCtx = await contextFactory.CreateDbContextAsync();
                updateCtx.Attach(deck);
                updateCtx.Entry(deck).State = EntityState.Modified;

                // Small retry to survive transient socket drops during final update
                var attempts = 0;
                Exception? lastEx = null;
                while (attempts < 3)
                {
                    try
                    {
                        attempts++;
                        await updateCtx.SaveChangesAsync();
                        lastEx = null;
                        break;
                    }
                    catch (Exception ex)
                    {
                        lastEx = ex;
                        var delayMs = (int)Math.Pow(2, attempts) * 200;
                        Console.WriteLine($"[{DateTime.UtcNow:O}] Warning: final SaveChanges failed (attempt {attempts}): {ex.Message}. Retrying in {delayMs} ms...");
                        await Task.Delay(delayMs);
                    }
                }
                if (lastEx != null) throw lastEx;

                Console.WriteLine($"[{DateTime.UtcNow:O}] Bulk inserts for deck and children completed.");
                Console.WriteLine($"Insert took {totalTimer.ElapsedMilliseconds} ms.");
                return true;
            }
        }
        catch (Exception ex)
        {
            // If we are still in transaction, rollback
            try
            {
                await transaction.RollbackAsync();
            }
            catch
            {
                /* ignore */
            }

            var detail = ex.Message;
            for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                detail += $"\n  -> {inner.GetType().Name}: {inner.Message}";
            Console.WriteLine($"[{DateTime.UtcNow:O}] Error inserting deck: {detail}");
            return false;
        }
    }

    public static async Task BulkInsertDeckWords(IDbContextFactory<JitenDbContext> contextFactory, ICollection<DeckWord>? deckWords, int deckId)
    {
        if (deckWords == null || deckWords.Count == 0) return;

        var deduplicatedWords = DeduplicateDeckWords(deckWords, deckId);
        var timer = Stopwatch.StartNew();

        await CopySemaphore.WaitAsync();
        try
        {
            await using var ctx = await contextFactory.CreateDbContextAsync();
            var conn = await OpenCopyConnectionAsync(ctx);
            await using var tx = await BeginCopyTransactionAsync(conn);
            await CopyDeckWordsAsync(conn, [(deckId, deduplicatedWords)]);
            await tx.CommitAsync();
        }
        finally
        {
            CopySemaphore.Release();
        }

        Console.WriteLine($"[{DateTime.UtcNow:O}] Bulk insert (deck words) took {timer.ElapsedMilliseconds} ms for DeckId {deckId} with {deduplicatedWords.Count} unique words.");
    }

    public static async Task BulkInsertExampleSentences(IDbContextFactory<JitenDbContext> contextFactory, ICollection<ExampleSentence> exampleSentences, int deckId)
    {
        var timer = Stopwatch.StartNew();
        if (!exampleSentences.Any()) return;

        await CopySemaphore.WaitAsync();
        try
        {
            await using var ctx = await contextFactory.CreateDbContextAsync();
            var conn = await OpenCopyConnectionAsync(ctx);
            await using var tx = await BeginCopyTransactionAsync(conn);
            await CopyExampleSentencesAsync(conn, [(deckId, exampleSentences)]);
            await tx.CommitAsync();
        }
        finally
        {
            CopySemaphore.Release();
        }

        Console.WriteLine($"[{DateTime.UtcNow:O}] Bulk insert (example sentences) took {timer.ElapsedMilliseconds} ms for DeckId {deckId} with {exampleSentences.Count} sentences.");
    }

    /// <summary>Writes every deck's words and sentences in one transaction; ids are drawn in list order, so each deck keeps its first-appearance order.</summary>
    public static async Task BulkInsertDeckTree(IDbContextFactory<JitenDbContext> contextFactory,
                                                IReadOnlyList<(int DeckId, List<DeckWord> Words, List<ExampleSentence> Sentences)> decks)
    {
        var words = decks.Where(d => d.Words.Count > 0)
                         .Select(d => (d.DeckId, DeduplicateDeckWords(d.Words, d.DeckId)))
                         .ToList();
        var sentences = decks.Where(d => d.Sentences.Count > 0)
                             .Select(d => (d.DeckId, (ICollection<ExampleSentence>)d.Sentences))
                             .ToList();
        if (words.Count == 0 && sentences.Count == 0) return;

        var timer = Stopwatch.StartNew();

        await CopySemaphore.WaitAsync();
        try
        {
            await using var ctx = await contextFactory.CreateDbContextAsync();
            var conn = await OpenCopyConnectionAsync(ctx);
            await using var tx = await BeginCopyTransactionAsync(conn);
            if (words.Count > 0)
                await CopyDeckWordsAsync(conn, words);
            if (sentences.Count > 0)
                await CopyExampleSentencesAsync(conn, sentences);
            await tx.CommitAsync();
        }
        finally
        {
            CopySemaphore.Release();
        }

        Console.WriteLine($"[{DateTime.UtcNow:O}] Bulk insert took {timer.ElapsedMilliseconds} ms for {decks.Count} decks with " +
                          $"{words.Sum(w => w.Item2.Count)} unique words and {sentences.Sum(s => s.Item2.Count)} sentences.");
    }

    /// <summary>Merges duplicate (WordId, ReadingIndex) rows into the first one, summing occurrences; keeps first-appearance order.</summary>
    private static List<DeckWord> DeduplicateDeckWords(ICollection<DeckWord> deckWords, int deckId)
    {
        var indexByKey = new Dictionary<(int WordId, byte ReadingIndex), int>(deckWords.Count);
        var unique = new List<DeckWord>(deckWords.Count);
        var occurrenceSums = new List<int>(deckWords.Count);
        var counts = new List<int>(deckWords.Count);

        foreach (var dw in deckWords)
        {
            if (indexByKey.TryGetValue((dw.WordId, dw.ReadingIndex), out var index))
            {
                occurrenceSums[index] = checked(occurrenceSums[index] + dw.Occurrences);
                counts[index]++;
            }
            else
            {
                indexByKey[(dw.WordId, dw.ReadingIndex)] = unique.Count;
                unique.Add(dw);
                occurrenceSums.Add(dw.Occurrences);
                counts.Add(1);
            }
        }

        if (unique.Count == deckWords.Count)
            return unique;

        for (var i = 0; i < unique.Count; i++)
        {
            if (counts[i] == 1) continue;

            var first = unique[i];
            Console.WriteLine($"[{DateTime.UtcNow:O}] WARNING: Found {counts[i]} duplicate DeckWords for WordId={first.WordId}, ReadingIndex={first.ReadingIndex} in DeckId={deckId}. Merging.");
            first.Occurrences = occurrenceSums[i];
        }

        return unique;
    }

    private static async Task<NpgsqlConnection> OpenCopyConnectionAsync(JitenDbContext ctx)
    {
        var conn = (NpgsqlConnection)ctx.Database.GetDbConnection();
        await conn.OpenAsync();
        return conn;
    }

    /// <summary>SET LOCAL only applies inside a transaction block, so COPYs run in one to lift the statement timeout.</summary>
    private static async Task<NpgsqlTransaction> BeginCopyTransactionAsync(NpgsqlConnection conn)
    {
        var tx = await conn.BeginTransactionAsync();
        try
        {
            await using var timeoutCmd = new NpgsqlCommand("SET LOCAL statement_timeout = 0", conn, tx);
            timeoutCmd.CommandTimeout = 0;
            await timeoutCmd.ExecuteNonQueryAsync();
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    private static async Task CopyDeckWordsAsync(NpgsqlConnection conn, IReadOnlyList<(int DeckId, List<DeckWord> Words)> decks)
    {
        await using var writer = await conn.BeginBinaryImportAsync(
            @"COPY jiten.""DeckWords"" (""WordId"", ""ReadingIndex"", ""Occurrences"", ""DeckId"") FROM STDIN (FORMAT BINARY)");

        foreach (var (deckId, words) in decks)
        {
            foreach (var dw in words)
            {
                await writer.StartRowAsync();
                await writer.WriteAsync(dw.WordId);
                await writer.WriteAsync(dw.ReadingIndex);
                await writer.WriteAsync(dw.Occurrences);
                await writer.WriteAsync(deckId);
            }
        }

        await writer.CompleteAsync();
    }

    private static async Task CopyExampleSentencesAsync(NpgsqlConnection conn, IReadOnlyList<(int DeckId, ICollection<ExampleSentence> Sentences)> decks)
    {
        var total = decks.Sum(d => d.Sentences.Count);

        var ids = new List<long>(total);
        await using (var idCmd = new NpgsqlCommand(
            @"SELECT nextval(pg_get_serial_sequence('jiten.""ExampleSentences""', 'SentenceId')::regclass)
                 FROM generate_series(1, @cnt)", conn))
        {
            idCmd.CommandTimeout = 0;
            idCmd.Parameters.AddWithValue("cnt", total);
            await using var reader = await idCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                ids.Add(reader.GetInt64(0));
        }

        if (ids.Count != total)
            throw new InvalidOperationException("Failed to allocate IDs for example sentences.");

        await using var writer = await conn.BeginBinaryImportAsync(
            @"COPY jiten.""ExampleSentences"" (""SentenceId"", ""Text"", ""Position"", ""DeckId"", ""Difficulty"", ""Tokens"", ""WordKeys"") FROM STDIN (FORMAT BINARY)");

        var idx = 0;
        foreach (var (deckId, sentences) in decks)
        {
            foreach (var sentence in sentences)
            {
                var id = ids[idx++];
                await writer.StartRowAsync();
                await writer.WriteAsync(id);
                await writer.WriteAsync(sentence.Text);
                await writer.WriteAsync(sentence.Position);
                await writer.WriteAsync(deckId);
                await writer.WriteAsync(sentence.Difficulty);

                await writer.WriteAsync(sentence.Tokens, NpgsqlDbType.Bytea);
                await writer.WriteAsync(sentence.WordKeys, NpgsqlDbType.Array | NpgsqlDbType.Integer);

                sentence.SentenceId = id;
                sentence.DeckId = deckId;
            }
        }

        await writer.CompleteAsync();
    }

    private static (List<DeckWord> deckWords, List<ExampleSentence> exampleSentences) UpdateDeckMetadata(JitenDbContext context, Deck existingDeck, Deck deck)
    {
        existingDeck.LastUpdate = DateTime.UtcNow;
        ApplyImportedIdentity(existingDeck, deck);
        existingDeck.CharacterCount = deck.CharacterCount;
        existingDeck.WordCount = deck.WordCount;
        existingDeck.UniqueWordCount = deck.UniqueWordCount;
        existingDeck.UniqueWordUsedOnceCount = deck.UniqueWordUsedOnceCount;
        existingDeck.UniqueKanjiCount = deck.UniqueKanjiCount;
        existingDeck.UniqueKanjiUsedOnceCount = deck.UniqueKanjiUsedOnceCount;
        existingDeck.SentenceCount = deck.SentenceCount;
        if (deck.SpeechDuration > 0 || existingDeck.SpeechDuration == 0)
        {
            existingDeck.SpeechDuration = deck.SpeechDuration;
            existingDeck.SpeechMoraCount = deck.SpeechMoraCount;
        }
        existingDeck.Difficulty = deck.Difficulty;
        existingDeck.DialoguePercentage = deck.DialoguePercentage;
        existingDeck.RawText = deck.RawText;

        return (deck.DeckWords?.ToList() ?? [], deck.ExampleSentences?.ToList() ?? []);
    }

    /// <summary>Copies the import's media type and titles, except fields a person corrected (<see cref="Deck.MetadataLocks"/>).</summary>
    internal static void ApplyImportedIdentity(Deck existingDeck, Deck imported)
    {
        var locks = existingDeck.MetadataLocks;
        if (!locks.HasFlag(MetadataField.MediaType))
            existingDeck.MediaType = imported.MediaType;
        if (!locks.HasFlag(MetadataField.OriginalTitle))
            existingDeck.OriginalTitle = imported.OriginalTitle;
        if (!locks.HasFlag(MetadataField.RomajiTitle))
            existingDeck.RomajiTitle = imported.RomajiTitle;
        if (!locks.HasFlag(MetadataField.EnglishTitle))
            existingDeck.EnglishTitle = imported.EnglishTitle;
    }

    /// <summary>Stores the parser's sentence profiles and refreshes the top-level sample; a failure here never fails the deck write.</summary>
    public static async Task SaveSentenceProfiles(IDbContextFactory<JitenDbContext> contextFactory, int deckId,
                                                  IEnumerable<(int DeckId, byte[]? Profile)> profiles)
    {
        try
        {
            var stored = profiles.Where(p => p.DeckId > 0 && p.Profile != null).Select(p => (p.DeckId, p.Profile!)).ToList();
            await SentenceProfileService.SaveProfilesAsync(contextFactory, stored);
            await SentenceProfileService.RebuildSampleAsync(contextFactory, deckId);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{DateTime.UtcNow:O}] Warning: sentence profiles for deck {deckId} not saved: {ex.Message}");
        }
    }

    public static async Task DeleteDeckData(JitenDbContext context, int deckId)
    {
        await context.Database.ExecuteSqlRawAsync($@"DELETE FROM jiten.""DeckWords"" WHERE ""DeckId"" = {{0}}", deckId);
        await context.Database.ExecuteSqlRawAsync($@"DELETE FROM jiten.""ExampleSentences"" WHERE ""DeckId"" = {{0}}", deckId);
    }

    public static async Task DeleteDeckData(JitenDbContext context, int[] deckIds)
    {
        await context.Database.ExecuteSqlAsync($@"DELETE FROM jiten.""DeckWords"" WHERE ""DeckId"" = ANY({deckIds})");
        await context.Database.ExecuteSqlAsync($@"DELETE FROM jiten.""ExampleSentences"" WHERE ""DeckId"" = ANY({deckIds})");
    }

    public static Task BulkInsertDeckData(IDbContextFactory<JitenDbContext> contextFactory, int deckId, List<DeckWord> deckWords, List<ExampleSentence> exampleSentences) =>
        BulkInsertDeckTree(contextFactory, [(deckId, deckWords, exampleSentences)]);

    /// <summary>Matches children by title and inserts new ones; clearedIds are the existing decks whose words and sentences the caller must delete, removedIds the unmatched children to drop.</summary>
    private static async Task<(List<(int deckId, List<DeckWord> deckWords, List<ExampleSentence> exampleSentences, byte[]? sentenceProfile)> bulkData,
        List<int> clearedIds, List<int> removedIds)> CollectChildDeckUpdates(JitenDbContext context, Deck existingDeck, ICollection<Deck> children)
    {
        var bulkData = new List<(int deckId, List<DeckWord> deckWords, List<ExampleSentence> exampleSentences, byte[]? sentenceProfile)>();
        var clearedIds = new List<int>();

        if (children == null || children.Count == 0)
            return (bulkData, clearedIds, []);

        var existingChildren = await context.Decks
                                            .Include(d => d.RawText)
                                            .Where(d => d.ParentDeckId == existingDeck.DeckId)
                                            .ToListAsync();

        var unmatchedByTitle = existingChildren.OrderBy(c => c.DeckOrder).ThenBy(c => c.DeckId)
                                               .GroupBy(c => c.OriginalTitle)
                                               .ToDictionary(g => g.Key, g => new Queue<Deck>(g));
        var matchedIds = new HashSet<int>();

        foreach (var child in children.OrderBy(c => c.DeckOrder))
        {
            var key = child.OriginalTitle;

            if (unmatchedByTitle.TryGetValue(key, out var sameTitle) && sameTitle.TryDequeue(out var existingChild))
            {
                matchedIds.Add(existingChild.DeckId);

                var (childWords, childSentences) = UpdateDeckMetadata(context, existingChild, child);
                clearedIds.Add(existingChild.DeckId);
                bulkData.Add((existingChild.DeckId, childWords, childSentences, child.SentenceProfile));
            }
            else
            {
                Console.WriteLine("Inserting new child deck " + key);

                var newChildDeck = new Deck
                {
                    ParentDeckId = existingDeck.DeckId,
                    ParentDeck = existingDeck,
                    CreationDate = DateTime.UtcNow,
                    LastUpdate = DateTimeOffset.UtcNow,
                    MediaType = existingDeck.MediaType,
                    OriginalTitle = child.OriginalTitle,
                    RomajiTitle = child.RomajiTitle,
                    EnglishTitle = child.EnglishTitle,
                    DeckOrder = child.DeckOrder,
                    CharacterCount = child.CharacterCount,
                    UniqueWordCount = child.UniqueWordCount,
                    UniqueKanjiCount = child.UniqueKanjiCount,
                    SentenceCount = child.SentenceCount,
                    SpeechDuration = child.SpeechDuration,
                    SpeechMoraCount = child.SpeechMoraCount,
                    WordCount = child.WordCount,
                    Difficulty = child.Difficulty,
                    DialoguePercentage = child.DialoguePercentage,
                    RawText = child.RawText
                };

                context.Decks.Add(newChildDeck);
                await context.SaveChangesAsync();

                bulkData.Add((newChildDeck.DeckId, child.DeckWords?.ToList() ?? [], child.ExampleSentences?.ToList() ?? [], child.SentenceProfile));
            }
        }

        var removedIds = existingChildren
                         .Where(ec => !matchedIds.Contains(ec.DeckId))
                         .Select(c => c.DeckId)
                         .ToList();
        clearedIds.AddRange(removedIds);

        return (bulkData, clearedIds, removedIds);
    }

    private static async Task InsertChildDecks(IDbContextFactory<JitenDbContext> contextFactory, ICollection<Deck> children, int parentDeckId)
    {
        if (children == null || !children.Any()) return;

        // Capture child data by object reference (not by DeckId which may be 0 before SaveChanges)
        var childPayloads = new List<(Deck child, List<DeckWord> words, List<ExampleSentence> sentences, DeckRawText? rawText)>();

        await using (var ctx = await contextFactory.CreateDbContextAsync())
        {
            foreach (var child in children)
            {
                child.ParentDeckId = parentDeckId;
                child.CreationDate = DateTime.UtcNow;
                child.LastUpdate = DateTimeOffset.UtcNow;

                // Detach heavy collections for EF insert and keep them in our payload list
                var dwList = child.DeckWords?.ToList() ?? new List<DeckWord>();
                child.DeckWords = new List<DeckWord>();

                var exList = child.ExampleSentences?.ToList() ?? new List<ExampleSentence>();
                if (child.ExampleSentences != null) child.ExampleSentences = new List<ExampleSentence>();

                childPayloads.Add((child, dwList, exList, child.RawText));
                ;

                // Add or update minimal metadata row
                ctx.Entry(child).State = child.DeckId == 0 ? EntityState.Added : EntityState.Modified;
            }

            var saveTimer = Stopwatch.StartNew();
            await ctx.SaveChangesAsync();
            Console.WriteLine($"[{DateTime.UtcNow:O}] Saved {children.Count} child deck metadata in {saveTimer.ElapsedMilliseconds} ms.");
        }

        // Prepare RawText entities with assigned DeckIds
        var rawTextsToUpsert = new List<DeckRawText>();
        foreach (var (child, _, _, rawText) in childPayloads)
        {
            if (rawText == null) continue;
            // Ensure the FK is the newly assigned child.DeckId
            rawText.DeckId = child.DeckId;
            rawTextsToUpsert.Add(rawText);
        }

        // Upsert RawText in one go (performs insert or update based on PK DeckId)
        if (rawTextsToUpsert.Count > 0)
        {
            await using var rawCtx = await contextFactory.CreateDbContextAsync();
            // Reduce fsync cost for this one batch insert/update
            await rawCtx.Database.ExecuteSqlRawAsync(@"SET LOCAL synchronous_commit = OFF");

            // Attach as Added when not present, Modified when present
            // If you always want to overwrite, use Upsert-like behavior:
            foreach (var rt in rawTextsToUpsert)
            {
                // Try to attach as Modified; if not exists, mark as Added
                rawCtx.Entry(rt).State = EntityState.Modified;
            }

            try
            {
                await rawCtx.SaveChangesAsync();
            }
            catch
            {
                // Fallback: if Modified failed because rows don't exist, add them
                rawCtx.ChangeTracker.Clear();
                await rawCtx.DeckRawTexts.AddRangeAsync(rawTextsToUpsert);
                await rawCtx.SaveChangesAsync();
            }
        }

        // Schedule bulk COPYs using the now-assigned DeckIds
        var bulkTasks = new List<Task>();
        foreach (var (child, words, sentences, rawText) in childPayloads)
        {
            var deckId = child.DeckId;
            // Safety: skip if EF failed to assign an ID for some reason
            if (deckId <= 0) continue;

            if (words is { Count: > 0 })
                bulkTasks.Add(BulkInsertDeckWords(contextFactory, words, deckId));

            if (sentences is { Count: > 0 })
                bulkTasks.Add(BulkInsertExampleSentences(contextFactory, sentences, deckId));
        }

        await Task.WhenAll(bulkTasks);
        Console.WriteLine($"[{DateTime.UtcNow:O}] All child bulk inserts completed.");
    }

    /// <summary>
    /// Computes frequency data for a specific media type, or globally if no type is specified.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="mediaType">The media type to compute frequencies for. If null, calculates global frequencies.</param>
    /// <returns>A list of JmDictWordFrequency objects, sorted by rank.</returns>
    public static async Task<(List<JmDictWordFrequency> WordFrequencies, List<JmDictWordFormFrequency> FormFrequencies)>
        ComputeFrequencies(IDbContextFactory<JitenDbContext> contextFactory, MediaType? mediaType = null)
    {
        List<int> primaryDeckIds;
        await using (var selectionContext = await contextFactory.CreateDbContextAsync())
        {
            var primaryDecksQuery = selectionContext.Decks.AsNoTracking().Where(d => d.ParentDeck == null);
            if (mediaType.HasValue)
                primaryDecksQuery = primaryDecksQuery.Where(d => d.MediaType == mediaType.Value);
            primaryDeckIds = await primaryDecksQuery.Select(d => d.DeckId).ToListAsync();
        }

        return await ComputeFrequenciesForDeckIds(contextFactory, primaryDeckIds);
    }

    /// <summary>
    /// Computes in-memory frequency data for an explicit set of primary deck ids (used by custom frequency
    /// lists). CRITICAL: never pass this result to <see cref="SaveFrequenciesToDatabase"/> — that TRUNCATEs
    /// the site-wide jmdict.WordFrequencies tables. In-memory results only.
    /// </summary>
    public static async Task<(List<JmDictWordFrequency> WordFrequencies, List<JmDictWordFormFrequency> FormFrequencies)>
        ComputeFrequenciesForDeckIds(IDbContextFactory<JitenDbContext> contextFactory, List<int> primaryDecks)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        // Seed one entry per word / per reading from the full WordForms vocabulary.
        var wordFormKeys = await context.WordForms.AsNoTracking()
            .Select(wf => new { wf.WordId, wf.ReadingIndex })
            .ToListAsync();

        var (wordFrequencies, readingFreqs) =
            BuildInitialFrequencyDicts(wordFormKeys.Select(fk => (fk.WordId, fk.ReadingIndex)));

        if (!primaryDecks.Any())
        {
            return (wordFrequencies.Values.ToList(), readingFreqs.Values.ToList());
        }

        var (wordAggregates, readingAggregates) = await LoadDeckWordAggregates(context, primaryDecks);

        return ApplyAggregatesAndRank(wordFrequencies, readingFreqs, wordAggregates, readingAggregates);
    }

    /// <summary>
    /// Custom-frequency-list variant of <see cref="ComputeFrequenciesForDeckIds"/>: aggregates the deck set
    /// first, then only initialises entries for observed words instead of the full JMdict vocabulary
    /// (~800k words). Produces identical entries and ranks for every observed word (unobserved words are
    /// simply absent) and also returns the observed words' WordForms so the Yomitan/CSV generators don't
    /// have to re-query them. The global/per-media pipeline must keep using
    /// <see cref="ComputeFrequenciesForDeckIds"/>, which emits a row for every word as required by
    /// <see cref="SaveFrequenciesToDatabase"/>.
    /// </summary>
    public static async Task<(List<JmDictWordFrequency> WordFrequencies, List<JmDictWordFormFrequency> FormFrequencies,
            List<JmDictWordForm> WordForms)>
        ComputeObservedFrequenciesForDeckIds(IDbContextFactory<JitenDbContext> contextFactory, List<int> primaryDecks)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        if (!primaryDecks.Any())
            return ([], [], []);

        var (wordAggregates, readingAggregates) = await LoadDeckWordAggregates(context, primaryDecks);

        var observedWordIds = wordAggregates.Select(a => a.WordId).ToList();
        var observedForms = await context.WordForms.AsNoTracking()
                                         .Where(wf => observedWordIds.Contains(wf.WordId))
                                         .ToListAsync();

        var (wordFrequencies, readingFreqs) =
            BuildInitialFrequencyDicts(observedForms.Select(f => (f.WordId, f.ReadingIndex)));

        var (words, forms) = ApplyAggregatesAndRank(wordFrequencies, readingFreqs,
                                                    wordAggregates, readingAggregates);
        return (words, forms, observedForms);
    }

    /// <summary>Frequency inputs read once for the global and every per-type computation; a parent deck has one media type, so global aggregates are the per-type sums.</summary>
    public sealed class FrequencyBatch
    {
        private readonly List<(int WordId, short ReadingIndex)> _formKeys;
        private readonly Dictionary<int, int> _parentDeckCountByType;
        private readonly Dictionary<int, List<DeckWordAggregate>> _wordAggregatesByType;
        private readonly Dictionary<int, List<DeckReadingAggregate>> _readingAggregatesByType;

        /// <summary>Loaded once with the same query the exports run per scope, so their form ordering is unchanged.</summary>
        public List<JmDictWordForm> WordForms { get; }

        internal FrequencyBatch(List<(int WordId, short ReadingIndex)> formKeys,
                                List<JmDictWordForm> wordForms,
                                Dictionary<int, int> parentDeckCountByType,
                                Dictionary<int, List<DeckWordAggregate>> wordAggregatesByType,
                                Dictionary<int, List<DeckReadingAggregate>> readingAggregatesByType)
        {
            _formKeys = formKeys;
            WordForms = wordForms;
            _parentDeckCountByType = parentDeckCountByType;
            _wordAggregatesByType = wordAggregatesByType;
            _readingAggregatesByType = readingAggregatesByType;
        }

        /// <summary>Same result as <see cref="ComputeFrequencies"/> for the same scope, without touching the database.</summary>
        public (List<JmDictWordFrequency> WordFrequencies, List<JmDictWordFormFrequency> FormFrequencies) Compute(MediaType? mediaType)
        {
            var (wordFrequencies, readingFreqs) = BuildInitialFrequencyDicts(_formKeys);

            bool hasPrimaryDecks = mediaType.HasValue
                ? _parentDeckCountByType.ContainsKey((int)mediaType.Value)
                : _parentDeckCountByType.Count > 0;
            if (!hasPrimaryDecks)
                return (wordFrequencies.Values.ToList(), readingFreqs.Values.ToList());

            List<DeckWordAggregate> wordAggregates;
            List<DeckReadingAggregate> readingAggregates;
            if (mediaType.HasValue)
            {
                wordAggregates = _wordAggregatesByType.GetValueOrDefault((int)mediaType.Value, []);
                readingAggregates = _readingAggregatesByType.GetValueOrDefault((int)mediaType.Value, []);
            }
            else
            {
                (wordAggregates, readingAggregates) = SumAcrossTypes();
            }

            return ApplyAggregatesAndRank(wordFrequencies, readingFreqs, wordAggregates, readingAggregates);
        }

        private (List<DeckWordAggregate>, List<DeckReadingAggregate>) SumAcrossTypes()
        {
            var words = new Dictionary<int, (int Occurrences, int Decks)>();
            foreach (var agg in _wordAggregatesByType.Values.SelectMany(list => list))
            {
                words.TryGetValue(agg.WordId, out var acc);
                words[agg.WordId] = (checked(acc.Occurrences + agg.TotalOccurrences), acc.Decks + agg.DistinctDeckCount);
            }

            var readings = new Dictionary<(int, byte), (int Occurrences, int Entries)>();
            foreach (var agg in _readingAggregatesByType.Values.SelectMany(list => list))
            {
                var key = (agg.WordId, agg.ReadingIndex);
                readings.TryGetValue(key, out var acc);
                readings[key] = (checked(acc.Occurrences + agg.TotalOccurrences), acc.Entries + agg.EntryCount);
            }

            return (words.Select(kvp => new DeckWordAggregate(kvp.Key, kvp.Value.Occurrences, kvp.Value.Decks)).ToList(),
                    readings.Select(kvp => new DeckReadingAggregate(kvp.Key.Item1, kvp.Key.Item2, kvp.Value.Occurrences, kvp.Value.Entries)).ToList());
        }
    }

    private sealed class TypedWordAggregateRow
    {
        public int WordId { get; set; }
        public int MediaType { get; set; }
        public int TotalOccurrences { get; set; }
        public int DistinctDeckCount { get; set; }
    }

    private sealed class TypedReadingAggregateRow
    {
        public int WordId { get; set; }
        public int ReadingIndex { get; set; }
        public int MediaType { get; set; }
        public int TotalOccurrences { get; set; }
        public int EntryCount { get; set; }
    }

    public static async Task<FrequencyBatch> LoadFrequencyBatch(IDbContextFactory<JitenDbContext> contextFactory)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var wordFormKeys = await context.WordForms.AsNoTracking()
            .Select(wf => new { wf.WordId, wf.ReadingIndex })
            .ToListAsync();
        var formKeys = wordFormKeys.Select(fk => (fk.WordId, fk.ReadingIndex)).ToList();

        var parentDeckCountByType = (await context.Decks.AsNoTracking()
                                                   .Where(d => d.ParentDeck == null)
                                                   .GroupBy(d => d.MediaType)
                                                   .Select(g => new { g.Key, Count = g.Count() })
                                                   .ToListAsync())
            .ToDictionary(g => (int)g.Key, g => g.Count);

        var wordIds = formKeys.Select(k => k.WordId).Distinct().ToList();
        var wordForms = await YomitanHelper.LoadFormsForWordIds(contextFactory, wordIds);

        List<TypedReadingAggregateRow> readingRows;
        List<TypedWordAggregateRow> wordRows;
        await using (var tx = await context.Database.BeginTransactionAsync())
        {
            // Both aggregates sort or hash tens of millions of rows; the defaults spill them to disk.
            await context.Database.ExecuteSqlRawAsync("SET LOCAL work_mem = '1GB';");
            await context.Database.ExecuteSqlRawAsync("SET LOCAL max_parallel_workers_per_gather = 4;");

            readingRows = await context.Database.SqlQueryRaw<TypedReadingAggregateRow>("""
                SELECT dw."WordId", dw."ReadingIndex"::int AS "ReadingIndex", d."MediaType"::int AS "MediaType",
                       SUM(dw."Occurrences")::int AS "TotalOccurrences", COUNT(*)::int AS "EntryCount"
                FROM "jiten"."DeckWords" dw
                JOIN "jiten"."Decks" d ON d."DeckId" = dw."DeckId"
                WHERE d."ParentDeckId" IS NULL
                GROUP BY dw."WordId", dw."ReadingIndex", d."MediaType"
                """).ToListAsync();

            wordRows = await context.Database.SqlQueryRaw<TypedWordAggregateRow>("""
                SELECT dw."WordId", d."MediaType"::int AS "MediaType",
                       SUM(dw."Occurrences")::int AS "TotalOccurrences", COUNT(DISTINCT dw."DeckId")::int AS "DistinctDeckCount"
                FROM "jiten"."DeckWords" dw
                JOIN "jiten"."Decks" d ON d."DeckId" = dw."DeckId"
                WHERE d."ParentDeckId" IS NULL
                GROUP BY dw."WordId", d."MediaType"
                """).ToListAsync();

            await tx.CommitAsync();
        }

        var wordAggregatesByType = wordRows
            .GroupBy(r => r.MediaType)
            .ToDictionary(g => g.Key, g => g.Select(r => new DeckWordAggregate(r.WordId, r.TotalOccurrences, r.DistinctDeckCount)).ToList());
        var readingAggregatesByType = readingRows
            .GroupBy(r => r.MediaType)
            .ToDictionary(g => g.Key, g => g.Select(r => new DeckReadingAggregate(r.WordId, (byte)r.ReadingIndex, r.TotalOccurrences, r.EntryCount)).ToList());

        return new FrequencyBatch(formKeys, wordForms, parentDeckCountByType, wordAggregatesByType, readingAggregatesByType);
    }

    /// <summary>
    /// Seeds a zeroed <see cref="JmDictWordFrequency"/> per distinct word and a zeroed
    /// <see cref="JmDictWordFormFrequency"/> per (word, reading) key, ready for the deck aggregates to
    /// be applied by <see cref="ApplyAggregatesAndRank"/>.
    /// </summary>
    private static (Dictionary<int, JmDictWordFrequency> WordFrequencies,
        Dictionary<(int, short), JmDictWordFormFrequency> ReadingFreqs)
        BuildInitialFrequencyDicts(IEnumerable<(int WordId, short ReadingIndex)> formKeys)
    {
        Dictionary<int, JmDictWordFrequency> wordFrequencies = new();
        var readingFreqs = new Dictionary<(int, short), JmDictWordFormFrequency>();
        foreach (var (wordId, readingIndex) in formKeys)
        {
            if (!wordFrequencies.ContainsKey(wordId))
            {
                wordFrequencies.Add(wordId, new JmDictWordFrequency
                {
                    WordId = wordId, FrequencyRank = 0, UsedInMediaAmount = 0
                });
            }

            readingFreqs[(wordId, readingIndex)] = new JmDictWordFormFrequency
            {
                WordId = wordId, ReadingIndex = readingIndex
            };
        }

        return (wordFrequencies, readingFreqs);
    }

    internal sealed record DeckWordAggregate(int WordId, int TotalOccurrences, int DistinctDeckCount);

    internal sealed record DeckReadingAggregate(int WordId, byte ReadingIndex, int TotalOccurrences, int EntryCount);

    private static async Task<(List<DeckWordAggregate> WordAggregates, List<DeckReadingAggregate> ReadingAggregates)>
        LoadDeckWordAggregates(JitenDbContext context, List<int> primaryDecks)
    {
        var wordAggregates = (await context.DeckWords
                                           .Where(d => primaryDecks.Contains(d.DeckId))
                                           .GroupBy(d => d.WordId)
                                           .Select(g => new
                                                        {
                                                            WordId = g.Key, TotalOccurrences = g.Sum(dw => dw.Occurrences),
                                                            DistinctDeckCount =
                                                                g.Select(dw => dw.DeckId).Distinct().Count()
                                                        })
                                           .ToListAsync())
                             .Select(a => new DeckWordAggregate(a.WordId, a.TotalOccurrences, a.DistinctDeckCount))
                             .ToList();

        var readingAggregates = (await context.DeckWords
                                              .Where(d => primaryDecks.Contains(d.DeckId))
                                              .GroupBy(d => new { d.WordId, d.ReadingIndex })
                                              .Select(g => new
                                                           {
                                                               g.Key.WordId, g.Key.ReadingIndex,
                                                               TotalOccurrences = g.Sum(dw => dw.Occurrences),
                                                               EntryCount = g.Count()
                                                           })
                                              .ToListAsync())
                                .Select(a => new DeckReadingAggregate(a.WordId, a.ReadingIndex, a.TotalOccurrences, a.EntryCount))
                                .ToList();

        return (wordAggregates, readingAggregates);
    }

    private static (List<JmDictWordFrequency> WordFrequencies, List<JmDictWordFormFrequency> FormFrequencies)
        ApplyAggregatesAndRank(Dictionary<int, JmDictWordFrequency> wordFrequencies,
                               Dictionary<(int, short), JmDictWordFormFrequency> readingFreqs,
                               List<DeckWordAggregate> wordAggregates,
                               List<DeckReadingAggregate> readingAggregates)
    {
        var formFreqsByWord = readingFreqs.Values
            .GroupBy(rf => rf.WordId)
            .ToDictionary(g => g.Key, g => g.OrderBy(rf => rf.ReadingIndex).ToList());

        foreach (var agg in wordAggregates)
        {
            if (wordFrequencies.TryGetValue(agg.WordId, out var freq))
            {
                freq.FrequencyRank = agg.TotalOccurrences;
                freq.UsedInMediaAmount = agg.DistinctDeckCount;
            }
        }

        foreach (var agg in readingAggregates)
        {
            var key = (agg.WordId, (short)agg.ReadingIndex);
            if (readingFreqs.TryGetValue(key, out var formFreq))
            {
                formFreq.FrequencyRank = agg.TotalOccurrences;
                formFreq.UsedInMediaAmount = agg.EntryCount;
            }
        }

        // Apply logarithmic scaling + document frequency formula
        foreach (var word in wordFrequencies.Values)
        {
            word.ObservedFrequency = word.FrequencyRank;
            double score = Math.Log(1 + word.FrequencyRank) * word.UsedInMediaAmount;
            word.FrequencyRank = (int)Math.Round(score * 100);

            if (formFreqsByWord.TryGetValue(word.WordId, out var wordFormFreqs))
            {
                foreach (var formFreq in wordFormFreqs)
                {
                    formFreq.ObservedFrequency = formFreq.FrequencyRank;
                    double readingScore = Math.Log(1 + formFreq.FrequencyRank) * formFreq.UsedInMediaAmount;
                    formFreq.FrequencyRank = (int)Math.Round(readingScore * 100);
                }
            }
        }

        var sortedWordFrequencies = wordFrequencies.Values
                                                   .OrderByDescending(w => w.FrequencyRank)
                                                   .ToList();

        long totalOccurrences = sortedWordFrequencies.Sum(w => (long)w.ObservedFrequency);

        int currentRank = 0;
        int previousScore = -1;
        int rankStep = 0;

        for (int i = 0; i < sortedWordFrequencies.Count; i++)
        {
            var word = sortedWordFrequencies[i];

            int wordRawFrequencyCount = (int)word.ObservedFrequency;
            int wordScore = word.FrequencyRank;

            if (formFreqsByWord.TryGetValue(word.WordId, out var wordFormFreqs))
            {
                double wordTotalScore = wordFormFreqs.Sum(f => (double)f.FrequencyRank);

                foreach (var formFreq in wordFormFreqs)
                {
                    double readingRawCount = formFreq.ObservedFrequency;

                    formFreq.ObservedFrequency = totalOccurrences > 0
                        ? readingRawCount / (double)totalOccurrences : 0;

                    formFreq.FrequencyPercentage = wordTotalScore > 0
                        ? (formFreq.FrequencyRank / wordTotalScore) * 100.0 : 0;
                }
            }

            if (totalOccurrences > 0)
                word.ObservedFrequency = wordRawFrequencyCount / (double)totalOccurrences;
            else
                word.ObservedFrequency = 0;

            if (wordScore != previousScore)
            {
                currentRank += rankStep;
                rankStep = 1;
                previousScore = wordScore;
            }
            else
            {
                rankStep++;
            }

            word.FrequencyRank = currentRank + 1;
        }

        // Per-reading final ranking
        var readingFrequencyCounts = new Dictionary<int, int>();
        foreach (var formFreq in readingFreqs.Values)
        {
            int readingScore = formFreq.FrequencyRank;
            if (readingScore <= 0) continue;
            readingFrequencyCounts.TryGetValue(readingScore, out int currentCount);
            readingFrequencyCounts[readingScore] = currentCount + 1;
        }

        var sortedReadingFrequencies = readingFrequencyCounts.OrderByDescending(kvp => kvp.Key).ToList();
        var readingFrequencyFinalRanks = new Dictionary<int, int>();
        currentRank = 1;
        foreach (var kvp in sortedReadingFrequencies)
        {
            readingFrequencyFinalRanks.Add(kvp.Key, currentRank);
            currentRank += kvp.Value;
        }

        int zeroReadingRank = currentRank;

        foreach (var formFreq in readingFreqs.Values)
        {
            int readingScore = formFreq.FrequencyRank;
            if (readingScore > 0 && readingFrequencyFinalRanks.TryGetValue(readingScore, out int finalRank))
            {
                formFreq.FrequencyRank = finalRank;
            }
            else
            {
                formFreq.FrequencyRank = zeroReadingRank;
            }
        }

        return (sortedWordFrequencies, readingFreqs.Values.ToList());
    }

    public static async Task SaveFrequenciesToDatabase(IDbContextFactory<JitenDbContext> contextFactory,
        List<JmDictWordFrequency> wordFrequencies, List<JmDictWordFormFrequency> formFrequencies)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        Console.WriteLine("Updating database with frequencies...");

        await using var conn = new NpgsqlConnection(context.Database.GetConnectionString());
        await conn.OpenAsync();

        // WordFrequencies
        await using (var truncCmd = new NpgsqlCommand(@"TRUNCATE TABLE jmdict.""WordFrequencies""", conn))
        {
            await truncCmd.ExecuteNonQueryAsync();
        }

        const string tempTable = "temp_word_frequencies";
        await using (var cmd = new NpgsqlCommand($@"CREATE TEMP TABLE {tempTable} (LIKE jmdict.""WordFrequencies"" INCLUDING ALL)", conn))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var writer =
                     await conn.BeginBinaryImportAsync(
                         $@"COPY {tempTable} (""WordId"", ""FrequencyRank"", ""ObservedFrequency"", ""UsedInMediaAmount"") FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var word in wordFrequencies)
            {
                await writer.StartRowAsync();
                await writer.WriteAsync(word.WordId);
                await writer.WriteAsync(word.FrequencyRank);
                await writer.WriteAsync(word.ObservedFrequency);
                await writer.WriteAsync(word.UsedInMediaAmount);
            }

            await writer.CompleteAsync();
        }

        await using (var cmd2 = new NpgsqlCommand($@"
        INSERT INTO jmdict.""WordFrequencies"" (""WordId"", ""FrequencyRank"", ""ObservedFrequency"", ""UsedInMediaAmount"")
        SELECT ""WordId"", ""FrequencyRank"", ""ObservedFrequency"", ""UsedInMediaAmount"" FROM {tempTable};
        DROP TABLE {tempTable};", conn))
        {
            await cmd2.ExecuteNonQueryAsync();
        }

        // WordFormFrequencies
        Console.WriteLine("Updating WordFormFrequencies...");
        await using (var truncCmd = new NpgsqlCommand(@"TRUNCATE TABLE jmdict.""WordFormFrequencies""", conn))
        {
            await truncCmd.ExecuteNonQueryAsync();
        }

        const string wffTempTable = "temp_word_form_frequencies";
        await using (var createCmd = new NpgsqlCommand($@"CREATE TEMP TABLE {wffTempTable} (LIKE jmdict.""WordFormFrequencies"" INCLUDING ALL)", conn))
        {
            await createCmd.ExecuteNonQueryAsync();
        }

        await using (var wffWriter =
                     await conn.BeginBinaryImportAsync($@"COPY {wffTempTable} (""WordId"", ""ReadingIndex"", ""FrequencyRank"", ""FrequencyPercentage"", ""ObservedFrequency"", ""UsedInMediaAmount"") FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var formFreq in formFrequencies)
            {
                await wffWriter.StartRowAsync();
                await wffWriter.WriteAsync(formFreq.WordId);
                await wffWriter.WriteAsync(formFreq.ReadingIndex);
                await wffWriter.WriteAsync(formFreq.FrequencyRank);
                await wffWriter.WriteAsync(formFreq.FrequencyPercentage);
                await wffWriter.WriteAsync(formFreq.ObservedFrequency);
                await wffWriter.WriteAsync(formFreq.UsedInMediaAmount);
            }

            await wffWriter.CompleteAsync();
        }

        await using (var insertCmd = new NpgsqlCommand($@"
        INSERT INTO jmdict.""WordFormFrequencies"" (""WordId"", ""ReadingIndex"", ""FrequencyRank"", ""FrequencyPercentage"", ""ObservedFrequency"", ""UsedInMediaAmount"")
        SELECT ""WordId"", ""ReadingIndex"", ""FrequencyRank"", ""FrequencyPercentage"", ""ObservedFrequency"", ""UsedInMediaAmount"" FROM {wffTempTable}
        ON CONFLICT (""WordId"", ""ReadingIndex"") DO UPDATE SET
            ""FrequencyRank"" = EXCLUDED.""FrequencyRank"",
            ""FrequencyPercentage"" = EXCLUDED.""FrequencyPercentage"",
            ""ObservedFrequency"" = EXCLUDED.""ObservedFrequency"",
            ""UsedInMediaAmount"" = EXCLUDED.""UsedInMediaAmount"";
        DROP TABLE {wffTempTable};", conn))
        {
            await insertCmd.ExecuteNonQueryAsync();
        }

        Console.WriteLine("Database update complete.");
    }

    /// <summary>Replaces one media type's slice of the per-type tables, which hold observed entries only.</summary>
    public static async Task SaveFrequenciesByTypeToDatabase(IDbContextFactory<JitenDbContext> contextFactory,
        MediaType mediaType, List<JmDictWordFrequency> wordFrequencies, List<JmDictWordFormFrequency> formFrequencies)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        Console.WriteLine($"Updating {mediaType} frequencies...");

        await using var conn = new NpgsqlConnection(context.Database.GetConnectionString());
        await conn.OpenAsync();

        var typeValue = (short)mediaType;

        await using (var deleteCmd = new NpgsqlCommand(
                         @"DELETE FROM jmdict.""WordFrequenciesByType"" WHERE ""MediaType"" = @mt;
                           DELETE FROM jmdict.""WordFormFrequenciesByType"" WHERE ""MediaType"" = @mt;", conn))
        {
            deleteCmd.Parameters.AddWithValue("mt", NpgsqlTypes.NpgsqlDbType.Smallint, typeValue);
            await deleteCmd.ExecuteNonQueryAsync();
        }

        await using (var writer = await conn.BeginBinaryImportAsync(
                         @"COPY jmdict.""WordFrequenciesByType"" (""MediaType"", ""WordId"", ""FrequencyRank"", ""ObservedFrequency"", ""UsedInMediaAmount"") FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var word in wordFrequencies)
            {
                if (word.ObservedFrequency <= 0) continue;

                await writer.StartRowAsync();
                await writer.WriteAsync(typeValue, NpgsqlTypes.NpgsqlDbType.Smallint);
                await writer.WriteAsync(word.WordId);
                await writer.WriteAsync(word.FrequencyRank);
                await writer.WriteAsync(word.ObservedFrequency);
                await writer.WriteAsync(word.UsedInMediaAmount);
            }

            await writer.CompleteAsync();
        }

        await using (var wffWriter = await conn.BeginBinaryImportAsync(
                         @"COPY jmdict.""WordFormFrequenciesByType"" (""MediaType"", ""WordId"", ""ReadingIndex"", ""FrequencyRank"", ""FrequencyPercentage"", ""ObservedFrequency"", ""UsedInMediaAmount"") FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var formFreq in formFrequencies)
            {
                if (formFreq.ObservedFrequency <= 0) continue;

                await wffWriter.StartRowAsync();
                await wffWriter.WriteAsync(typeValue, NpgsqlTypes.NpgsqlDbType.Smallint);
                await wffWriter.WriteAsync(formFreq.WordId);
                await wffWriter.WriteAsync(formFreq.ReadingIndex);
                await wffWriter.WriteAsync(formFreq.FrequencyRank);
                await wffWriter.WriteAsync(formFreq.FrequencyPercentage);
                await wffWriter.WriteAsync(formFreq.ObservedFrequency);
                await wffWriter.WriteAsync(formFreq.UsedInMediaAmount);
            }

            await wffWriter.CompleteAsync();
        }

        Console.WriteLine($"{mediaType} frequency update complete.");
    }

    /// <summary>
    /// Computes kanji frequency data based on all deck raw texts.
    /// </summary>
    public static async Task<List<(string kanji, int rank)>> ComputeKanjiFrequencies(IDbContextFactory<JitenDbContext> contextFactory)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var kanjiStats = new Dictionary<Rune, (long Total, int LastDeckId, int UniqueDecks)>();

        int batchSize = 5000;
        int lastId = 0;

        while (true)
        {
            var batch = await context.DeckRawTexts
                                     .AsNoTracking()
                                     .Where(r => r.DeckId > lastId)
                                     .OrderBy(r => r.DeckId)
                                     .Take(batchSize)
                                     .Select(r => new { r.DeckId, r.RawText })
                                     .ToListAsync();

            if (batch.Count == 0) break;

            foreach (var entry in batch)
            {
                if (string.IsNullOrEmpty(entry.RawText)) continue;

                foreach (Rune r in entry.RawText.EnumerateRunes())
                {
                    if (!JapaneseTextHelper.IsKanji(r)) continue;

                    if (kanjiStats.TryGetValue(r, out var stats))
                    {
                        bool isNewDeck = stats.LastDeckId != entry.DeckId;
                        kanjiStats[r] = (
                            stats.Total + 1,
                            entry.DeckId,
                            isNewDeck ? stats.UniqueDecks + 1 : stats.UniqueDecks
                        );
                    }
                    else
                    {
                        kanjiStats[r] = (1, entry.DeckId, 1);
                    }
                }
                lastId = entry.DeckId;
            }
        }

        var scoredKanji = kanjiStats
                          .Select(kvp => new { Kanji = kvp.Key, Score = Math.Log(1 + kvp.Value.Total) * kvp.Value.UniqueDecks })
                          .OrderByDescending(x => x.Score)
                          .ToList();

        var result = new List<(string kanji, int rank)>();
        int currentRank = 0;
        int itemsProcessed = 0;
        double lastScore = -1;

        foreach (var item in scoredKanji)
        {
            itemsProcessed++;
            if (Math.Abs(item.Score - lastScore) > 0.0001)
            {
                currentRank = itemsProcessed;
            }

            result.Add((item.Kanji.ToString(), currentRank));
            lastScore = item.Score;
        }

        return result;
    }



    /// <summary>
    /// Get infos about a deck to debug the difficulty
    /// </summary>
    public static async Task DebugDeck(IDbContextFactory<JitenDbContext> contextFactory, int deckId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        // Retrieve the deck
        var deck = await context.Decks
                                .AsNoTracking()
                                .FirstOrDefaultAsync(d => d.DeckId == deckId);
        if (deck == null)
        {
            Console.WriteLine($"Deck with id {deckId} not found.");
            return;
        }

        Console.WriteLine("=============");
        Console.WriteLine("Deck info");
        Console.WriteLine("=============");
        Console.WriteLine("Original name: " + deck.OriginalTitle);
        Console.WriteLine("Romaji name: " + deck.RomajiTitle);
        Console.WriteLine("Character count: " + deck.CharacterCount);


        var deckWords = await context.DeckWords
                                     .AsNoTracking()
                                     .Where(dw => dw.DeckId == deckId)
                                     .ToListAsync();

        var wordIds = deckWords.Select(dw => dw.WordId)
                               .Distinct()
                               .ToList();

        var wordFrequencies = await context.JmDictWordFrequencies
                                           .AsNoTracking()
                                           .Where(wf => wordIds.Contains(wf.WordId))
                                           .ToListAsync();

        var words = await context.JMDictWords
                                 .AsNoTracking()
                                 .Where(w => wordIds.Contains(w.WordId))
                                 .ToListAsync();

        var wordFrequenciesById = wordFrequencies.ToDictionary(wf => wf.WordId);

        Dictionary<int, int> wordFrequencyBy10k = new Dictionary<int, int>();
        foreach (var w in words)
        {
            var frequencyRank = wordFrequenciesById[w.WordId].FrequencyRank;
            var nRank = frequencyRank / 1000;

            if (wordFrequencyBy10k.ContainsKey(nRank))
                wordFrequencyBy10k[nRank]++;
            else
                wordFrequencyBy10k[nRank] = 1;
        }

        var list = wordFrequencyBy10k.Select(x => (x.Key, x.Value))
                                     .OrderBy(x => x.Key)
                                     .ToList();

        double totalPoints = 0;
        foreach (var wf in list)
        {
            var points = (wf.Value / (double)words.Count * 100) * Math.Exp(wf.Key / 10.0);
            totalPoints += points;
        }

        foreach (var wf in list)
        {
            var points = (wf.Value / (double)words.Count * 100) * Math.Exp(wf.Key / 10.0);

            Console.WriteLine($"Percentage of words in rank {wf.Key} : {(wf.Value / (double)words.Count * 100f).ToString("F2")}%");
            Console.WriteLine("Points: " + points + " - Percentage of total points: " + (points / totalPoints * 100f).ToString("F2") + "%");
        }

        Console.WriteLine("Total points: " + totalPoints);
    }
}
