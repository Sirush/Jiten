using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Core.Services;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Jiten.Parser.Tests.Integration;

/// <summary>
/// Learning roadmaps (Jiten+). Seeds a small catalogue where deck readability is controlled precisely: word 1
/// is the "known filler" that carries coverage, and the remaining words are what each deck can teach.
/// </summary>
public class RoadmapTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private const int KnownFillerWordId = 1;
    private readonly Dictionary<string, int> _deckIds = new();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        await ResetBilling();
        await ClearRoadmaps();
        await SeedCatalogue();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- Seeding ------------------------------------------------------------

    private async Task ResetBilling()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserPromoCredits.RemoveRange(userDb.UserPromoCredits);
        userDb.PromoCodes.RemoveRange(userDb.PromoCodes);
        foreach (var user in await userDb.Users.ToListAsync())
        {
            user.StripeSubscriptionActive = false;
            user.IsLifetime = false;
            user.AdminPremiumOverride = false;
        }

        await userDb.SaveChangesAsync();

        var jitenPlus = scope.ServiceProvider.GetRequiredService<IJitenPlusService>();
        foreach (var id in new[] { TestUsers.UserA, TestUsers.UserB, TestUsers.Admin })
            jitenPlus.InvalidateTier(id);
    }

    private async Task ClearRoadmaps()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserRoadmaps.RemoveRange(userDb.UserRoadmaps);
        userDb.FsrsCards.RemoveRange(userDb.FsrsCards);
        userDb.FsrsCardArchives.RemoveRange(userDb.FsrsCardArchives);
        userDb.UserReviewDailies.RemoveRange(userDb.UserReviewDailies);
        userDb.UserDeckPreferences.RemoveRange(userDb.UserDeckPreferences);
        userDb.UserCoverageChunks.RemoveRange(userDb.UserCoverageChunks);
        await userDb.SaveChangesAsync();
    }

    /// <summary>
    /// Every deck is 9,000 occurrences of the known filler plus its own teachable words, so each sits far
    /// above a 90% comprehension floor once the filler is known and readability is never accidentally the
    /// variable. Sizes clear <see cref="RoadmapDataLoader.MinDeckWordCount"/>, which excludes stub decks.
    /// </summary>
    private async Task SeedCatalogue()
    {
        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        await jitenDb.DeckWords.ExecuteDeleteAsync();
        await jitenDb.WordForms.ExecuteDeleteAsync();
        await jitenDb.JMDictWords.ExecuteDeleteAsync();

        for (var i = 1; i <= 40; i++)
        {
            jitenDb.JMDictWords.Add(new JmDictWord { WordId = i, PartsOfSpeech = ["noun"] });
            jitenDb.WordForms.Add(new JmDictWordForm
            {
                WordId = i, ReadingIndex = 0, Text = $"語{i}", RubyText = $"ご{i}",
                FormType = JmDictFormType.KanaForm
            });
        }

        await jitenDb.SaveChangesAsync();

        // "teaches1" is deliberately the weakest option; "teaches3" the strongest.
        await AddDeck(jitenDb, "teaches1", MediaType.Anime, 2.0f, [10]);
        await AddDeck(jitenDb, "teaches2", MediaType.Anime, 2.5f, [11, 12]);
        await AddDeck(jitenDb, "teaches3", MediaType.Anime, 3.0f, [13, 14, 15]);
        await AddDeck(jitenDb, "novel", MediaType.Novel, 4.5f, [20, 21]);
        await AddDeck(jitenDb, "adult", MediaType.Anime, 2.0f, [30, 31], Genre.AdultOnly);

        // Unreadable without more vocabulary: the filler is only a third of it.
        await AddDeck(jitenDb, "hard", MediaType.Anime, 5.0f, [], hardWords: [35, 36, 37]);
    }

    private async Task AddDeck(JitenDbContext db, string key, MediaType mediaType, float difficulty,
                               int[] teachableWords, Genre? genre = null, int[]? hardWords = null)
    {
        var deck = new Deck
        {
            OriginalTitle = key,
            MediaType = mediaType,
            Difficulty = difficulty,
            DifficultyOverride = -1,
            ReleaseDate = new DateOnly(2020, 1, 1),
            CharacterCount = 1000
        };

        if (genre.HasValue)
            deck.DeckGenres = new List<DeckGenre> { new() { Genre = genre.Value } };

        db.Decks.Add(deck);
        await db.SaveChangesAsync();
        _deckIds[key] = deck.DeckId;

        var words = new List<DeckWord>();
        var fillerOccurrences = hardWords is { Length: > 0 } ? 3000 : 9000;

        words.Add(new DeckWord { Deck = deck, WordId = KnownFillerWordId, ReadingIndex = 0, Occurrences = fillerOccurrences });

        foreach (var wordId in teachableWords)
            words.Add(new DeckWord { Deck = deck, WordId = wordId, ReadingIndex = 0, Occurrences = 100 });

        foreach (var wordId in hardWords ?? [])
            words.Add(new DeckWord { Deck = deck, WordId = wordId, ReadingIndex = 0, Occurrences = 2000 });

        db.DeckWords.AddRange(words);

        var total = words.Sum(w => w.Occurrences);
        deck.WordCount = total;
        deck.UniqueWordCount = words.Count;
        await db.SaveChangesAsync();
    }

    /// <summary>Marks the filler word mature so every normal deck clears the comprehension floor.</summary>
    private async Task GiveKnownVocabulary(string userId, params int[] extraWordIds)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        foreach (var wordId in new[] { KnownFillerWordId }.Concat(extraWordIds))
        {
            userDb.FsrsCards.Add(new FsrsCard
            {
                UserId = userId,
                WordId = wordId,
                ReadingIndex = 0,
                State = FsrsState.Mastered,
                Due = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow
            });
        }

        await userDb.SaveChangesAsync();
    }

    private async Task SetDeckStatus(string userId, int deckId, DeckStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserDeckPreferences.Add(new UserDeckPreference { UserId = userId, DeckId = deckId, Status = status });
        await userDb.SaveChangesAsync();
    }

    private async Task MakeFull(string userId)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var user = await userDb.Users.FirstAsync(u => u.Id == userId);
        user.AdminPremiumOverride = true;
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IJitenPlusService>().InvalidateTier(userId);
    }

    private async Task MakeTrial(string userId)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var code = new PromoCode
        {
            Code = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), DurationDays = 5, GrantsFullTier = false
        };
        userDb.PromoCodes.Add(code);
        await userDb.SaveChangesAsync();
        userDb.UserPromoCredits.Add(new UserPromoCredit
        {
            UserId = userId, PromoCodeId = code.CodeId, GrantsFullTier = false,
            RemainingDays = 5, GrantedAt = DateTime.UtcNow
        });
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IJitenPlusService>().InvalidateTier(userId);
    }

    // ---- Request helpers ----------------------------------------------------

    private object Definition(object? overrides = null)
    {
        var json = JsonSerializer.Serialize(new
        {
            mediaTypes = Array.Empty<int>(),
            comprehensionFloor = 0.90,
            acquisitionThreshold = 5,
            steps = 3,
            preference = "volume",
            candidateMode = "catalogwide",
            contentSimilarity = 0.0
        });

        var baseline = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

        if (overrides is not null)
        {
            var extra = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(overrides))!;
            foreach (var (key, value) in extra)
                baseline[key] = value;
        }

        return baseline;
    }

    private async Task<long> CreateOk(string userId, object? definitionOverrides = null,
                                      string mode = "discovery", int? goalDeckId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps")
                      .WithUser(userId)
                      .WithJsonContent(new
                      {
                          name = "Test roadmap",
                          mode,
                          goalDeckId,
                          definition = Definition(definitionOverrides)
                      });

        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<JsonElement>();
        return dto.GetProperty("id").GetInt64();
    }

    private async Task RunGeneration(long roadmapId)
    {
        using var scope = factory.Services.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<RoadmapJob>();
        await job.Generate(roadmapId);
    }

    private async Task<JsonElement> GetRoadmap(long id, string userId)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/roadmaps/{id}").WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<int> StepDeckIds(JsonElement roadmap) =>
        roadmap.GetProperty("payload").GetProperty("steps").EnumerateArray()
               .Select(s => s.GetProperty("deckId").GetInt32())
               .ToList();

    // ---- Tier gating --------------------------------------------------------

    [Fact]
    public async Task Create_WithoutJitenPlus_Returns403()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps")
                      .WithUser(TestUsers.UserA)
                      .WithJsonContent(new { name = "Nope", mode = "discovery", definition = Definition() });

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Create_OnTrial_IsAllowed()
    {
        await MakeTrial(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA);

        id.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task LapsedUser_CanListAndDelete_ButNotCreateOrEdit()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        var id = await CreateOk(TestUsers.UserA);
        await RunGeneration(id);

        await ResetBilling();   // subscription lapses

        var list = await _client.SendAsync(
                       new HttpRequestMessage(HttpMethod.Get, "/api/roadmaps").WithUser(TestUsers.UserA));
        list.StatusCode.Should().Be(HttpStatusCode.OK);

        var read = await _client.SendAsync(
                       new HttpRequestMessage(HttpMethod.Get, $"/api/roadmaps/{id}").WithUser(TestUsers.UserA));
        read.StatusCode.Should().Be(HttpStatusCode.OK);

        var create = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps")
                     .WithUser(TestUsers.UserA)
                     .WithJsonContent(new { name = "After lapse", mode = "discovery", definition = Definition() });
        (await _client.SendAsync(create)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var regenerate = await _client.SendAsync(
                             new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/regenerate").WithUser(TestUsers.UserA));
        regenerate.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var delete = await _client.SendAsync(
                         new HttpRequestMessage(HttpMethod.Delete, $"/api/roadmaps/{id}").WithUser(TestUsers.UserA));
        delete.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Pins <see cref="RoadmapDataLoader.LoadKnownWordsAsync"/> to the exact known-word definition that
    /// <c>CoverageComputeService.CreateKnownWordsTempTablesAsync</c> expresses in raw Postgres SQL. The two are
    /// separate implementations (the loader is LINQ so it runs on the SQLite test provider and spans two
    /// DbContexts), and the plan makes their agreement non-negotiable — a roadmap must quote the same coverage
    /// a deck page does. The coverage SQL can't run on SQLite to compare directly, so this encodes every branch
    /// of the rule; if either side drifts, this fails and points at the divergence.
    /// </summary>
    [Fact]
    public async Task LoadKnownWords_MatchesCoverageDefinition_AcrossStatesKanaAndSets()
    {
        var now = DateTime.UtcNow;

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

            // FSRS tables are not guaranteed cleared between tests; start from a known slate for this user.
            userDb.FsrsCards.RemoveRange(userDb.FsrsCards.Where(c => c.UserId == TestUsers.UserA));
            userDb.UserWordSetStates.RemoveRange(userDb.UserWordSetStates.Where(s => s.UserId == TestUsers.UserA));
            await userDb.SaveChangesAsync();

            userDb.FsrsCards.AddRange(
                // Mature by state.
                new FsrsCard { UserId = TestUsers.UserA, WordId = 100, ReadingIndex = 0, State = FsrsState.Mastered, Due = now.AddDays(30), CreatedAt = now },
                // Mature by interval (>= 21 days) despite a non-mature state.
                new FsrsCard { UserId = TestUsers.UserA, WordId = 101, ReadingIndex = 0, State = FsrsState.Review, LastReview = now.AddDays(-1), Due = now.AddDays(25), CreatedAt = now },
                // Young: being learned, reviewed at least once, interval < 21 days.
                new FsrsCard { UserId = TestUsers.UserA, WordId = 102, ReadingIndex = 0, State = FsrsState.Learning, LastReview = now.AddDays(-1), Due = now.AddDays(5), CreatedAt = now },
                // Brand new, never reviewed: known by neither basis.
                new FsrsCard { UserId = TestUsers.UserA, WordId = 103, ReadingIndex = 0, State = FsrsState.New, Due = now.AddDays(1), CreatedAt = now },
                // Mature on a kanji form: its kana sibling is implied known.
                new FsrsCard { UserId = TestUsers.UserA, WordId = 104, ReadingIndex = 0, State = FsrsState.Mastered, Due = now.AddDays(30), CreatedAt = now },
                // Word-set member 201 also has a brand-new card, so the card governs it (excluded from known).
                new FsrsCard { UserId = TestUsers.UserA, WordId = 201, ReadingIndex = 0, State = FsrsState.New, Due = now.AddDays(1), CreatedAt = now });
            await userDb.SaveChangesAsync();

            // WordForms FK to the jmdict Words table, so the parent entry must exist first.
            jitenDb.JMDictWords.Add(new JmDictWord { WordId = 104 });
            await jitenDb.SaveChangesAsync();

            jitenDb.WordForms.AddRange(
                new JmDictWordForm { WordId = 104, ReadingIndex = 0, Text = "漢字", FormType = JmDictFormType.KanjiForm },
                new JmDictWordForm { WordId = 104, ReadingIndex = 1, Text = "かんじ", FormType = JmDictFormType.KanaForm });

            var set = new WordSet { Slug = "known-set", Name = "Known set" };
            jitenDb.WordSets.Add(set);
            await jitenDb.SaveChangesAsync();

            jitenDb.WordSetMembers.AddRange(
                // No card: known purely via set membership.
                new WordSetMember { SetId = set.SetId, WordId = 200, ReadingIndex = 0, Position = 0 },
                // Has a (new) card: governed by the card, so not counted as known outright.
                new WordSetMember { SetId = set.SetId, WordId = 201, ReadingIndex = 0, Position = 1 });
            await jitenDb.SaveChangesAsync();

            userDb.UserWordSetStates.Add(new UserWordSetState { UserId = TestUsers.UserA, SetId = set.SetId });
            await userDb.SaveChangesAsync();
        }

        using var readScope = factory.Services.CreateScope();
        var loader = readScope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();

        long Key(int wordId, int readingIndex) => RoadmapEngine.PackKey(wordId, readingIndex);

        var withYoung = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: true);
        withYoung.Should().BeEquivalentTo(new[]
        {
            Key(100, 0), Key(101, 0), Key(102, 0), Key(104, 0), Key(104, 1), Key(200, 0)
        });

        var matureOnly = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: false);
        matureOnly.Should().BeEquivalentTo(new[]
        {
            Key(100, 0), Key(101, 0), Key(104, 0), Key(104, 1), Key(200, 0)
        });
    }

    /// <summary>Second half of the parity rule above: with a category enabled, a roadmap must count the same
    /// derived forms deck coverage does, and must leave the ones the user has a card of their own on.</summary>
    [Fact]
    public async Task LoadKnownWords_ExpandsThroughEnabledDerivations_ExceptWhereACardOfItsOwnDecides()
    {
        var now = DateTime.UtcNow;

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

            userDb.FsrsCards.RemoveRange(userDb.FsrsCards.Where(c => c.UserId == TestUsers.UserA));
            userDb.UserWordSetStates.RemoveRange(userDb.UserWordSetStates.Where(s => s.UserId == TestUsers.UserA));
            userDb.UserFsrsSettings.RemoveRange(userDb.UserFsrsSettings.Where(s => s.UserId == TestUsers.UserA));
            await userDb.SaveChangesAsync();

            userDb.FsrsCards.AddRange(
                new FsrsCard { UserId = TestUsers.UserA, WordId = 300, ReadingIndex = 0, State = FsrsState.Mastered, Due = now.AddDays(30), CreatedAt = now },
                // Derived form the user chose to study: its own never-reviewed card decides, not the family.
                new FsrsCard { UserId = TestUsers.UserA, WordId = 302, ReadingIndex = 0, State = FsrsState.New, Due = now.AddDays(1), CreatedAt = now });

            userDb.UserFsrsSettings.Add(new UserFsrsSettings
            {
                UserId = TestUsers.UserA,
                SettingsJson = """{"derivationalRedundancyCategories":["sa_i_adj"]}"""
            });
            await userDb.SaveChangesAsync();

            jitenDb.JMDictWords.AddRange(new JmDictWord { WordId = 300 }, new JmDictWord { WordId = 301 },
                                         new JmDictWord { WordId = 302 });
            await jitenDb.SaveChangesAsync();

            await jitenDb.WordDerivations.ExecuteDeleteAsync();
            jitenDb.WordDerivations.AddRange(
                new JmDictWordDerivation
                {
                    BaseWordId = 300, BaseReadingIndex = 0, DerivedWordId = 301, DerivedReadingIndex = 0,
                    Category = DerivationCategory.SaNominal, Direction = DerivationDirection.Bidirectional
                },
                new JmDictWordDerivation
                {
                    BaseWordId = 300, BaseReadingIndex = 0, DerivedWordId = 302, DerivedReadingIndex = 0,
                    Category = DerivationCategory.SaNominal, Direction = DerivationDirection.Bidirectional
                },
                // A category the user has not enabled must not conduct.
                new JmDictWordDerivation
                {
                    BaseWordId = 300, BaseReadingIndex = 0, DerivedWordId = 303, DerivedReadingIndex = 0,
                    Category = DerivationCategory.Potential, Direction = DerivationDirection.Bidirectional
                });
            await jitenDb.SaveChangesAsync();
        }

        factory.Services.GetRequiredService<IDerivationLinkCache>().Reload();

        using var readScope = factory.Services.CreateScope();
        var loader = readScope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();

        var known = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: true);

        known.Should().Contain(RoadmapEngine.PackKey(301, 0));
        known.Should().NotContain(RoadmapEngine.PackKey(302, 0));
        known.Should().NotContain(RoadmapEngine.PackKey(303, 0));
    }

    /// <summary>Cross-checks the loader against the live Redundant resolver and verifies the builder's
    /// sibling-graph edges: every form the vocabulary page would show as known (directly or through a covering
    /// sibling) must be in the roadmap's known set, young sources only expand when learning words count, and
    /// nothing else.</summary>
    [Fact]
    public async Task LoadKnownWords_AgreesWithRuntimeKnownStates_OverSiblingGraph()
    {
        var now = DateTime.UtcNow;
        var forms = new List<JmDictWordForm>
        {
            new() { WordId = 600, ReadingIndex = 0, Text = "落ち着ける", RubyText = "落[お]ち着[つ]ける", FormType = JmDictFormType.KanjiForm },
            new() { WordId = 600, ReadingIndex = 1, Text = "落ちつける", RubyText = "落[お]ちつける", FormType = JmDictFormType.KanjiForm },
            new() { WordId = 600, ReadingIndex = 2, Text = "おち着ける", RubyText = "おち着[つ]ける", FormType = JmDictFormType.KanjiForm },
            new() { WordId = 600, ReadingIndex = 3, Text = "落ち付ける", RubyText = "落[お]ち付[つ]ける", FormType = JmDictFormType.KanjiForm },
            new() { WordId = 600, ReadingIndex = 4, Text = "おちつける", FormType = JmDictFormType.KanaForm },
            new() { WordId = 600, ReadingIndex = 5, Text = "オチツケル", FormType = JmDictFormType.KanaForm },
            new() { WordId = 601, ReadingIndex = 0, Text = "すごい", FormType = JmDictFormType.KanaForm },
            new() { WordId = 601, ReadingIndex = 1, Text = "スゴイ", FormType = JmDictFormType.KanaForm },
            new() { WordId = 601, ReadingIndex = 2, Text = "凄い", RubyText = "凄[すご]い", FormType = JmDictFormType.KanjiForm },
            new() { WordId = 602, ReadingIndex = 0, Text = "全然", RubyText = "全[ぜん]然[ぜん]", FormType = JmDictFormType.KanjiForm },
            new() { WordId = 602, ReadingIndex = 1, Text = "ぜんぜん", FormType = JmDictFormType.KanaForm },
            new() { WordId = 603, ReadingIndex = 0, Text = "やばい", FormType = JmDictFormType.KanaForm },
            new() { WordId = 603, ReadingIndex = 1, Text = "ヤバイ", FormType = JmDictFormType.KanaForm },
        };

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

            userDb.FsrsCards.RemoveRange(userDb.FsrsCards.Where(c => c.UserId == TestUsers.UserA));
            userDb.UserWordSetStates.RemoveRange(userDb.UserWordSetStates.Where(s => s.UserId == TestUsers.UserA));
            userDb.UserFsrsSettings.RemoveRange(userDb.UserFsrsSettings.Where(s => s.UserId == TestUsers.UserA));
            await userDb.SaveChangesAsync();

            userDb.FsrsCards.AddRange(
                new FsrsCard { UserId = TestUsers.UserA, WordId = 600, ReadingIndex = 0, State = FsrsState.Blacklisted, Due = now.AddDays(30), CreatedAt = now },
                new FsrsCard { UserId = TestUsers.UserA, WordId = 600, ReadingIndex = 2, State = FsrsState.New, Due = now.AddDays(1), CreatedAt = now },
                new FsrsCard { UserId = TestUsers.UserA, WordId = 601, ReadingIndex = 1, State = FsrsState.Mastered, Due = now.AddDays(30), CreatedAt = now },
                new FsrsCard { UserId = TestUsers.UserA, WordId = 602, ReadingIndex = 1, State = FsrsState.Blacklisted, Due = now.AddDays(30), CreatedAt = now },
                new FsrsCard { UserId = TestUsers.UserA, WordId = 603, ReadingIndex = 0, State = FsrsState.Learning, LastReview = now.AddDays(-1), Due = now.AddDays(5), CreatedAt = now });
            await userDb.SaveChangesAsync();

            jitenDb.JMDictWords.AddRange(new JmDictWord { WordId = 600 }, new JmDictWord { WordId = 601 },
                                         new JmDictWord { WordId = 602 }, new JmDictWord { WordId = 603 });
            await jitenDb.SaveChangesAsync();
            jitenDb.WordForms.AddRange(forms);
            await jitenDb.SaveChangesAsync();
        }

        await WordFormRedundancyBuilder.Build(factory.Services.GetRequiredService<IDbContextFactory<JitenDbContext>>());
        factory.Services.GetRequiredService<IWordFormSiblingCache>().Reload();

        using var readScope = factory.Services.CreateScope();
        var jitenReadDb = readScope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var edges601 = (await jitenReadDb.WordFormRedundancies.Where(r => r.WordId == 601).ToListAsync())
                       .Select(r => (r.SourceReadingIndex, r.TargetReadingIndex))
                       .ToList();
        edges601.Should().BeEquivalentTo(new[]
        {
            ((byte)0, (byte)1), ((byte)1, (byte)0),
            ((byte)2, (byte)0), ((byte)2, (byte)1)
        });

        var loader = readScope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();
        var known = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: true);

        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, TestUsers.UserA)], "Test"));
        var runtime = new CurrentUserService(
            new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = principal } },
            jitenReadDb,
            readScope.ServiceProvider.GetRequiredService<UserDbContext>(),
            readScope.ServiceProvider.GetRequiredService<IWordFormSiblingCache>(),
            readScope.ServiceProvider.GetRequiredService<IDerivationLinkCache>(),
            readScope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            readScope.ServiceProvider.GetRequiredService<IWordSetMemberCache>());

        var keys = forms.Select(f => (f.WordId, (byte)f.ReadingIndex)).ToList();
        var states = await runtime.GetKnownWordsState(keys);

        var knownTiers = new[] { KnownState.Young, KnownState.Mature, KnownState.Blacklisted, KnownState.Mastered, KnownState.Suspended };
        var runtimeKnown = keys.Where(k => states.TryGetValue(k, out var s) && s.Any(knownTiers.Contains))
                               .Select(k => RoadmapEngine.PackKey(k.WordId, k.Item2))
                               .ToHashSet();
        var loaderKnown = keys.Select(k => RoadmapEngine.PackKey(k.WordId, k.Item2)).Where(known.Contains).ToHashSet();

        loaderKnown.Should().BeEquivalentTo(runtimeKnown);
        // Sanity: the sibling graph actually did work here, so the equivalence is not vacuous.
        runtimeKnown.Should().Contain(RoadmapEngine.PackKey(600, 1));
        runtimeKnown.Should().NotContain(RoadmapEngine.PackKey(600, 2));
        runtimeKnown.Should().NotContain(RoadmapEngine.PackKey(600, 3));
        runtimeKnown.Should().Contain(RoadmapEngine.PackKey(601, 0));
        runtimeKnown.Should().Contain(RoadmapEngine.PackKey(603, 1));

        var matureOnly = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: false);
        matureOnly.Should().Contain(RoadmapEngine.PackKey(600, 1));
        matureOnly.Should().NotContain(RoadmapEngine.PackKey(603, 1));
    }

    [Fact]
    public async Task Roadmap_OfAnotherUser_IsNotReadable()
    {
        await MakeFull(TestUsers.UserA);
        await MakeFull(TestUsers.UserB);
        await GiveKnownVocabulary(TestUsers.UserA);
        var id = await CreateOk(TestUsers.UserA);

        var response = await _client.SendAsync(
                           new HttpRequestMessage(HttpMethod.Get, $"/api/roadmaps/{id}").WithUser(TestUsers.UserB));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- Generation ---------------------------------------------------------

    [Fact]
    public async Task Generation_OrdersStepsByHowMuchTheyTeach()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        roadmap.GetProperty("status").GetString().Should().Be("ready");

        var steps = StepDeckIds(roadmap);
        steps.Should().HaveCount(3);
        steps[0].Should().Be(_deckIds["teaches3"], "it teaches the most new words");
        steps[1].Should().Be(_deckIds["teaches2"]);
        steps[2].Should().Be(_deckIds["teaches1"]);
    }

    [Fact]
    public async Task Generation_ExcludesUnreadableDecks_AndOffersADrillStep()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime }, steps = 10 });
        await RunGeneration(id);

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        var payload = roadmap.GetProperty("payload");

        var steps = StepDeckIds(roadmap);
        steps.Should().NotContain(_deckIds["hard"]);
        steps.Should().NotContain(_deckIds["adult"], "adult-only decks are excluded by default");

        var drill = payload.GetProperty("drill");
        drill.ValueKind.Should().NotBe(JsonValueKind.Null);
        drill.GetProperty("deckId").GetInt32().Should().Be(_deckIds["hard"]);
        drill.GetProperty("wordsNeeded").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task StepWords_ResolvesStoredKeys_ForTheOwner()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        var firstStep = roadmap.GetProperty("payload").GetProperty("steps").EnumerateArray().First();
        var index = firstStep.GetProperty("index").GetInt32();
        var newWords = firstStep.GetProperty("newWords").GetInt32();
        newWords.Should().BeGreaterThan(0);

        // The stored step carries packed numeric keys only — no per-word objects, no text/reading.
        var storedWord = firstStep.GetProperty("words").EnumerateArray().First();
        storedWord.ValueKind.Should().Be(JsonValueKind.Number);

        var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/roadmaps/{id}/steps/{index}/words").WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var words = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("words");
        words.GetArrayLength().Should().Be(newWords, "small test steps stay under the stored cap");
        words.EnumerateArray().Should().OnlyContain(w => w.GetProperty("wordId").GetInt32() > 0);
    }

    [Fact]
    public async Task StepWords_ForAnotherUsersRoadmap_Returns404()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/roadmaps/{id}/steps/1/words").WithUser(TestUsers.UserB));
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Generation_IncludesAdultOnly_WhenOptedIn()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new
        {
            mediaTypes = new[] { (int)MediaType.Anime },
            steps = 10,
            includeAdultOnly = true
        });
        await RunGeneration(id);

        StepDeckIds(await GetRoadmap(id, TestUsers.UserA)).Should().Contain(_deckIds["adult"]);
    }

    [Fact]
    public async Task Generation_SkipsCompletedDroppedAndOngoingDecks()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], DeckStatus.Completed);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches2"], DeckStatus.Dropped);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches3"], DeckStatus.Ongoing);

        var id = await CreateOk(TestUsers.UserA, new { steps = 10 });
        await RunGeneration(id);

        var steps = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));
        steps.Should().NotContain([_deckIds["teaches1"], _deckIds["teaches2"], _deckIds["teaches3"]]);
        steps.Should().Contain(_deckIds["novel"]);
    }

    [Fact]
    public async Task Candidates_SharingTheGenresOfAnOngoingTitle_FitTasteBetter()
    {
        await GiveKnownVocabulary(TestUsers.UserA);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], DeckStatus.Ongoing);

        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        jitenDb.DeckGenres.AddRange(
            new DeckGenre { DeckId = _deckIds["teaches1"], Genre = Genre.Romance },
            new DeckGenre { DeckId = _deckIds["teaches2"], Genre = Genre.Romance },
            new DeckGenre { DeckId = _deckIds["teaches3"], Genre = Genre.Horror });
        await jitenDb.SaveChangesAsync();
        var loader = scope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();
        var known = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: true);

        var set = await loader.LoadCandidatesAsync(TestUsers.UserA, new RoadmapDefinition(), null, 1500, known);

        var taste = set.Candidates.ToDictionary(c => c.DeckId, c => c.Taste);
        taste.Should().NotContainKey(_deckIds["teaches1"]);
        taste[_deckIds["teaches2"]].Should().Be(1);
        taste[_deckIds["teaches3"]].Should().BeLessThan(1);
    }

    [Fact]
    public async Task Generation_HonoursTheMediaTypeFilter()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Novel }, steps = 10 });
        await RunGeneration(id);

        var steps = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));
        steps.Should().ContainSingle().And.Contain(_deckIds["novel"]);
    }

    [Fact]
    public async Task Generation_DifficultyBandsAreIndependentPerModelFamily()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        // A band that only admits the easy anime decks must not also exclude the harder novel.
        var id = await CreateOk(TestUsers.UserA, new
        {
            steps = 10,
            showsDifficultyMin = 0.0,
            showsDifficultyMax = 2.2,
            novelsDifficultyMin = 4.0,
            novelsDifficultyMax = 5.0
        });
        await RunGeneration(id);

        var steps = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));
        steps.Should().Contain(_deckIds["teaches1"], "difficulty 2.0 is inside the shows band");
        steps.Should().Contain(_deckIds["novel"], "difficulty 4.5 is inside the separate novels band");
        steps.Should().NotContain(_deckIds["teaches3"], "difficulty 3.0 is outside the shows band");
    }

    [Fact]
    public async Task Generation_WhenLoadingFails_MarksThePlanFailedAndFailsTheJob()
    {
        await MakeFull(TestUsers.UserA);
        var id = await CreateOk(TestUsers.UserA);

        using var scope = factory.Services.CreateScope();
        var job = new RoadmapJob(scope.ServiceProvider.GetRequiredService<IDbContextFactory<UserDbContext>>(), null!,
                                 NullLogger<RoadmapJob>.Instance);

        await job.Invoking(j => j.Generate(id)).Should().ThrowAsync<NullReferenceException>();

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        roadmap.GetProperty("status").GetString().Should().Be("failed");
        roadmap.GetProperty("failureReason").GetString().Should().NotBeNullOrEmpty();
    }

    // ---- Goal mode ----------------------------------------------------------

    [Fact]
    public async Task GoalMode_InvalidOrMissingGoalDeck_IsRejected()
    {
        await MakeFull(TestUsers.UserA);

        var unknown = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps")
                      .WithUser(TestUsers.UserA)
                      .WithJsonContent(new
                      {
                          name = "Bad goal", mode = "goal", goalDeckId = 999999, definition = Definition()
                      });
        (await _client.SendAsync(unknown)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var missing = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps")
                      .WithUser(TestUsers.UserA)
                      .WithJsonContent(new { name = "No goal", mode = "goal", definition = Definition() });
        (await _client.SendAsync(missing)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GoalMode_WithNoTitleToOffer_StillSaysTheGoalIsReady()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { candidateMode = "listonly", goalComprehensionTarget = 0.5 }, mode: "goal", goalDeckId: _deckIds["teaches1"]);
        await RunGeneration(id);

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        roadmap.GetProperty("status").GetString().Should().Be("ready");
        roadmap.GetProperty("payload").GetProperty("goalReached").GetBoolean().Should().BeTrue();
        roadmap.GetProperty("payload").GetProperty("goal").GetProperty("adjustedDifficulty").GetDouble().Should().BeApproximately(2.0, 1e-6);
    }

    [Fact]
    public async Task GoalMode_UnreachableGoal_ReportsRemainingWordsInsteadOfAFakePath()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, mode: "goal", goalDeckId: _deckIds["hard"]);
        await RunGeneration(id);

        var payload = (await GetRoadmap(id, TestUsers.UserA)).GetProperty("payload");
        payload.GetProperty("goalReached").GetBoolean().Should().BeFalse();
        payload.GetProperty("goalWordsRemaining").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task GoalMode_WithMoreTitlesThanTheCap_LoadsTheOnesTeachingTheGoalsWords()
    {
        await GiveKnownVocabulary(TestUsers.UserA);

        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        await AddDeck(jitenDb, "goal", MediaType.Anime, 3.0f, [11, 12, 20]);
        var loader = scope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();
        var known = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: true);
        var definition = new RoadmapDefinition { CandidateMode = RoadmapCandidateMode.CatalogWide };

        var set = await loader.LoadCandidatesAsync(TestUsers.UserA, definition, _deckIds["goal"], 2, known);

        set.Goal!.DeckId.Should().Be(_deckIds["goal"]);
        set.Candidates.Select(c => c.DeckId).Should().BeEquivalentTo([_deckIds["teaches2"], _deckIds["novel"]]);
    }

    [Fact]
    public async Task GoalMode_RankingTitles_IgnoresKnownFormsOfTheGoalsMissingWords()
    {
        await GiveKnownVocabulary(TestUsers.UserA, 11, 12);

        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        await AddDeck(jitenDb, "goal", MediaType.Anime, 3.0f, [10, 11, 12]);
        jitenDb.DeckWords.AddRange(
            new DeckWord { DeckId = _deckIds["goal"], WordId = 11, ReadingIndex = 1, Occurrences = 1 },
            new DeckWord { DeckId = _deckIds["goal"], WordId = 12, ReadingIndex = 1, Occurrences = 1 });
        await jitenDb.SaveChangesAsync();
        var loader = scope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();
        var known = await loader.LoadKnownWordsAsync(TestUsers.UserA, includeLearningWords: true);
        var definition = new RoadmapDefinition { CandidateMode = RoadmapCandidateMode.CatalogWide };

        var set = await loader.LoadCandidatesAsync(TestUsers.UserA, definition, _deckIds["goal"], 1, known);

        set.Candidates.Select(c => c.DeckId).Should().Equal(_deckIds["teaches1"]);
    }

    // ---- Prerequisite ordering ----------------------------------------------

    /// <summary>
    /// Goes through the real loader rather than hand-feeding the engine a prerequisite map — the engine-level
    /// tests cannot catch the relationship rows being read in the wrong direction.
    /// Only primary types are stored (<c>DeckRelationship.IsPrimaryRelationship</c>), and
    /// <c>source --Sequel--> target</c> means the source is the sequel, so the target must be scheduled first.
    /// </summary>
    [Fact]
    public async Task Generation_SchedulesAPrequelBeforeItsSequel()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            // "teaches3" teaches the most and would otherwise be step 1; make it the sequel of "teaches1".
            jitenDb.DeckRelationships.Add(new DeckRelationship
            {
                SourceDeckId = _deckIds["teaches3"],
                TargetDeckId = _deckIds["teaches1"],
                RelationshipType = DeckRelationshipType.Sequel
            });
            await jitenDb.SaveChangesAsync();
        }

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        var steps = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));

        steps.IndexOf(_deckIds["teaches1"]).Should()
             .BeLessThan(steps.IndexOf(_deckIds["teaches3"]),
                         "the prequel must come first even though the sequel scores higher");
    }

    [Theory]
    [InlineData(DeckStatus.Dropped)]
    [InlineData(DeckStatus.Ongoing)]
    public async Task Generation_DoesNotOfferTheSequel_OfATitleTheUserDroppedOrIsStillOn(DeckStatus status)
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], status);

        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            jitenDb.DeckRelationships.Add(new DeckRelationship
            {
                SourceDeckId = _deckIds["teaches3"],
                TargetDeckId = _deckIds["teaches1"],
                RelationshipType = DeckRelationshipType.Sequel
            });
            await jitenDb.SaveChangesAsync();
        }

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        StepDeckIds(await GetRoadmap(id, TestUsers.UserA)).Should().Equal(_deckIds["teaches2"]);
    }

    private async Task AddSequels(params (string Sequel, string Prequel)[] pairs)
    {
        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        jitenDb.DeckRelationships.AddRange(pairs.Select(p => new DeckRelationship
        {
            SourceDeckId = _deckIds[p.Sequel], TargetDeckId = _deckIds[p.Prequel], RelationshipType = DeckRelationshipType.Sequel
        }));
        await jitenDb.SaveChangesAsync();
    }

    [Theory]
    [InlineData(DeckStatus.Dropped, false)]
    [InlineData(DeckStatus.Completed, true)]
    public async Task Generation_FollowsASeriesPastATitleTheFiltersLeaveOut(DeckStatus firstTitle, bool offered)
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        await AddSequels(("teaches3", "novel"), ("novel", "teaches1"));
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], firstTitle);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        StepDeckIds(await GetRoadmap(id, TestUsers.UserA)).Contains(_deckIds["teaches3"]).Should().Be(offered);
    }

    [Fact]
    public async Task Candidates_BringAlongThePrequelTheCapLeftOut()
    {
        // A pool of one goes to the easiest title, "teaches1".
        await AddSequels(("teaches1", "teaches3"));

        using var scope = factory.Services.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();
        var set = await loader.LoadCandidatesAsync(TestUsers.UserA, new RoadmapDefinition { CandidateMode = RoadmapCandidateMode.CatalogWide }, null, 1, []);

        set.Candidates.Select(c => c.DeckId).Should().BeEquivalentTo([_deckIds["teaches1"], _deckIds["teaches3"]]);
        set.Prerequisites[_deckIds["teaches1"]].Should().Equal(_deckIds["teaches3"]);
    }

    [Fact]
    public async Task Candidates_FromAListWithNoHistory_AreNotRankedAgainstThatList()
    {
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], DeckStatus.Planning);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches2"], DeckStatus.Planning);
        await SetDeckStatus(TestUsers.UserA, _deckIds["novel"], DeckStatus.Planning);

        using var scope = factory.Services.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<IRoadmapDataLoader>();
        var definition = new RoadmapDefinition { CandidateMode = RoadmapCandidateMode.ListOnly, ContentSimilarity = 1.5 };
        var set = await loader.LoadCandidatesAsync(TestUsers.UserA, definition, null, 100, []);

        set.Candidates.Should().HaveCount(3).And.OnlyContain(c => c.Taste == RoadmapTaste.Neutral);
    }

    // ---- Source and length --------------------------------------------------

    [Fact]
    public async Task Generation_ListOnly_UsesPlannedTitlesOnly()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], DeckStatus.Planning);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches2"], DeckStatus.Completed);

        var id = await CreateOk(TestUsers.UserA, new { candidateMode = "listonly" });
        await RunGeneration(id);

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        StepDeckIds(roadmap).Should().Equal(_deckIds["teaches1"]);
        roadmap.GetProperty("definition").GetProperty("candidateMode").GetString().Should().Be("listonly");
    }

    [Fact]
    public async Task Generation_ListOnly_WithNothingPlanned_FailsWithAReason()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { candidateMode = "listonly" });
        await RunGeneration(id);

        var roadmap = await GetRoadmap(id, TestUsers.UserA);
        roadmap.GetProperty("status").GetString().Should().Be("failed");
        roadmap.GetProperty("failureReason").GetString().Should().Contain("Planning");
    }

    [Fact]
    public async Task MaxHoursPerTitle_DropsTitlesTooLongAtTheUsersOwnSpeed_InPlanAndPreview()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            // 30 hours at the slow speed below, 10 at the default one.
            (await jitenDb.Decks.SingleAsync(d => d.DeckId == _deckIds["novel"])).CharacterCount = 150_000;
            (await jitenDb.Decks.SingleAsync(d => d.DeckId == _deckIds["teaches3"])).SpeechDuration = 25L * 3_600_000;
            await jitenDb.SaveChangesAsync();
        }

        var slow = new { steps = 10, maxHoursPerTitle = 20, readingSpeeds = new[] { 5000, 5000, 5000, 5000, 5000, 5000 } };
        var id = await CreateOk(TestUsers.UserA, slow);
        await RunGeneration(id);

        StepDeckIds(await GetRoadmap(id, TestUsers.UserA)).Should().BeEquivalentTo([_deckIds["teaches1"], _deckIds["teaches2"]]);

        var limited = await Preview(TestUsers.UserA, slow);
        var unlimited = await Preview(TestUsers.UserA);
        limited.GetProperty("matchingFilters").GetInt32().Should().Be(unlimited.GetProperty("matchingFilters").GetInt32() - 2);
    }

    [Fact]
    public async Task Regenerate_AfterASwap_RebuildsEarlierSteps_ButKeepsTheSkip()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);
        var skipped = StepDeckIds(await GetRoadmap(id, TestUsers.UserA))[1];

        await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/steps/2/swap").WithUser(TestUsers.UserA));
        await RunGeneration(id);
        var response = await _client.SendAsync(
                           new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/regenerate").WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var definition = (await GetRoadmap(id, TestUsers.UserA)).GetProperty("definition");
        definition.GetProperty("pinnedDeckIds").GetArrayLength().Should().Be(0);
        definition.GetProperty("excludedDeckIds").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(skipped);
    }

    // ---- Swap ---------------------------------------------------------------

    [Fact]
    public async Task Swap_ReplacesTheStepAndKeepsEarlierStepsIntact()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);

        var before = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));
        before.Should().HaveCount(3);

        // Swap step 2; step 1 must survive and the rejected deck must disappear.
        var swap = await _client.SendAsync(
                       new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/steps/2/swap").WithUser(TestUsers.UserA));
        swap.StatusCode.Should().Be(HttpStatusCode.OK);
        await RunGeneration(id);

        var after = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));
        after[0].Should().Be(before[0], "the accepted prefix is pinned");
        after.Should().NotContain(before[1], "the rejected title is barred from this roadmap");
    }

    [Fact]
    public async Task Swap_UnknownStep_IsRejected()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        var id = await CreateOk(TestUsers.UserA);
        await RunGeneration(id);

        var response = await _client.SendAsync(
                           new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/steps/99/swap").WithUser(TestUsers.UserA));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ResetSwaps_RestoresThePreviouslyRejectedTitle()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        var id = await CreateOk(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Anime } });
        await RunGeneration(id);
        var original = StepDeckIds(await GetRoadmap(id, TestUsers.UserA));

        await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/steps/1/swap")
                                    .WithUser(TestUsers.UserA));
        await RunGeneration(id);
        StepDeckIds(await GetRoadmap(id, TestUsers.UserA)).Should().NotContain(original[0]);

        await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/roadmaps/{id}/reset-swaps")
                                    .WithUser(TestUsers.UserA));
        await RunGeneration(id);

        StepDeckIds(await GetRoadmap(id, TestUsers.UserA)).Should().Equal(original);
    }

    // ---- Lifecycle ----------------------------------------------------------

    [Fact]
    public async Task Delete_RemovesTheRoadmap()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);
        var id = await CreateOk(TestUsers.UserA);

        var deleted = await _client.SendAsync(
                          new HttpRequestMessage(HttpMethod.Delete, $"/api/roadmaps/{id}").WithUser(TestUsers.UserA));
        deleted.StatusCode.Should().Be(HttpStatusCode.OK);

        var fetch = await _client.SendAsync(
                        new HttpRequestMessage(HttpMethod.Get, $"/api/roadmaps/{id}").WithUser(TestUsers.UserA));
        fetch.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Roadmaps_AreCapped()
    {
        await MakeFull(TestUsers.UserA);
        await GiveKnownVocabulary(TestUsers.UserA);

        int cap;
        using (var scope = factory.Services.CreateScope())
            cap = scope.ServiceProvider.GetRequiredService<IOptions<JitenPlusLimitsOptions>>().Value.Roadmaps.Plus;

        for (var i = 0; i < cap; i++)
            await CreateOk(TestUsers.UserA);

        var overflow = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps")
                       .WithUser(TestUsers.UserA)
                       .WithJsonContent(new { name = "One too many", mode = "discovery", definition = Definition() });

        (await _client.SendAsync(overflow)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Defaults_SuggestBandsPerFamily_FromCompletedMedia()
    {
        await MakeFull(TestUsers.UserA);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], DeckStatus.Completed);   // Anime, 2.0
        await SetDeckStatus(TestUsers.UserA, _deckIds["novel"], DeckStatus.Completed);      // Novel, 4.5

        var response = await _client.SendAsync(
                           new HttpRequestMessage(HttpMethod.Get, "/api/roadmaps/defaults").WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await response.Content.ReadFromJsonAsync<JsonElement>();
        dto.GetProperty("hasBands").GetBoolean().Should().BeTrue();
        dto.GetProperty("showsDifficultyMax").GetDouble().Should().BeApproximately(3.0, 0.01);
        dto.GetProperty("novelsDifficultyMax").GetDouble().Should().BeApproximately(5.0, 0.01);
        dto.GetProperty("novelsDifficultyMin").GetDouble().Should()
           .BeGreaterThan(dto.GetProperty("showsDifficultyMin").GetDouble(),
                          "a novel history must not drag the anime band upward, or vice versa");
    }

    [Fact]
    public async Task Defaults_WithNoCompletedMedia_SuggestNoBands()
    {
        await MakeFull(TestUsers.UserA);

        var response = await _client.SendAsync(
                           new HttpRequestMessage(HttpMethod.Get, "/api/roadmaps/defaults").WithUser(TestUsers.UserA));

        var dto = await response.Content.ReadFromJsonAsync<JsonElement>();
        dto.GetProperty("hasBands").GetBoolean().Should().BeFalse();
    }

    // ---- Preview ------------------------------------------------------------

    /// <summary>Writes the builder's preview source: per-deck coverage as basis points in 1024-deck chunks.</summary>
    private async Task SetStoredCoverage(string userId, UserCoverageMetric metric, params (string Deck, double Percent)[] entries)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        var chunks = new Dictionary<int, short[]>();
        foreach (var (deck, percent) in entries)
        {
            var deckId = _deckIds[deck];
            var chunkIndex = deckId / 1024;
            if (!chunks.TryGetValue(chunkIndex, out var values))
                chunks[chunkIndex] = values = new short[1024];
            values[deckId % 1024] = (short)Math.Round(percent * 100);
        }

        foreach (var (chunkIndex, values) in chunks)
        {
            userDb.UserCoverageChunks.Add(new UserCoverageChunk
            {
                UserId = userId, Metric = (short)metric, ChunkIndex = chunkIndex, Values = values
            });
        }

        await userDb.SaveChangesAsync();
    }

    private async Task<JsonElement> Preview(string userId, object? definitionOverrides = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps/preview")
                      .WithUser(userId)
                      .WithJsonContent(Definition(definitionOverrides));

        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Preview_WithoutJitenPlus_Returns403()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/roadmaps/preview")
                      .WithUser(TestUsers.UserA)
                      .WithJsonContent(Definition());

        (await _client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Preview_CountsTitlesClearingTheFloorAndTheComfortTarget()
    {
        await MakeFull(TestUsers.UserA);
        await SetStoredCoverage(TestUsers.UserA, UserCoverageMetric.MatureCoverage,
                                ("teaches1", 96), ("teaches2", 92), ("teaches3", 40));

        var dto = await Preview(TestUsers.UserA, new { comprehensionFloor = 0.90, comfortTarget = 0.95 });

        dto.GetProperty("hasCoverageData").GetBoolean().Should().BeTrue();
        dto.GetProperty("aboveFloor").GetInt32().Should().Be(2);
        dto.GetProperty("aboveComfort").GetInt32().Should().Be(1);
        dto.GetProperty("candidates").GetInt32().Should().BeGreaterThan(2);
    }

    [Fact]
    public async Task Preview_CountsYoungCoverage_OnlyWhenLearningWordsCount()
    {
        await MakeFull(TestUsers.UserA);
        await SetStoredCoverage(TestUsers.UserA, UserCoverageMetric.MatureCoverage, ("teaches1", 60));
        await SetStoredCoverage(TestUsers.UserA, UserCoverageMetric.YoungCoverage, ("teaches1", 35));

        var withYoung = await Preview(TestUsers.UserA, new { comprehensionFloor = 0.90, includeLearningWords = true });
        var matureOnly = await Preview(TestUsers.UserA, new { comprehensionFloor = 0.90, includeLearningWords = false });

        withYoung.GetProperty("aboveFloor").GetInt32().Should().Be(1);
        matureOnly.GetProperty("aboveFloor").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Preview_WithNoStoredCoverage_ReportsUnknownRatherThanNothingReadable()
    {
        await MakeFull(TestUsers.UserA);

        var dto = await Preview(TestUsers.UserA);

        dto.GetProperty("hasCoverageData").GetBoolean().Should().BeFalse();
        dto.GetProperty("candidates").GetInt32().Should().BeGreaterThan(0);
        dto.GetProperty("aboveFloor").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Preview_ExcludesTitlesTheUserCannotBeOffered()
    {
        await MakeFull(TestUsers.UserA);

        var before = await Preview(TestUsers.UserA);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches1"], DeckStatus.Completed);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches2"], DeckStatus.Dropped);
        await SetDeckStatus(TestUsers.UserA, _deckIds["teaches3"], DeckStatus.Ongoing);
        var after = await Preview(TestUsers.UserA);

        after.GetProperty("matchingFilters").GetInt32().Should().Be(before.GetProperty("matchingFilters").GetInt32() - 3);
        after.GetProperty("candidates").GetInt32().Should().Be(before.GetProperty("candidates").GetInt32() - 3);
    }

    [Fact]
    public async Task Preview_HonoursTheMediaTypeFilter()
    {
        await MakeFull(TestUsers.UserA);

        var dto = await Preview(TestUsers.UserA, new { mediaTypes = new[] { (int)MediaType.Novel } });

        dto.GetProperty("matchingFilters").GetInt32().Should().Be(1);
    }
}
