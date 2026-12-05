using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Jiten.Cli.Commands;

public class ImportCommands(CliContext context)
{
    public async Task ImportJmDict(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.XmlPath) || string.IsNullOrEmpty(options.DictionaryPath) ||
            string.IsNullOrEmpty(options.FuriganaPath))
        {
            Console.WriteLine("For import, you need to specify -xml path/to/jmdict_dtd.xml, -dic path/to/jmdict and -furi path/to/JmdictFurigana.json.");
            return;
        }

        Console.WriteLine("Importing JMdict...");
        await JmDictHelper.Import(context.ContextFactory, options.XmlPath, options.DictionaryPath, options.FuriganaPath);
        await JmDictHelper.ImportJMNedict(context.ContextFactory, options.NameDictionaryPath!);
    }

    public async Task ImportKanjidic(string path)
    {
        if (!File.Exists(path))
        {
            Console.WriteLine($"KANJIDIC2 file not found: {path}");
            return;
        }

        Console.WriteLine("Importing KANJIDIC2...");
        await KanjidicHelper.Import(context.ContextFactory, path);
    }

    public async Task ImportKanjiVg(string path)
    {
        if (!File.Exists(path))
        {
            Console.WriteLine($"KanjiVG archive not found: {path}");
            return;
        }

        await KanjiVgImporter.Import(context.ContextFactory, path);
    }

    public async Task GenerateAnchorWords(string frequencyListPath, string? candidatesPath = null)
    {
        if (!File.Exists(frequencyListPath))
        {
            Console.WriteLine($"Frequency list not found: {frequencyListPath}");
            return;
        }

        Console.WriteLine("Generating kanji anchor words...");
        await KanjiAnchorWordGenerator.Run(context.ContextFactory, frequencyListPath, candidatesPath: candidatesPath);
    }

    public async Task ImportAnchorWords() => await KanjiAnchorWordFile.Import(context.ContextFactory);

    public async Task ExportKanjiStrokes(string path, string? characters)
    {
        var count = await KanjiStrokeExporter.Export(context.ContextFactory, path, characters);
        Console.WriteLine($"Exported {count} kanji to {path}");
    }

    public async Task ApplyKanjiJlptLevels() => await KanjidicHelper.ApplyJlptLevels(context.ContextFactory);

    public async Task PopulateWordKanji()
    {
        Console.WriteLine("Populating WordKanji junction table...");
        await KanjidicHelper.PopulateWordKanji(context.ContextFactory);
    }

    public async Task ComputeKanjiReadings()
    {
        Console.WriteLine("Computing kanji reading associations...");
        await KanjidicHelper.ComputeKanjiReadings(context.ContextFactory);
    }

    public async Task ImportWordComposition(CliOptions options)
    {
        await WordCompositionImporter.Import(
            context.ContextFactory,
            options.ImportWordCompositionDirectory!,
            options.SplitType,
            options.DryRun);
    }

    public async Task CleanupCompositions(CliOptions options)
    {
        await CompositionCleaner.Cleanup(context.ContextFactory, options.DryRun);
    }

    public async Task AlignCompositions(CliOptions options)
    {
        await CompositionAligner.Align(context.ContextFactory, options.DryRun);
    }

    public async Task BackfillCompositions(CliOptions options)
    {
        await CompositionBackfill.Backfill(context.ContextFactory, options.DryRun, dryRunSample: 12000);
    }

    public async Task ImportPitchAccents(CliOptions options)
    {
        Console.WriteLine("Importing pitch accents...");
        await JmDictHelper.ImportPitchAccents(options.Verbose, context.ContextFactory, options.ImportPitchAccents!);
        Console.WriteLine("Pitch accents imported.");
    }

    public async Task ImportVocabularyOrigin(CliOptions options)
    {
        Console.WriteLine("Importing vocabulary origin...");
        await JmDictHelper.ImportVocabularyOrigin(options.Verbose, context.ContextFactory, options.ImportVocabularyOrigin!);
        Console.WriteLine("Vocabulary origin imported.");
    }

    public async Task SyncJMNedict(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.XmlPath))
        {
            Console.WriteLine("For JMNedict sync, you need to specify -xml path/to/jmdict_dtd.xml");
            return;
        }

        Console.WriteLine("Syncing JMNedict entries with database...");
        var reportPath = options.DryRun ? (options.Output ?? "jmnedict-sync-changes.txt") : null;
        await JmDictHelper.SyncMissingJMNedict(context.ContextFactory, options.XmlPath, options.SyncJMNedict!,
            options.DryRun, reportPath);
        if (!options.DryRun)
            await ParseDataEpochStore.BumpAsync(context.ContextFactory);
        Console.WriteLine("JMNedict sync complete.");
    }

    /// <summary>Returns false when the sync could not start for missing paths.</summary>
    public async Task<bool> SyncJmDict(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.XmlPath) || string.IsNullOrEmpty(options.DictionaryPath) ||
            string.IsNullOrEmpty(options.FuriganaPath))
        {
            Console.WriteLine("For JMDict sync, you need to specify --xml path/to/jmdict_dtd.xml, --dic path/to/jmdict and --furi path/to/JmdictFurigana.json.");
            return false;
        }

        Console.WriteLine("Syncing JMDict entries with database...");
        var reportPath = options.DryRun ? (options.Output ?? "jmdict-sync-changes.txt") : null;
        await JmDictHelper.SyncJmDict(context.ContextFactory, options.XmlPath, options.DictionaryPath, options.FuriganaPath,
            options.DryRun, reportPath, rebuildKanjiTables: !options.SkipKanjiRebuild);
        if (!options.DryRun)
            await ParseDataEpochStore.BumpAsync(context.ContextFactory);
        Console.WriteLine("JMDict sync complete.");
        return true;
    }

    public async Task BuildDerivations(CliOptions options)
    {
        var report = await DerivationBuilder.Build(context.ContextFactory, options.DryRun, options.Output,
                                                   options.DerivationClassifyOutput);
        DerivationBuilder.PrintSummary(report);
    }

    public async Task BuildFormRedundancies()
    {
        var rows = await WordFormRedundancyBuilder.Build(context.ContextFactory);
        Console.WriteLine($"WordFormRedundancies rebuilt: {rows} edges.");
    }

    public async Task CompareJMDict(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.XmlPath) || string.IsNullOrEmpty(options.DictionaryPath) || options.Extra == null)
        {
            Console.WriteLine("Usage : -xml dtdPath -dic oldDictionaryPath -x newDictionaryPath");
            return;
        }

        await JmDictHelper.CompareJMDicts(options.XmlPath, options.DictionaryPath, options.Extra);
    }

    public async Task ApplyMigrations()
    {
        Console.WriteLine("Applying migrations to the Jiten database.");
        await using var jitenContext = new JitenDbContext(context.DbOptions);
        // Table-rewriting migrations (e.g. int -> bigint) far exceed the 30s Npgsql default
        jitenContext.Database.SetCommandTimeout(0);
        await jitenContext.Database.MigrateAsync();
        Console.WriteLine("Migrations applied to the Jiten database.");

        Console.WriteLine("Applying migrations to the User database.");
        var connectionString = context.Configuration.GetConnectionString("JitenDatabase");
        var userOptionsBuilder = new DbContextOptionsBuilder<UserDbContext>();
        userOptionsBuilder.UseNpgsql(connectionString, o => { o.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery); });
        await using var userContext = new UserDbContext(userOptionsBuilder.Options);
        userContext.Database.SetCommandTimeout(0);
        await userContext.Database.MigrateAsync();
        Console.WriteLine("Migrations applied to the User database.");
    }
}
