using System.Collections.Concurrent;
using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser;
using Jiten.Parser.Data.Redis;
using Jiten.Parser.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using StackExchange.Redis;

namespace Jiten.Tests;

/// <summary>Swaps the parser's process-wide caches, so it must not run beside other parser tests.</summary>
[CollectionDefinition(nameof(DictionaryLoadFailureTests), DisableParallelization = true)]
public class DictionaryLoadFailureCollection;

[Collection(nameof(DictionaryLoadFailureTests))]
public class DictionaryLoadFailureTests : IAsyncLifetime
{
    private const string Sentence = "水しか飲まない";
    private const int ShikaParticle = 1005460;
    private const int NomuVerb = 1169870;

    private readonly IConfiguration _configuration = new ConfigurationBuilder()
                                                     .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                                                     .AddJsonFile("sharedsettings.json", optional: false)
                                                     .AddEnvironmentVariables()
                                                     .Build();

    private readonly RecordingDeckWordCache _deckWords = new();
    private IDbContextFactory<JitenDbContext> _contextFactory = null!;
    private ParserRuntimeSnapshot _runtime = null!;
    private IJmDictCache _realJmDict = null!;
    private IDeckWordCache _realDeckWords = null!;

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<JitenDbContext>().UseNpgsql(_configuration.GetConnectionString("JitenDatabase"));
        _contextFactory = new PooledDbContextFactory<JitenDbContext>(options.Options);
        _runtime = await Jiten.Parser.Parser.GetRuntimeSnapshotAsync(_contextFactory);
        _realJmDict = _runtime.JmDictCache;
        _realDeckWords = _runtime.DeckWordCache;
        _runtime.DeckWordCache = _deckWords;
    }

    public Task DisposeAsync()
    {
        _runtime.JmDictCache = _realJmDict;
        _runtime.DeckWordCache = _realDeckWords;
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(ShikaParticle, "しか")]
    [InlineData(NomuVerb, "飲まない")]
    public async Task WordWhoseLoadFailsOnceStillResolves(int wordId, string surface)
    {
        _runtime.JmDictCache = new FailingJmDictCache(_realJmDict, wordId, failures: 1);

        var words = await Jiten.Parser.Parser.ParseText(_contextFactory, Sentence);

        words.Should().ContainSingle(w => w.OriginalText == surface).Which.WordId.Should().Be(wordId);
        _deckWords.Written.Should().ContainSingle(e => e.Key.Text == surface).Which.Value.Should().Be(wordId);
    }

    [Theory]
    [InlineData(ShikaParticle, "しか")]
    [InlineData(NomuVerb, "飲まない")]
    public async Task PersistentLoadFailureFailsTheParseAndCachesNothingForTheWord(int wordId, string surface)
    {
        _runtime.JmDictCache = new FailingJmDictCache(_realJmDict, wordId, failures: int.MaxValue);

        var parse = () => Jiten.Parser.Parser.ParseText(_contextFactory, Sentence);

        await parse.Should().ThrowAsync<DictionaryLoadException>();
        _deckWords.Written.Keys.Should().NotContain(k => k.Text == surface);
    }

    [Fact]
    public async Task APersistentFailureStopsTheWordsStillQueued()
    {
        const string kanji = "水火木金土山川空海雨雪風花草森林石岩砂道町村国家店駅車船馬牛犬猫鳥魚虫米麦茶酒肉"
                             + "卵塩油糸布紙本絵字歌声音色形光影夜朝昼春夏秋冬年月日週秒父母兄姉弟妹子孫友敵王神仏鬼"
                             + "頭顔目耳鼻口歯首肩腕手指胸腹背腰足骨血心夢愛恋涙汗息力技術剣弓矢盾鎧旗門窓壁床柱橋塔城寺"
                             + "島湖池沼谷丘崖滝泉星雲霧氷霜雷虹煙炎灰炭鉄銅銀鉛玉鏡鐘笛鼓琴筆墨机椅箱袋皿鍋釜鎌斧鍵";
        var failing = new FailingJmDictCache(_realJmDict, failingWordId: null, failures: int.MaxValue);
        _runtime.JmDictCache = failing;

        var parse = () => Jiten.Parser.Parser.ParseText(_contextFactory, string.Join("。", kanji.ToCharArray()));

        await parse.Should().ThrowAsync<DictionaryLoadException>();
        failing.Calls.Should().BeInRange(1, 300, "100 words run at once and each load gets 3 attempts");
        _deckWords.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingADatabaseSlotIsAFailureNotAPartialResult()
    {
        const int idAbsentFromRedis = -1;
        var cache = new RedisJmDictCache(_configuration, _contextFactory);
        var slotWait = RedisJmDictCache.DbSlotWait;
        int held = 0;
        try
        {
            RedisJmDictCache.DbSlotWait = TimeSpan.FromMilliseconds(200);
            for (; held < 10; held++)
                await RedisJmDictCache.DbSemaphore.WaitAsync();

            var load = () => cache.GetWordsAsync([idAbsentFromRedis]);

            await load.Should().ThrowAsync<TimeoutException>();
        }
        finally
        {
            RedisJmDictCache.DbSlotWait = slotWait;
            if (held > 0) RedisJmDictCache.DbSemaphore.Release(held);
        }
    }

    private sealed class FailingJmDictCache(IJmDictCache inner, int? failingWordId, int failures) : IJmDictCache
    {
        private int _failuresLeft = failures;
        private int _calls;

        public int Calls => _calls;

        public Task<Dictionary<int, JmDictWord>> GetWordsAsync(IEnumerable<int> wordIds)
        {
            var ids = wordIds.ToList();
            Interlocked.Increment(ref _calls);
            if ((failingWordId is not { } id || ids.Contains(id)) && Interlocked.Decrement(ref _failuresLeft) >= 0)
                throw new TimeoutException("Simulated dictionary timeout");
            return inner.GetWordsAsync(ids);
        }

        public Task<JmDictWord?> GetWordAsync(int wordId) => inner.GetWordAsync(wordId);
        public Task<bool> SetWordAsync(int wordId, JmDictWord word) => inner.SetWordAsync(wordId, word);
        public Task<bool> SetWordsAsync(Dictionary<int, JmDictWord> words) => inner.SetWordsAsync(words);
        public Task<bool> IsCacheInitializedAsync() => inner.IsCacheInitializedAsync();
        public Task SetCacheInitializedAsync() => inner.SetCacheInitializedAsync();
    }

    private sealed class RecordingDeckWordCache : IDeckWordCache
    {
        public ConcurrentDictionary<DeckWordCacheKey, int> Written { get; } = new();

        public Task<DeckWord?> GetAsync(DeckWordCacheKey key) => Task.FromResult<DeckWord?>(null);

        public Task<Dictionary<DeckWordCacheKey, DeckWord?>> GetManyAsync(IReadOnlyList<DeckWordCacheKey> keys) =>
            Task.FromResult(keys.Distinct().ToDictionary(k => k, _ => (DeckWord?)null));

        public Task SetAsync(DeckWordCacheKey key, DeckWord word, CommandFlags flags = CommandFlags.None)
        {
            Written[key] = word.WordId;
            return Task.CompletedTask;
        }

        public Task SetManyAsync(IReadOnlyList<(DeckWordCacheKey key, DeckWord word)> entries, CommandFlags flags = CommandFlags.None)
        {
            foreach (var (key, word) in entries)
                Written[key] = word.WordId;
            return Task.CompletedTask;
        }
    }
}
