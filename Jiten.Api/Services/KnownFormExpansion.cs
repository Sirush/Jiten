using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>Must mirror the expansion in <c>CoverageComputeService.CreateKnownWordsTempTablesAsync</c>: an in-process consumer that has to agree with stored coverage reads the forms a known form covers from here.</summary>
public sealed class KnownFormExpansion
{
    private readonly IWordFormSiblingCache _siblings;
    private readonly IDerivationLinkCache _derivations;
    private readonly HashSet<DerivationCategory> _categories;
    private readonly HashSet<(int WordId, byte ReadingIndex)> _kanjiForms = [];
    private readonly Dictionary<int, List<byte>> _kanaIndexesByWord = new();

    private KnownFormExpansion(IWordFormSiblingCache siblings, IDerivationLinkCache derivations, HashSet<DerivationCategory> categories)
    {
        _siblings = siblings;
        _derivations = derivations;
        _categories = categories;
    }

    public bool HasDerivations => _categories.Count > 0 && !_derivations.IsEmpty;

    public static async Task<KnownFormExpansion> LoadAsync(
        JitenDbContext jiten, IWordFormSiblingCache siblings, IDerivationLinkCache derivations,
        IReadOnlyCollection<int> cardWordIds, short[] derivationCategoryIds, CancellationToken ct = default)
    {
        var expansion = new KnownFormExpansion(
            siblings, derivations, derivationCategoryIds.Select(id => (DerivationCategory)id).ToHashSet());

        if (cardWordIds.Count == 0)
            return expansion;

        var forms = await jiten.WordForms.AsNoTracking()
                               .Where(f => cardWordIds.Contains(f.WordId))
                               .Select(f => new { f.WordId, f.ReadingIndex, f.FormType })
                               .ToListAsync(ct);

        foreach (var form in forms)
        {
            if (form.FormType == JmDictFormType.KanjiForm)
            {
                expansion._kanjiForms.Add((form.WordId, (byte)form.ReadingIndex));
            }
            else if (form.FormType == JmDictFormType.KanaForm)
            {
                if (!expansion._kanaIndexesByWord.TryGetValue(form.WordId, out var indexes))
                    expansion._kanaIndexesByWord[form.WordId] = indexes = [];
                indexes.Add((byte)form.ReadingIndex);
            }
        }

        return expansion;
    }

    /// <summary>Forms of the same word a card on <paramref name="form"/> covers: every kana form of a kanji card, and the redundancy siblings that have no card of their own.</summary>
    public IReadOnlyCollection<(int WordId, byte ReadingIndex)> SiblingsCoveredBy(
        (int WordId, byte ReadingIndex) form, IReadOnlySet<(int WordId, byte ReadingIndex)> cardedForms)
    {
        HashSet<(int WordId, byte ReadingIndex)>? covered = null;

        if (_kanjiForms.Contains(form) && _kanaIndexesByWord.TryGetValue(form.WordId, out var kanaIndexes))
            foreach (var kanaIndex in kanaIndexes)
                (covered ??= []).Add((form.WordId, kanaIndex));

        if (_siblings.GetKanaIndexesForKanji(form.WordId, form.ReadingIndex) is { } redundant)
            foreach (var target in redundant)
                if (!cardedForms.Contains((form.WordId, target)))
                    (covered ??= []).Add((form.WordId, target));

        covered?.Remove(form);
        return covered ?? (IReadOnlyCollection<(int WordId, byte ReadingIndex)>)[];
    }

    /// <summary>Forms the enabled derivation families make known from <paramref name="form"/>; a carded form still conducts but is never covered.</summary>
    public IEnumerable<(int WordId, byte ReadingIndex)> DerivationsCoveredBy(
        (int WordId, byte ReadingIndex) form, IReadOnlySet<(int WordId, byte ReadingIndex)> cardedForms)
    {
        if (!HasDerivations)
            yield break;

        foreach (var cover in _derivations.GetCoveredKeys(form.WordId, form.ReadingIndex, _categories))
            if (!cardedForms.Contains((cover.WordId, cover.ReadingIndex)))
                yield return (cover.WordId, cover.ReadingIndex);
    }
}
