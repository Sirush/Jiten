using Jiten.Api.Dtos;

namespace Jiten.Api.Services;

/// <param name="Tracked">The kanji has a card that has not reached the gate's tier yet, so nothing is left to inject for it.</param>
/// <param name="Words">The first locked words that need the kanji, in the order they were scanned.</param>
public sealed record GateKanji(string Character, bool Tracked, List<long> Words)
{
    public const int WordSampleSize = 3;

    public int WordCount { get; set; }
}

/// <summary>Collects the kanji that lock the words it is given, in the order they are first needed.</summary>
public sealed class KanjiGateScan(KanjiGateFilter gate)
{
    private readonly Dictionary<ushort, GateKanji> _byId = new();

    public List<GateKanji> Kanji { get; } = [];

    public int LockedWords { get; private set; }

    /// <summary>Kanji without a card: the ones the gate adds to the new kanji.</summary>
    public int Missing { get; private set; }

    public void Add(long wordKey)
    {
        var locked = false;
        foreach (var id in gate.Map.KanjiOf(wordKey))
        {
            if (gate.Passed(id)) continue;

            locked = true;
            if (!_byId.TryGetValue(id, out var entry))
            {
                entry = new GateKanji(gate.Map.Characters[id], gate.Tracked(id), []);
                _byId[id] = entry;
                Kanji.Add(entry);
                if (!entry.Tracked) Missing++;
            }

            entry.WordCount++;
            if (entry.Words.Count < GateKanji.WordSampleSize)
                entry.Words.Add(wordKey);
        }

        if (locked) LockedWords++;
    }
}

/// <summary>One user's kanji gate: a new word is locked while any of its kanji has not passed.</summary>
public sealed class KanjiGateFilter
{
    private readonly bool[] _passed;
    private readonly bool[] _tracked;

    public KanjiGateFilter(WordKanjiMap map, IEnumerable<string> passed, IEnumerable<string> tracked)
    {
        Map = map;
        _passed = Flags(map, passed);
        _tracked = Flags(map, tracked);
    }

    public WordKanjiMap Map { get; }

    public bool Passed(ushort kanjiId) => _passed[kanjiId];

    public bool Tracked(ushort kanjiId) => _tracked[kanjiId];

    /// <summary>The kanji has a card that has not reached the gate's tier.</summary>
    public bool Learning(ushort kanjiId) => _tracked[kanjiId] && !_passed[kanjiId];

    public bool Locks(long wordKey)
    {
        foreach (var id in Map.KanjiOf(wordKey))
            if (!_passed[id]) return true;
        return false;
    }

    private static bool[] Flags(WordKanjiMap map, IEnumerable<string> characters)
    {
        var flags = new bool[map.Characters.Count];
        foreach (var character in characters)
            if (map.TryGetId(character, out var id))
                flags[id] = true;
        return flags;
    }
}

public interface IKanjiGateService
{
    /// <summary>Null while the gate is off, which includes kanji study being off.</summary>
    Task<KanjiGateFilter?> ForUser(string userId, StudySettingsDto settings);
}

public sealed class KanjiGateService(IWordKanjiCache wordKanji, IKanjiKnowledgeService kanjiKnowledge) : IKanjiGateService
{
    public static KanjiGate Effective(StudySettingsDto settings)
        => settings.KanjiStudyEnabled == true ? settings.KanjiGate ?? KanjiGate.Off : KanjiGate.Off;

    public async Task<KanjiGateFilter?> ForUser(string userId, StudySettingsDto settings)
    {
        var gate = Effective(settings);
        if (gate == KanjiGate.Off) return null;

        return new KanjiGateFilter(await wordKanji.GetAsync(), await kanjiKnowledge.GetGatePassedKanji(userId, gate),
                                   await kanjiKnowledge.GetTrackedKanji(userId));
    }
}
