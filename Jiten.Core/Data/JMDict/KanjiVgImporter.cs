using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Core.Data.JMDict;

public static partial class KanjiVgImporter
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XNamespace Kvg = "http://kanjivg.tagaini.net";

    public record ParsedKanji(KanjiStrokes Strokes, List<KanjiComponent> Components);

    public record KanjiVgFile(string Character, string? Variant);

    public static async Task<bool> Import(IDbContextFactory<JitenDbContext> contextFactory, string zipPath)
    {
        Console.WriteLine("Parsing KanjiVG archive...");
        var parsed = new List<ParsedKanji>();
        var variants = new List<KanjiStrokeVariant>();
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                var file = ParseFileName(entry.Name);
                if (file == null)
                    continue;

                await using var stream = entry.Open();
                if (file.Variant == null)
                    parsed.Add(Parse(file.Character, stream));
                else
                    variants.Add(ParseVariant(file.Character, file.Variant, stream));
            }
        }

        var strokes = parsed.Select(p => p.Strokes).ToList();
        var components = parsed.SelectMany(p => p.Components).ToList();
        Console.WriteLine($"Parsed {strokes.Count} kanji with {components.Count} component nodes and {variants.Count} variants.");

        if (variants.Count == 0)
            Console.WriteLine("WARNING: no variant files in this archive. The KanjiVG \"main\" release leaves them out; import the \"all\" release.");

        var unknownSuffixes = variants.Select(v => v.Variant).Distinct().Where(v => !IsKnownVariantSuffix(v)).Order().ToList();
        if (unknownSuffixes.Count > 0)
            Console.WriteLine($"WARNING: variant suffixes not seen before: {string.Join(", ", unknownSuffixes)}");

        await using var context = await contextFactory.CreateDbContextAsync();

        await context.Database.ExecuteSqlRawAsync("TRUNCATE TABLE jmdict.\"KanjiStrokes\"");
        await context.Database.ExecuteSqlRawAsync("TRUNCATE TABLE jmdict.\"KanjiComponents\"");
        await context.Database.ExecuteSqlRawAsync("TRUNCATE TABLE jmdict.\"KanjiStrokeVariants\"");

        await InsertInBatches(context, strokes);
        await InsertInBatches(context, components);
        await InsertInBatches(context, variants);

        Console.WriteLine("KanjiVG import complete.");
        await KanjiOrderCalculator.Run(contextFactory);
        await KanjiAnchorWordFile.Import(contextFactory);
        return true;
    }

    private static async Task InsertInBatches<T>(JitenDbContext context, List<T> rows) where T : class
    {
        const int batchSize = 1000;
        for (int i = 0; i < rows.Count; i += batchSize)
        {
            context.Set<T>().AddRange(rows.Skip(i).Take(batchSize));
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
        }
    }

    public static KanjiVgFile? ParseFileName(string fileName)
    {
        var match = FileStem().Match(Path.GetFileNameWithoutExtension(fileName));
        if (!match.Success)
            return null;

        var codePoint = int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (!IsIdeograph(codePoint))
            return null;

        return new KanjiVgFile(char.ConvertFromUtf32(codePoint), match.Groups[2].Success ? match.Groups[2].Value : null);
    }

    public static bool IsKnownVariantSuffix(string suffix) => KnownVariantSuffix().IsMatch(suffix);

    [GeneratedRegex(@"^([0-9a-fA-F]{5})(?:-([A-Za-z0-9]+))?$")]
    private static partial Regex FileStem();

    /// <summary>KanjiVG suffixes chain several markers, e.g. KaishoVt6HzFstRiLe.</summary>
    [GeneratedRegex(@"^(?:Kaisho|Hyougai|Jinmei|Insatsu|NoDot|RiLe|LeRi|(?:Hz|Vt|Md|Mid|Dg|Le|Ten)(?:Fst|Lst|\d+))+$")]
    private static partial Regex KnownVariantSuffix();

    public static ParsedKanji Parse(string character, Stream svg)
    {
        var strokeGroup = LoadStrokeGroup(svg, out var numberGroup);

        var components = new List<KanjiComponent>();
        var strokeComponents = new List<short>();
        var root = strokeGroup.Element(Svg + "g");
        if (root != null)
            CollectComponents(character, root, null, components, strokeComponents);

        var paths = strokeGroup.Descendants(Svg + "path").ToList();
        var strokes = new KanjiStrokes
                      {
                          Character = character,
                          Paths = paths.Select(PathData).ToList(),
                          StrokeTypes = paths.Select(StrokeType).ToList(),
                          StrokeComponents = strokeComponents.Count == paths.Count ? strokeComponents : paths.Select(_ => (short)-1).ToList(),
                          NumberPositions = numberGroup == null ? [] : ParseNumberPositions(numberGroup)
                      };

        return new ParsedKanji(strokes, components);
    }

    public static KanjiStrokeVariant ParseVariant(string character, string variant, Stream svg)
    {
        var paths = LoadStrokeGroup(svg, out _).Descendants(Svg + "path").ToList();
        return new KanjiStrokeVariant
               {
                   Character = character, Variant = variant, Paths = paths.Select(PathData).ToList(), StrokeTypes = paths.Select(StrokeType).ToList()
               };
    }

    private static XElement LoadStrokeGroup(Stream svg, out XElement? numberGroup)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null };
        using var reader = XmlReader.Create(svg, settings);
        var groups = XDocument.Load(reader).Descendants(Svg + "g").ToList();
        numberGroup = groups.FirstOrDefault(g => GroupIdStartsWith(g, "kvg:StrokeNumbers_"));
        return groups.First(g => GroupIdStartsWith(g, "kvg:StrokePaths_"));
    }

    private static string PathData(XElement path) => (string)path.Attribute("d")!;

    private static string StrokeType(XElement path) => (string?)path.Attribute(Kvg + "type") ?? "";

    private static void CollectComponents(string character, XElement group, short? nodeIndex, List<KanjiComponent> components,
                                          List<short> strokeComponents)
    {
        foreach (var child in group.Elements())
        {
            if (child.Name == Svg + "path")
            {
                strokeComponents.Add(nodeIndex ?? -1);
            }
            else if (child.Name == Svg + "g")
            {
                var node = ToComponent(character, child, nodeIndex, components);
                CollectComponents(character, child, node?.NodeIndex ?? nodeIndex, components, strokeComponents);
            }
        }
    }

    private static KanjiComponent? ToComponent(string character, XElement group, short? parentIndex, List<KanjiComponent> components)
    {
        var phonetic = (string?)group.Attribute(Kvg + "phon");
        var element = (string?)group.Attribute(Kvg + "element") ?? (IsSingleCodePoint(phonetic) ? phonetic : null);
        if (element == null)
            return null;

        var radical = (string?)group.Attribute(Kvg + "radical");
        var isRadical = radical is "general" or "tradit";
        var isPhonetic = phonetic != null;

        if ((string?)group.Attribute(Kvg + "part") is { } part && part != "1")
        {
            var first = components.LastOrDefault(c => c.Component == element);
            if (first != null)
            {
                first.IsRadical |= isRadical;
                first.IsPhonetic |= isPhonetic;
                if (Depth(parentIndex, components) < Depth(first.ParentIndex, components))
                    first.ParentIndex = parentIndex;
                return first;
            }
        }

        var component = new KanjiComponent
                        {
                            KanjiCharacter = character, NodeIndex = (short)components.Count, ParentIndex = parentIndex, Component = element,
                            Original = (string?)group.Attribute(Kvg + "original"), IsRadical = isRadical, IsPhonetic = isPhonetic
                        };
        components.Add(component);
        return component;
    }

    private static int Depth(short? nodeIndex, List<KanjiComponent> components)
    {
        var depth = 0;
        for (var index = nodeIndex; index != null; index = components[index.Value].ParentIndex)
            depth++;
        return depth;
    }

    private static List<float> ParseNumberPositions(XElement numberGroup)
    {
        var positions = new List<float>();
        foreach (var text in numberGroup.Elements(Svg + "text"))
        {
            // transform="matrix(1 0 0 1 x y)"
            var transform = ((string?)text.Attribute("transform") ?? "").Replace("matrix(", "").TrimEnd(')');
            var parts = transform.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 6)
                continue;

            positions.Add(float.Parse(parts[4], CultureInfo.InvariantCulture));
            positions.Add(float.Parse(parts[5], CultureInfo.InvariantCulture));
        }

        return positions;
    }

    private static bool GroupIdStartsWith(XElement group, string prefix) =>
        ((string?)group.Attribute("id"))?.StartsWith(prefix, StringComparison.Ordinal) == true;

    private static bool IsSingleCodePoint(string? value) =>
        value != null && (value.Length == 1 || (value.Length == 2 && char.IsSurrogatePair(value[0], value[1])));

    private static bool IsIdeograph(int codePoint) =>
        codePoint is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF;
}
