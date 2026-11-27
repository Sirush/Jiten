using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Core.Data.JMDict;

public static class KanjiStrokeExporter
{
    public record ExportedVariant(string Name, List<string> Paths, List<string> StrokeTypes);

    public record ExportedKanji(string Character, List<string> Paths, List<string> StrokeTypes, List<ExportedVariant> Variants);

    private static readonly JsonSerializerOptions JsonOptions = new()
                                                                {
                                                                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                                                                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                                                                };

    public static async Task<int> Export(IDbContextFactory<JitenDbContext> contextFactory, string path, string? characters)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var wanted = string.IsNullOrWhiteSpace(characters) ? null : characters.EnumerateRunes().Select(r => r.ToString()).Distinct().ToList();

        var strokes = await context.KanjiStrokes.AsNoTracking()
                                   .Where(s => wanted == null || wanted.Contains(s.Character))
                                   .Select(s => new { s.Character, s.Paths, s.StrokeTypes })
                                   .ToListAsync();
        var variants = (await context.KanjiStrokeVariants.AsNoTracking()
                                     .Where(v => wanted == null || wanted.Contains(v.Character))
                                     .ToListAsync())
                       .ToLookup(v => v.Character);

        var exported = strokes.OrderBy(s => s.Character, StringComparer.Ordinal)
                              .Select(s => new ExportedKanji(s.Character, s.Paths, s.StrokeTypes,
                                                             variants[s.Character].OrderBy(v => v.Variant, StringComparer.Ordinal)
                                                                                  .Select(v => new ExportedVariant(v.Variant, v.Paths, v.StrokeTypes))
                                                                                  .ToList()))
                              .ToList();

        await using var file = File.Create(path);
        await JsonSerializer.SerializeAsync(file, exported, JsonOptions);
        return exported.Count;
    }
}
