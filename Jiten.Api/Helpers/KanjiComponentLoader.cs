using Jiten.Api.Dtos;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

public static class KanjiComponentLoader
{
    /// <summary>Kanji without component data are left out.</summary>
    public static async Task<Dictionary<string, (List<KanjiComponentDto> Components, KanjiNestedRadicalDto? NestedRadical)>> LoadAsync(
        JitenDbContext context, IKanjiDeckResolver kanjiDeckResolver, IReadOnlyCollection<string> characters)
    {
        var result = new Dictionary<string, (List<KanjiComponentDto>, KanjiNestedRadicalDto?)>();
        if (characters.Count == 0)
            return result;

        var trees = (await context.KanjiComponents
                                  .AsNoTracking()
                                  .Where(c => characters.Contains(c.KanjiCharacter))
                                  .OrderBy(c => c.KanjiCharacter)
                                  .ThenBy(c => c.NodeIndex)
                                  .ToListAsync())
                    .GroupBy(c => c.KanjiCharacter)
                    .ToDictionary(g => g.Key, g => g.ToList());
        if (trees.Count == 0)
            return result;

        var shownByKanji = new Dictionary<string, (List<KanjiComponent> Nodes, KanjiComponent? NestedRadical)>();
        foreach (var (character, tree) in trees)
        {
            var nodes = tree.Where(n => n.ParentIndex == null).DistinctBy(n => n.Component).ToList();
            var nestedRadical = nodes.Any(n => n.IsRadical) ? null : tree.FirstOrDefault(n => n.IsRadical && n.ParentIndex != null);
            shownByKanji[character] = (nodes, nestedRadical);
        }

        var candidates = shownByKanji.Values
                                     .SelectMany(s => s.NestedRadical == null ? s.Nodes : s.Nodes.Append(s.NestedRadical))
                                     .SelectMany(n => n.Original != null ? new[] { n.Component, n.Original } : [n.Component])
                                     .Distinct()
                                     .ToList();
        var meanings = (await kanjiDeckResolver.Describe(candidates)).ToDictionary(k => k.Key, k => k.Value.Meanings.FirstOrDefault());

        string? LinkFor(KanjiComponent n) =>
            meanings.ContainsKey(n.Component) ? n.Component
            : n.Original != null && meanings.ContainsKey(n.Original) ? n.Original
            : null;

        string? MeaningFor(KanjiComponent n, string? link)
        {
            var meaning = link != null ? meanings[link] : null;
            if (meaning == null || !KanjiMeanings.IsNote(meaning))
                return meaning;
            if (n.Original != null && n.Original != link && meanings.GetValueOrDefault(n.Original) is { } original && !KanjiMeanings.IsNote(original))
                return original;
            return KanjiMeanings.RadicalLabel(meaning);
        }

        foreach (var (character, (nodes, nestedRadical)) in shownByKanji)
        {
            var components = nodes.Select(n =>
                                  {
                                      var link = LinkFor(n);
                                      return new KanjiComponentDto
                                             {
                                                 Character = n.Component, Original = n.Original, LinkCharacter = link,
                                                 Meaning = MeaningFor(n, link), IsRadical = n.IsRadical, IsPhonetic = n.IsPhonetic
                                             };
                                  })
                                  .ToList();

            if (nestedRadical == null)
            {
                result[character] = (components, null);
                continue;
            }

            var tree = trees[character];
            var top = nestedRadical;
            while (top.ParentIndex != null)
                top = tree[top.ParentIndex.Value];

            var radicalLink = LinkFor(nestedRadical);
            result[character] = (components, new KanjiNestedRadicalDto
                                             {
                                                 Character = nestedRadical.Component, Original = nestedRadical.Original, LinkCharacter = radicalLink,
                                                 Meaning = MeaningFor(nestedRadical, radicalLink), Inside = top.Component
                                             });
        }

        return result;
    }
}
