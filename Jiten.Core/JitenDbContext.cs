using Jiten.Core.Data;
using Jiten.Core.Data.CommunityLists;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.MetadataEdits;
using Jiten.Core.Data.Jimaku;
using Jiten.Core.Data.Speech;
using Jiten.Core.Data.WebNovel;
using Jiten.Core.Data.YouTube;
using Microsoft.Extensions.Configuration;

namespace Jiten.Core;

using Microsoft.EntityFrameworkCore;

public class JitenDbContext : DbContext
{
    public DbContextOptions<JitenDbContext>? DbOptions { get; set; }

    public DbSet<Deck> Decks { get; set; }
    public DbSet<DeckWord> DeckWords { get; set; }
    public DbSet<DeckEmbedding> DeckEmbeddings { get; set; }
    public DbSet<DeckEmbeddingSpace> DeckEmbeddingSpaces { get; set; }
    public DbSet<DeckDescriptionEmbedding> DeckDescriptionEmbeddings { get; set; }
    public DbSet<DeckActivityDaily> DeckActivityDailies { get; set; }
    public DbSet<DeckRawText> DeckRawTexts { get; set; }
    public DbSet<DeckTitle> DeckTitles { get; set; }
    public DbSet<DeckStats> DeckStats { get; set; }
    public DbSet<DeckSentenceProfile> DeckSentenceProfiles { get; set; }
    public DbSet<DeckDifficulty> DeckDifficulties { get; set; }
    public DbSet<DeckDictionaryEntry> DeckDictionaryEntries { get; set; }
    public DbSet<WordParentDeckIndex> WordParentDeckIndex { get; set; }
    public DbSet<WordParentDeckIndexBuild> WordParentDeckIndexBuilds { get; set; }

    public DbSet<JmDictWord> JMDictWords { get; set; }
    public DbSet<JmDictWordFrequency> JmDictWordFrequencies { get; set; }
    public DbSet<JmDictDefinition> Definitions { get; set; }
    public DbSet<JmDictCrossReference> JmDictCrossReferences { get; set; }
    public DbSet<JmDictLookup> Lookups { get; set; }
    public DbSet<JmDictWordForm> WordForms { get; set; }
    public DbSet<JmDictWordFormFrequency> WordFormFrequencies { get; set; }
    public DbSet<JmDictWordFrequencyByType> WordFrequenciesByType { get; set; }
    public DbSet<JmDictWordFormFrequencyByType> WordFormFrequenciesByType { get; set; }
    public DbSet<Kanji> Kanjis { get; set; }
    public DbSet<WordKanji> WordKanjis { get; set; }
    public DbSet<KanjiReadingWord> KanjiReadingWords { get; set; }
    public DbSet<KanjiComponent> KanjiComponents { get; set; }
    public DbSet<KanjiStrokes> KanjiStrokes { get; set; }
    public DbSet<KanjiStrokeVariant> KanjiStrokeVariants { get; set; }
    public DbSet<KanjiAnchorWord> KanjiAnchorWords { get; set; }
    public DbSet<JmDictWordComposition> WordCompositions { get; set; }
    public DbSet<JmDictWordDerivation> WordDerivations { get; set; }
    public DbSet<JmDictWordFormRedundancy> WordFormRedundancies { get; set; }

    public DbSet<ExampleSentence> ExampleSentences { get; set; }

    public DbSet<Tag> Tags { get; set; }
    public DbSet<DeckGenre> DeckGenres { get; set; }
    public DbSet<DeckTag> DeckTags { get; set; }

    public DbSet<ExternalGenreMapping> ExternalGenreMappings { get; set; }
    public DbSet<ExternalTagMapping> ExternalTagMappings { get; set; }

    public DbSet<DeckRelationship> DeckRelationships { get; set; }
    public DbSet<DeckRelationshipOverride> DeckRelationshipOverrides { get; set; }
    public DbSet<Franchise> Franchises { get; set; }
    public DbSet<Series> Series { get; set; }
    public DbSet<SeriesMember> SeriesMembers { get; set; }
    public DbSet<FranchiseMember> FranchiseMembers { get; set; }
    public DbSet<FranchiseSuggestionDismissal> FranchiseSuggestionDismissals { get; set; }

    public DbSet<WebNovelSource> WebNovelSources { get; set; }
    public DbSet<WebNovelChapter> WebNovelChapters { get; set; }
    public DbSet<YouTubeSource> YouTubeSources { get; set; }
    public DbSet<YouTubeVideo> YouTubeVideos { get; set; }
    public DbSet<YouTubeRegistration> YouTubeRegistrations { get; set; }
    public DbSet<JimakuSource> JimakuSources { get; set; }
    public DbSet<JimakuTrackedFile> JimakuTrackedFiles { get; set; }
    public DbSet<JimakuHiddenEntry> JimakuHiddenEntries { get; set; }
    public DbSet<DeckSubtitleTrack> DeckSubtitleTracks { get; set; }

    public DbSet<WordSet> WordSets { get; set; }
    public DbSet<WordSetMember> WordSetMembers { get; set; }
    public DbSet<WordSetExclusion> WordSetExclusions { get; set; }

    public DbSet<DifficultyVote> DifficultyVotes { get; set; }
    public DbSet<DifficultyRating> DifficultyRatings { get; set; }
    public DbSet<SkippedComparison> SkippedComparisons { get; set; }
    public DbSet<BlacklistedComparisonDeck> BlacklistedComparisonDecks { get; set; }
    public DbSet<DifficultyRankGroup> DifficultyRankGroups { get; set; }
    public DbSet<DifficultyRankItem> DifficultyRankItems { get; set; }

    public DbSet<MediaRequest> MediaRequests { get; set; }
    public DbSet<SiteStatsSnapshot> SiteStatsSnapshots { get; set; }
    public DbSet<MediaRequestUpvote> MediaRequestUpvotes { get; set; }
    public DbSet<MediaRequestBoost> MediaRequestBoosts { get; set; }
    public DbSet<MediaRequestGenre> MediaRequestGenres { get; set; }
    public DbSet<MediaRequestTag> MediaRequestTags { get; set; }
    public DbSet<MediaRequestTitle> MediaRequestTitles { get; set; }
    public DbSet<MediaRequestLink> MediaRequestLinks { get; set; }
    public DbSet<MediaRequestSubscription> MediaRequestSubscriptions { get; set; }
    public DbSet<MediaRequestComment> MediaRequestComments { get; set; }
    public DbSet<MediaRequestUpload> MediaRequestUploads { get; set; }
    public DbSet<RequestActivityLog> RequestActivityLogs { get; set; }
    public DbSet<Notification> Notifications { get; set; }
    public DbSet<MetadataEdit> MetadataEdits { get; set; }
    public DbSet<MetadataEditCheck> MetadataEditChecks { get; set; }
    public DbSet<DeckMetadataExclusion> DeckMetadataExclusions { get; set; }
    public DbSet<MetadataEditSettings> MetadataEditSettings { get; set; }
    public DbSet<MetadataContributor> MetadataContributors { get; set; }
    public DbSet<SiteUpdate> SiteUpdates { get; set; }

    public DbSet<Poll> Polls { get; set; }
    public DbSet<PollOption> PollOptions { get; set; }
    public DbSet<PollVote> PollVotes { get; set; }

    public DbSet<CommunityList> CommunityLists { get; set; }
    public DbSet<CommunityListItem> CommunityListItems { get; set; }
    public DbSet<CommunityListGenre> CommunityListGenres { get; set; }
    public DbSet<CommunityListTag> CommunityListTags { get; set; }
    public DbSet<CommunityListFavourite> CommunityListFavourites { get; set; }
    public DbSet<CommunityListReport> CommunityListReports { get; set; }
    public DbSet<CommunityListActivityDaily> CommunityListActivityDailies { get; set; }
    public DbSet<ForumTopic> ForumTopics { get; set; }

    public DbSet<ParseDataEpoch> ParseDataEpochs { get; set; }

    public DbSet<SpeechVoice> SpeechVoices { get; set; }
    public DbSet<SpeechClip> SpeechClips { get; set; }
    public DbSet<SpeechClipReport> SpeechClipReports { get; set; }
    public DbSet<SpeechWordInput> SpeechWordInputs { get; set; }

    public JitenDbContext()
    {
    }

    public JitenDbContext(DbContextOptions<JitenDbContext> options) : base(options)
    {
        DbOptions = options;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var isNpgsql = Database.ProviderName?.Contains("Npgsql") == true;

        if (isNpgsql)
        {
            modelBuilder.HasPostgresExtension("fuzzystrmatch");
            modelBuilder.HasDefaultSchema("jiten");
        }

        modelBuilder.Entity<SiteStatsSnapshot>(entity =>
        {
            entity.HasKey(s => s.Date);
            var payload = entity.Property(s => s.Payload).IsRequired();
            if (isNpgsql)
                payload.HasColumnType("jsonb");
        });

        modelBuilder.Entity<ParseDataEpoch>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.HasData(new ParseDataEpoch { Id = ParseDataEpoch.SingletonId, Epoch = 0 });
        });

        modelBuilder.Entity<Deck>(entity =>
        {
            entity.Property(d => d.DeckId)
                  .ValueGeneratedOnAdd();

            entity.Property(d => d.ParentDeckId)
                  .HasDefaultValue(null);

            entity.Property(d => d.OriginalTitle)
                  .HasMaxLength(DeckTitle.MaxLength);

            entity.Property(d => d.RomajiTitle)
                  .HasMaxLength(DeckTitle.MaxLength);

            entity.Property(d => d.EnglishTitle)
                  .HasMaxLength(DeckTitle.MaxLength);

            entity.HasMany(d => d.Links)
                  .WithOne(l => l.Deck)
                  .HasForeignKey(l => l.DeckId);

            entity.HasIndex(d => d.OriginalTitle).HasDatabaseName("IX_OriginalTitle");
            entity.HasIndex(d => d.RomajiTitle).HasDatabaseName("IX_RomajiTitle");
            entity.HasIndex(d => d.EnglishTitle).HasDatabaseName("IX_EnglishTitle");
            entity.HasIndex(d => d.MediaType).HasDatabaseName("IX_MediaType");
            entity.HasIndex(d => d.CharacterCount).HasDatabaseName("IX_CharacterCount");
            entity.HasIndex(d => d.ReleaseDate).HasDatabaseName("IX_ReleaseDate");
            entity.HasIndex(d => d.UniqueKanjiCount).HasDatabaseName("IX_UniqueKanjiCount");
            entity.HasIndex(d => d.Difficulty).HasDatabaseName("IX_Difficulty");
            entity.HasIndex(d => d.ExternalRating).HasDatabaseName("IX_ExternalRating");
            entity.HasIndex(d => new { d.ParentDeckId, d.MediaType }).HasDatabaseName("IX_ParentDeckId_MediaType");
            if (isNpgsql)
            {
                entity.HasIndex(d => new { d.PopularityScore, d.ExternalRating, d.ReleaseDate })
                      .IsDescending(true, true, true)
                      .HasDatabaseName("IX_Decks_PopularityScore");
            }
            else
            {
                entity.HasIndex(d => new { d.PopularityScore, d.ExternalRating, d.ReleaseDate })
                      .HasDatabaseName("IX_Decks_PopularityScore");
            }

            entity.HasOne(d => d.ParentDeck)
                  .WithMany(p => p.Children)
                  .HasForeignKey(d => d.ParentDeckId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(d => d.DictionaryEntries)
                  .WithOne(e => e.Deck)
                  .HasForeignKey(e => e.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckDictionaryEntry>(entity =>
        {
            entity.HasKey(e => e.DeckDictionaryEntryId);
            entity.Property(e => e.Surface).IsRequired().HasMaxLength(100);
            entity.HasIndex(e => new { e.DeckId, e.Surface }).IsUnique()
                  .HasDatabaseName("IX_DeckDictionaryEntry_DeckId_Surface");
        });

        modelBuilder.Entity<DeckTitle>(entity =>
        {
              entity.HasKey(dt => dt.DeckTitleId);
              entity.Property(dt => dt.Title).IsRequired().HasColumnType("text");
              entity.ToTable(t => t.HasCheckConstraint("CK_DeckTitles_Title_Length", $"length(\"Title\") <= {DeckTitle.MaxLength}"));
              entity.Property(dt => dt.TitleType).IsRequired();

              if (isNpgsql)
              {
                  entity.Property(dt => dt.TitleNoSpaces)
                        .HasComputedColumnSql("REPLACE(\"Title\", ' ', '')", stored: true);
              }
              else
              {
                  entity.Ignore(dt => dt.TitleNoSpaces);
              }

              entity.HasOne(dt => dt.Deck)
                    .WithMany(d => d.Titles)
                    .HasForeignKey(dt => dt.DeckId)
                    .OnDelete(DeleteBehavior.Cascade);

              entity.HasIndex(dt => dt.Title).HasDatabaseName("IX_DeckTitles_Title");
              entity.HasIndex(dt => new { dt.DeckId, dt.TitleType }).HasDatabaseName("IX_DeckTitles_DeckId_TitleType");
        });

        modelBuilder.Entity<DeckWord>(entity =>
        {
            entity.Property(d => d.DeckWordId)
                  .ValueGeneratedOnAdd();

            entity.HasKey(dw => new { Id = dw.DeckWordId, });

            entity.HasIndex(dw => new { dw.WordId, dw.ReadingIndex })
                  .HasDatabaseName("IX_DeckWords_WordId_ReadingIndex");

            var deckWordIndex = entity.HasIndex(dw => new { dw.DeckId, dw.WordId, dw.ReadingIndex })
                                      .IsUnique()
                                      .HasDatabaseName("IX_DeckWords_DeckId_WordId_ReadingIndex_IncOcc");
            if (isNpgsql)
                deckWordIndex.IncludeProperties(dw => dw.Occurrences);

            entity.HasOne(dw => dw.Deck)
                  .WithMany(d => d.DeckWords)
                  .HasForeignKey(dw => dw.DeckId);
        });

        modelBuilder.Entity<WordParentDeckIndex>(entity =>
        {
            entity.ToTable("WordParentDeckIndex", "jiten");
            entity.HasKey(w => new { w.WordId, w.ReadingIndex });
            if (isNpgsql)
            {
                entity.Property(w => w.DeckIds).HasColumnType("integer[]").IsRequired();
                entity.Property(w => w.Occurrences).HasColumnType("integer[]").IsRequired();
            }
        });

        modelBuilder.Entity<WordParentDeckIndexBuild>(entity =>
        {
            entity.ToTable("WordParentDeckIndexBuild", "jiten");
            entity.HasKey(b => b.Id);
            entity.Property(b => b.Id).ValueGeneratedNever();
            if (isNpgsql)
                entity.Property(b => b.DeckIds).HasColumnType("integer[]").IsRequired();
        });

        modelBuilder.Entity<DeckEmbedding>(entity =>
        {
            entity.ToTable("DeckEmbeddings", "jiten");
            entity.HasKey(de => de.DeckId);
            entity.Property(de => de.DeckId).ValueGeneratedNever();

            entity.HasOne<Deck>()
                  .WithOne()
                  .HasForeignKey<DeckEmbedding>(de => de.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckEmbeddingSpace>(entity =>
        {
            entity.ToTable("DeckEmbeddingSpaces", "jiten");
            entity.HasKey(de => de.Id);
            entity.Property(de => de.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<DeckActivityDaily>(entity =>
        {
            entity.ToTable("DeckActivityDaily", "jiten");
            entity.HasKey(a => new { a.DeckId, a.Date });
            entity.HasOne<Deck>()
                  .WithMany()
                  .HasForeignKey(a => a.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckDescriptionEmbedding>(entity =>
        {
            entity.ToTable("DeckDescriptionEmbeddings", "jiten");
            entity.HasKey(de => de.DeckId);
            entity.Property(de => de.DeckId).ValueGeneratedNever();
            entity.Property(de => de.TextHash).HasMaxLength(64);
            entity.Property(de => de.Model).HasMaxLength(128);

            entity.HasOne<Deck>()
                  .WithOne()
                  .HasForeignKey<DeckDescriptionEmbedding>(de => de.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckRawText>(entity =>
        {
            entity.HasKey(drt => drt.DeckId);

            entity.HasOne(drt => drt.Deck)
                  .WithOne(d => d.RawText)
                  .HasForeignKey<DeckRawText>(drt => drt.DeckId);
        });

        modelBuilder.Entity<WebNovelSource>(entity =>
        {
            entity.ToTable("WebNovelSources", "jiten");
            entity.HasKey(s => s.DeckId);
            entity.Property(s => s.DeckId).ValueGeneratedNever();

            entity.HasOne(s => s.Deck)
                  .WithOne()
                  .HasForeignKey<WebNovelSource>(s => s.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(s => new { s.Provider, s.SourceId })
                  .IsUnique()
                  .HasDatabaseName("IX_WebNovelSources_Provider_SourceId");

            // The sweeper scans for novels due a check
            entity.HasIndex(s => new { s.SyncEnabled, s.NextCheckAt })
                  .HasDatabaseName("IX_WebNovelSources_SyncEnabled_NextCheckAt");
        });

        modelBuilder.Entity<WebNovelChapter>(entity =>
        {
            entity.ToTable("WebNovelChapters", "jiten");
            entity.HasKey(c => new { c.DeckId, c.EpisodeNumber });

            entity.HasOne(c => c.Source)
                  .WithMany(s => s.Chapters)
                  .HasForeignKey(c => c.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(c => c.ChildDeckId)
                  .HasDatabaseName("IX_WebNovelChapters_ChildDeckId");

            entity.HasIndex(c => new { c.DeckId, c.SourceEpisodeId })
                  .IsUnique()
                  .HasDatabaseName("IX_WebNovelChapters_DeckId_SourceEpisodeId");
        });

        modelBuilder.Entity<YouTubeSource>(entity =>
        {
            entity.ToTable("YouTubeSources", "jiten");
            entity.HasKey(s => s.DeckId);
            entity.Property(s => s.DeckId).ValueGeneratedNever();

            entity.HasOne(s => s.Deck)
                  .WithOne()
                  .HasForeignKey<YouTubeSource>(s => s.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(s => new { s.SourceKind, s.SourceId })
                  .IsUnique()
                  .HasDatabaseName("IX_YouTubeSources_SourceKind_SourceId");

            entity.HasIndex(s => new { s.SyncEnabled, s.NextCheckAt })
                  .HasDatabaseName("IX_YouTubeSources_SyncEnabled_NextCheckAt");
        });

        modelBuilder.Entity<SpeechVoice>(entity =>
        {
            entity.ToTable("SpeechVoices", "jiten");
            entity.HasKey(v => v.Id);
            entity.Property(v => v.Id).HasMaxLength(32).ValueGeneratedNever();
            entity.Property(v => v.Label).HasMaxLength(100).IsRequired();
            entity.Property(v => v.LegacyFallbackVoice).HasMaxLength(32).IsRequired();
            entity.Property(v => v.Tier).HasColumnType("smallint");
            entity.Property(v => v.Gender).HasColumnType("smallint");
        });

        modelBuilder.Entity<SpeechClip>(entity =>
        {
            entity.ToTable("SpeechClips", "jiten");
            entity.HasKey(c => new { c.VoiceId, c.Kind, c.Hash });
            entity.Property(c => c.VoiceId).HasMaxLength(32);
            entity.Property(c => c.Kind).HasColumnType("smallint");
            entity.Property(c => c.Hash).HasMaxLength(64);
            entity.Property(c => c.RecipeVersion).HasMaxLength(64).IsRequired();
            entity.Property(c => c.WorkerId).HasMaxLength(64).IsRequired();
            entity.HasIndex(c => c.WorkerId).HasDatabaseName("IX_SpeechClips_WorkerId");
        });

        modelBuilder.Entity<SpeechClipReport>(entity =>
        {
            entity.ToTable("SpeechClipReports", "jiten");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.VoiceId).HasMaxLength(32);
            entity.Property(r => r.Kind).HasColumnType("smallint");
            entity.Property(r => r.Hash).HasMaxLength(64);
            entity.Property(r => r.UserId).HasMaxLength(64).IsRequired();
            entity.Property(r => r.Text).HasMaxLength(512).IsRequired();
            entity.Property(r => r.PayloadJson).IsRequired();
            entity.Property(r => r.BeforePath).HasMaxLength(128).IsRequired();
            entity.HasIndex(r => new { r.VoiceId, r.Kind, r.Hash }).HasDatabaseName("IX_SpeechClipReports_Clip");
            entity.HasIndex(r => new { r.ReviewedAt, r.CreatedAt }).HasDatabaseName("IX_SpeechClipReports_Queue");
            entity.HasIndex(r => new { r.UserId, r.CreatedAt }).HasDatabaseName("IX_SpeechClipReports_Reporter");
        });

        modelBuilder.Entity<SpeechWordInput>(entity =>
        {
            entity.ToTable("SpeechWordInputs", "jiten");
            entity.HasKey(w => new { w.Text, w.Reading });
            entity.Property(w => w.Text).HasMaxLength(128);
            entity.Property(w => w.Reading).HasMaxLength(256);
            entity.Property(w => w.Form).HasColumnType("smallint");
            entity.Property(w => w.Source).HasColumnType("smallint");
            entity.Property(w => w.Revision).HasMaxLength(64);
            entity.HasIndex(w => new { w.Source, w.CreatedAt }).HasDatabaseName("IX_SpeechWordInputs_Source_CreatedAt");
        });

        modelBuilder.Entity<JimakuSource>(entity =>
        {
            entity.ToTable("JimakuSources", "jiten");
            entity.HasKey(s => s.DeckId);
            entity.Property(s => s.DeckId).ValueGeneratedNever();
            entity.Ignore(s => s.EffectiveExpectedEpisodes);

            entity.HasOne(s => s.Deck)
                  .WithOne()
                  .HasForeignKey<JimakuSource>(s => s.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(s => s.JimakuEntryId)
                  .IsUnique()
                  .HasDatabaseName("IX_JimakuSources_JimakuEntryId");

            entity.HasIndex(s => new { s.SyncEnabled, s.NextCheckAt })
                  .HasDatabaseName("IX_JimakuSources_SyncEnabled_NextCheckAt");
        });

        modelBuilder.Entity<JimakuTrackedFile>(entity =>
        {
            entity.ToTable("JimakuTrackedFiles", "jiten");
            entity.HasKey(f => new { f.SourceDeckId, f.FileName });

            entity.HasOne(f => f.Source)
                  .WithMany(s => s.Files)
                  .HasForeignKey(f => f.SourceDeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<JimakuHiddenEntry>(entity =>
        {
            entity.ToTable("JimakuHiddenEntries", "jiten");
            entity.HasKey(h => h.JimakuEntryId);
            entity.Property(h => h.JimakuEntryId).ValueGeneratedNever();
        });

        modelBuilder.Entity<YouTubeRegistration>(entity =>
        {
            entity.ToTable("YouTubeRegistrations", "jiten");
            entity.HasKey(r => r.Id);
            entity.HasIndex(r => r.CompletedAt).HasDatabaseName("IX_YouTubeRegistrations_CompletedAt");
        });

        modelBuilder.Entity<YouTubeVideo>(entity =>
        {
            entity.ToTable("YouTubeVideos", "jiten");
            entity.HasKey(v => new { v.SourceDeckId, v.VideoId });

            entity.HasOne(v => v.Source)
                  .WithMany(s => s.Videos)
                  .HasForeignKey(v => v.SourceDeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(v => v.ChildDeckId)
                  .HasDatabaseName("IX_YouTubeVideos_ChildDeckId");

            entity.HasIndex(v => new { v.Status, v.LastCheckedAt })
                  .HasDatabaseName("IX_YouTubeVideos_Status_LastCheckedAt");
        });

        modelBuilder.Entity<DeckSubtitleTrack>(entity =>
        {
            entity.ToTable("DeckSubtitleTracks", "jiten");
            entity.HasKey(t => t.DeckId);
            entity.Property(t => t.DeckId).ValueGeneratedNever();
            entity.HasOne(t => t.Deck)
                  .WithOne(d => d.SubtitleTrack)
                  .HasForeignKey<DeckSubtitleTrack>(t => t.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckSentenceProfile>(entity =>
        {
            entity.ToTable("DeckSentenceProfiles", "jiten");
            entity.HasKey(p => p.DeckId);
            entity.Property(p => p.DeckId).ValueGeneratedNever();

            entity.HasOne<Deck>()
                  .WithOne()
                  .HasForeignKey<DeckSentenceProfile>(p => p.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckStats>(entity =>
        {
            entity.ToTable("DeckStats", "jiten");
            entity.HasKey(ds => ds.DeckId);

            entity.HasOne(ds => ds.Deck)
                  .WithOne(d => d.DeckStats)
                  .HasForeignKey<DeckStats>(ds => ds.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(ds => ds.ComputedAt)
                  .HasDatabaseName("IX_DeckStats_ComputedAt");

            entity.Property(ds => ds.CoverageCurve)
                  .HasMaxLength(100);

            entity.Ignore(ds => ds.ParameterA);
            entity.Ignore(ds => ds.ParameterB);
            entity.Ignore(ds => ds.ParameterC);
            entity.Ignore(ds => ds.RSquared);
            entity.Ignore(ds => ds.RMSE);
            entity.Ignore(ds => ds.TotalUniqueWords);
        });

        modelBuilder.Entity<DeckDifficulty>(entity =>
        {
            entity.ToTable("DeckDifficulty", "jiten");
            entity.HasKey(dd => dd.DeckId);

            entity.Property(dd => dd.Difficulty)
                  .HasPrecision(4, 2)
                  .IsRequired();

            entity.Property(dd => dd.Peak)
                  .HasPrecision(4, 2)
                  .IsRequired();

            var decilesBuilder = entity.Property(dd => dd.DecilesJson).IsRequired();
            var progressionBuilder = entity.Property(dd => dd.ProgressionJson).IsRequired();
            if (isNpgsql)
            {
                decilesBuilder.HasColumnType("jsonb");
                progressionBuilder.HasColumnType("jsonb");
            }

            entity.Property(dd => dd.LastUpdated)
                  .IsRequired();

            entity.Property(dd => dd.EasierVoteCount).HasDefaultValue(0);
            entity.Property(dd => dd.HarderVoteCount).HasDefaultValue(0);
            entity.Property(dd => dd.DistinctVoterCount).HasDefaultValue(0);
            entity.Property(dd => dd.UserAdjustment).HasPrecision(4, 2).HasDefaultValue(0m);
            entity.Property(dd => dd.NEffective).HasPrecision(6, 2).HasDefaultValue(0m);
            entity.Property(dd => dd.AdjustmentConfidence).HasPrecision(4, 3).HasDefaultValue(0m);
            entity.Property(dd => dd.AlgorithmAdjustment).HasPrecision(4, 2).HasDefaultValue(0m);

            entity.HasOne(dd => dd.Deck)
                  .WithOne(d => d.DeckDifficulty)
                  .HasForeignKey<DeckDifficulty>(dd => dd.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.Ignore(dd => dd.Deciles);
            entity.Ignore(dd => dd.Progression);
        });

        modelBuilder.Entity<Link>(entity =>
        {
            entity.ToTable("Links", "jiten");
            entity.HasKey(l => l.LinkId);
            entity.Property(l => l.Url).IsRequired();
            entity.Property(l => l.LinkType).IsRequired();
        });

        modelBuilder.Entity<JmDictWord>(entity =>
        {
            entity.ToTable("Words", "jmdict");
            entity.HasKey(e => e.WordId);
            entity.Property(e => e.WordId).ValueGeneratedNever();
            entity.HasMany(e => e.Definitions)
                  .WithOne()
                  .HasForeignKey(d => d.WordId);
            entity.HasMany(e => e.Lookups)
                  .WithOne()
                  .HasForeignKey(l => l.WordId);
            entity.HasMany(e => e.Forms)
                  .WithOne()
                  .HasForeignKey(f => f.WordId)
                  .OnDelete(DeleteBehavior.Cascade);

            if (isNpgsql)
            {
                entity.Property(e => e.PartsOfSpeech).HasColumnType("text[]");
                entity.Property(e => e.PitchAccents).HasColumnType("int[]").IsRequired(false);
                entity.Property(e => e.LanguageSourcesJson).HasColumnType("jsonb").IsRequired(false);
                entity.Property(e => e.EntryInfoJson).HasColumnType("jsonb").IsRequired(false);
            }
            else
            {
                entity.Property(e => e.PitchAccents).IsRequired(false);
                entity.Property(e => e.LanguageSourcesJson).IsRequired(false);
                entity.Property(e => e.EntryInfoJson).IsRequired(false);
            }

            entity.Property(e => e.Origin).HasColumnType("int");
        });

        modelBuilder.Entity<JmDictCrossReference>(entity =>
        {
            entity.ToTable("CrossReferences", "jmdict");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.FromWordId).IsRequired();
            entity.Property(e => e.Type).HasColumnType("int");
            entity.Property(e => e.TargetDict).HasColumnType("int");
            entity.Property(e => e.RawText).IsRequired();
            entity.HasIndex(e => new { e.FromWordId, e.Type })
                  .HasDatabaseName("IX_CrossReferences_FromWordId_Type");
            entity.HasIndex(e => e.TargetWordId)
                  .HasDatabaseName("IX_CrossReferences_TargetWordId");
        });

        modelBuilder.Entity<JmDictDefinition>(entity =>
        {
            entity.ToTable("Definitions", "jmdict");
            entity.HasKey(e => e.DefinitionId);
            entity.Property(e => e.DefinitionId).ValueGeneratedOnAdd();
            entity.Property(e => e.WordId).IsRequired();

            if (isNpgsql)
            {
                entity.Property(e => e.PartsOfSpeech).HasColumnType("text[]");
                entity.Property(e => e.EnglishMeanings).HasColumnType("text[]");
                entity.Property(e => e.Pos).HasColumnType("text[]").HasDefaultValueSql("'{}'");
                entity.Property(e => e.Misc).HasColumnType("text[]").HasDefaultValueSql("'{}'");
                entity.Property(e => e.Field).HasColumnType("text[]").HasDefaultValueSql("'{}'");
                entity.Property(e => e.Dial).HasColumnType("text[]").HasDefaultValueSql("'{}'");
                entity.Property(e => e.SenseInfo).HasColumnType("text[]").HasDefaultValueSql("'{}'");
                entity.Property(e => e.GlossTypes).HasColumnType("text[]").HasDefaultValueSql("'{}'");
                entity.Property(e => e.RestrictedToReadingIndices).HasColumnType("smallint[]").IsRequired(false);
                entity.Property<NpgsqlTypes.NpgsqlTsVector>("SearchVector")
                      .HasColumnType("tsvector")
                      .HasComputedColumnSql("to_tsvector('english', jmdict.gloss_search_text(\"EnglishMeanings\"))", stored: true);
                entity.HasIndex("SearchVector")
                      .HasMethod("gin")
                      .HasDatabaseName("IX_Definitions_SearchVector");
            }
            else
            {
                entity.Property(e => e.RestrictedToReadingIndices).IsRequired(false);
            }

            entity.Property(e => e.SenseIndex).HasDefaultValue(0);
            entity.Property(e => e.IsActiveInLatestSource).HasDefaultValue(true);

            entity.HasIndex(e => new { e.WordId, e.SenseIndex })
                  .HasDatabaseName("IX_Definitions_WordId_SenseIndex");
        });

        modelBuilder.Entity<JmDictLookup>(entity =>
        {
            entity.ToTable("Lookups", "jmdict");
            entity.HasKey(e => new { EntrySequenceId = e.WordId, e.LookupKey });
            entity.Property(e => e.WordId).IsRequired();
            entity.Property(e => e.LookupKey).IsRequired();
        });

        modelBuilder.Entity<JmDictWordFrequency>(entity =>
        {
            entity.ToTable("WordFrequencies", "jmdict");
            entity.HasKey(e => e.WordId);
            entity.HasOne<JmDictWord>()
                  .WithMany()
                  .HasForeignKey(f => f.WordId);
        });

        modelBuilder.Entity<JmDictWordForm>(entity =>
        {
            entity.ToTable("WordForms", "jmdict");
            entity.HasKey(e => new { e.WordId, e.ReadingIndex });

            entity.Property(e => e.FormType).HasColumnType("smallint");

            if (isNpgsql)
            {
                entity.Property(e => e.Priorities).HasColumnType("text[]").IsRequired(false);
                entity.Property(e => e.InfoTags).HasColumnType("text[]").IsRequired(false);
                entity.Property(e => e.PitchAccents).HasColumnType("int[]").IsRequired(false);

                entity.HasIndex(e => e.Text)
                      .HasFilter("\"IsActiveInLatestSource\" AND \"Priorities\" IS NOT NULL")
                      .HasDatabaseName("IX_WordForms_Text_ActivePriority");

                entity.HasIndex(e => e.Text, "IX_WordForms_Text")
                      .IncludeProperties(e => new { e.WordId, e.FormType });
            }
            else
            {
                entity.Property(e => e.Priorities).IsRequired(false);
                entity.Property(e => e.InfoTags).IsRequired(false);
                entity.Property(e => e.PitchAccents).IsRequired(false);
            }

            entity.HasIndex(e => new { e.WordId, e.FormType, e.Text })
                  .IsUnique()
                  .HasDatabaseName("IX_WordForms_WordId_FormType_Text");
        });

        modelBuilder.Entity<JmDictWordFormFrequency>(entity =>
        {
            entity.ToTable("WordFormFrequencies", "jmdict");
            entity.HasKey(e => new { e.WordId, e.ReadingIndex });

            entity.Property(e => e.FrequencyRank)
                  .HasDefaultValue(0);
            entity.Property(e => e.FrequencyPercentage)
                  .HasDefaultValue(0.0);
            entity.Property(e => e.ObservedFrequency)
                  .HasDefaultValue(0.0);
            entity.Property(e => e.UsedInMediaAmount)
                  .HasDefaultValue(0);

            entity.HasIndex(e => e.FrequencyRank)
                  .HasDatabaseName("IX_WordFormFrequencies_FrequencyRank");
        });

        modelBuilder.Entity<JmDictWordFrequencyByType>(entity =>
        {
            entity.ToTable("WordFrequenciesByType", "jmdict");
            entity.HasKey(e => new { e.MediaType, e.WordId });

            entity.Property(e => e.MediaType).HasColumnType("smallint");

            entity.HasIndex(e => new { e.MediaType, e.FrequencyRank })
                  .HasDatabaseName("IX_WordFrequenciesByType_MediaType_FrequencyRank");

            entity.HasIndex(e => e.WordId)
                  .HasDatabaseName("IX_WordFrequenciesByType_WordId");
        });

        modelBuilder.Entity<JmDictWordFormFrequencyByType>(entity =>
        {
            entity.ToTable("WordFormFrequenciesByType", "jmdict");
            entity.HasKey(e => new { e.MediaType, e.WordId, e.ReadingIndex });

            entity.Property(e => e.MediaType).HasColumnType("smallint");

            entity.HasIndex(e => new { e.MediaType, e.FrequencyRank })
                  .HasDatabaseName("IX_WordFormFrequenciesByType_MediaType_FrequencyRank");

            entity.HasIndex(e => e.WordId)
                  .HasDatabaseName("IX_WordFormFrequenciesByType_WordId");
        });

        modelBuilder.Entity<Kanji>(entity =>
        {
            entity.ToTable("Kanji", "jmdict");
            entity.HasKey(e => e.Character);
            entity.Property(e => e.Character)
                  .HasColumnType("text")
                  .ValueGeneratedNever()
                  .IsRequired();

            if (isNpgsql)
            {
                entity.Property(e => e.OnReadings).HasColumnType("text[]");
                entity.Property(e => e.KunReadings).HasColumnType("text[]");
                entity.Property(e => e.Meanings).HasColumnType("text[]");
            }

            entity.Property(e => e.StrokeCount)
                  .IsRequired();

            entity.HasIndex(e => e.FrequencyRank)
                  .HasDatabaseName("IX_Kanji_FrequencyRank");

            entity.HasIndex(e => e.JlptLevel)
                  .HasDatabaseName("IX_Kanji_JlptLevel");

            entity.HasIndex(e => e.StrokeCount)
                  .HasDatabaseName("IX_Kanji_StrokeCount");
        });

        modelBuilder.Entity<WordKanji>(entity =>
        {
            entity.ToTable("WordKanji", "jmdict");
            entity.HasKey(e => new { e.WordId, e.ReadingIndex, e.KanjiCharacter, e.Position });

            entity.Property(e => e.KanjiCharacter)
                  .HasColumnType("text")
                  .IsRequired();

            entity.HasIndex(e => e.KanjiCharacter)
                  .HasDatabaseName("IX_WordKanji_KanjiCharacter");

            entity.HasIndex(e => new { e.WordId, e.ReadingIndex })
                  .HasDatabaseName("IX_WordKanji_WordId_ReadingIndex");

            entity.HasOne(e => e.Word)
                  .WithMany()
                  .HasForeignKey(e => e.WordId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Kanji)
                  .WithMany(k => k.WordKanjis)
                  .HasForeignKey(e => e.KanjiCharacter)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KanjiReadingWord>(entity =>
        {
            entity.ToTable("KanjiReadingWords", "jmdict");
            entity.HasKey(e => new { e.KanjiCharacter, e.Reading, e.WordId, e.ReadingIndex });

            entity.Property(e => e.KanjiCharacter).HasColumnType("text").IsRequired();
            entity.Property(e => e.Reading).HasColumnType("text").IsRequired();

            entity.HasIndex(e => e.WordId)
                  .HasDatabaseName("IX_KanjiReadingWords_WordId");

            entity.HasIndex(e => new { e.KanjiCharacter, e.Reading })
                  .HasDatabaseName("IX_KanjiReadingWords_KanjiCharacter_Reading");
        });

        modelBuilder.Entity<KanjiComponent>(entity =>
        {
            entity.ToTable("KanjiComponents", "jmdict");
            entity.HasKey(e => new { e.KanjiCharacter, e.NodeIndex });

            entity.Property(e => e.KanjiCharacter).HasColumnType("text").IsRequired();
            entity.Property(e => e.Component).HasColumnType("text").IsRequired();
            entity.Property(e => e.Original).HasColumnType("text");

            entity.HasIndex(e => e.Component)
                  .HasDatabaseName("IX_KanjiComponents_Component");

            entity.HasIndex(e => e.Original)
                  .HasDatabaseName("IX_KanjiComponents_Original");
        });

        modelBuilder.Entity<KanjiStrokes>(entity =>
        {
            entity.ToTable("KanjiStrokes", "jmdict");
            entity.HasKey(e => e.Character);
            entity.Property(e => e.Character)
                  .HasColumnType("text")
                  .ValueGeneratedNever()
                  .IsRequired();

            if (isNpgsql)
            {
                entity.Property(e => e.Paths).HasColumnType("text[]");
                entity.Property(e => e.NumberPositions).HasColumnType("real[]");
                entity.Property(e => e.StrokeTypes).HasColumnType("text[]");
                entity.Property(e => e.StrokeComponents).HasColumnType("smallint[]");
            }
        });

        modelBuilder.Entity<KanjiStrokeVariant>(entity =>
        {
            entity.ToTable("KanjiStrokeVariants", "jmdict");
            entity.HasKey(e => new { e.Character, e.Variant });
            entity.Property(e => e.Character).HasColumnType("text").IsRequired();
            entity.Property(e => e.Variant).HasColumnType("text").IsRequired();

            if (isNpgsql)
            {
                entity.Property(e => e.Paths).HasColumnType("text[]");
                entity.Property(e => e.StrokeTypes).HasColumnType("text[]");
            }
        });

        modelBuilder.Entity<KanjiAnchorWord>(entity =>
        {
            entity.ToTable("KanjiAnchorWords", "jmdict");
            entity.HasKey(e => e.KanjiCharacter);
            entity.Property(e => e.KanjiCharacter)
                  .HasColumnType("text")
                  .ValueGeneratedNever()
                  .IsRequired();
            entity.Property(e => e.Notes).HasColumnType("text");

            entity.HasIndex(e => new { e.WordId, e.ReadingIndex })
                  .HasDatabaseName("IX_KanjiAnchorWords_WordId_ReadingIndex");
        });

        modelBuilder.Entity<JmDictWordComposition>(entity =>
        {
            entity.ToTable("WordCompositions", "jmdict");
            entity.HasKey(e => new { e.WordId, e.ReadingIndex, e.Position });

            entity.Property(e => e.ComponentSurface)
                  .HasColumnType("text")
                  .IsRequired();

            entity.HasIndex(e => new { e.WordId, e.ReadingIndex })
                  .HasDatabaseName("IX_WordComposition_WordId_ReadingIndex");

            entity.HasIndex(e => e.ComponentWordId)
                  .HasDatabaseName("IX_WordComposition_ComponentWordId");

            entity.HasOne(e => e.Word)
                  .WithMany()
                  .HasForeignKey(e => e.WordId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Component)
                  .WithMany()
                  .HasForeignKey(e => e.ComponentWordId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<JmDictWordDerivation>(entity =>
        {
            entity.ToTable("WordDerivations", "jmdict");
            entity.HasKey(e => e.DerivationId);
            entity.Property(e => e.DerivationId).ValueGeneratedOnAdd();

            entity.Property(e => e.Category).HasColumnType("smallint");
            entity.Property(e => e.Source).HasColumnType("smallint");
            entity.Property(e => e.Direction).HasColumnType("smallint");

            entity.HasIndex(e => new { e.DerivedWordId, e.DerivedReadingIndex })
                  .HasDatabaseName("IX_WordDerivations_Derived");

            entity.HasIndex(e => new { e.BaseWordId, e.BaseReadingIndex })
                  .HasDatabaseName("IX_WordDerivations_Base");

            entity.HasIndex(e => new { e.BaseWordId, e.BaseReadingIndex, e.DerivedWordId, e.DerivedReadingIndex, e.Category })
                  .IsUnique()
                  .HasDatabaseName("IX_WordDerivations_Pair");
        });

        modelBuilder.Entity<JmDictWordFormRedundancy>(entity =>
        {
            entity.ToTable("WordFormRedundancies", "jmdict");
            entity.HasKey(e => new { e.WordId, e.SourceReadingIndex, e.TargetReadingIndex });
        });

        modelBuilder.Entity<ExampleSentence>(entity =>
        {
            entity.ToTable("ExampleSentences", "jiten");
            entity.HasKey(e => e.SentenceId);
            entity.Property(e => e.SentenceId).ValueGeneratedOnAdd();
            entity.Property(e => e.Text).IsRequired();
            entity.Property(e => e.Tokens).IsRequired();
            entity.Property(e => e.WordKeys).IsRequired();

            entity.HasIndex(e => e.DeckId).HasDatabaseName("IX_ExampleSentence_DeckId");

            if (isNpgsql)
            {
                entity.Property(e => e.WordKeys).HasColumnType("integer[]");
                entity.HasIndex(e => e.WordKeys)
                      .HasMethod("gin")
                      .HasDatabaseName("IX_ExampleSentence_WordKeys");
            }

            entity.HasOne(e => e.Deck)
                  .WithMany(d => d.ExampleSentences)
                  .HasForeignKey(e => e.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Tag>(entity =>
        {
            entity.ToTable("Tags", "jiten");
            entity.HasKey(t => t.TagId);
            entity.Property(t => t.TagId).ValueGeneratedOnAdd();
            entity.Property(t => t.Name).IsRequired().HasMaxLength(50);

            entity.HasIndex(t => t.Name)
                  .IsUnique()
                  .HasDatabaseName("IX_Tags_Name");
        });

        modelBuilder.Entity<DeckGenre>(entity =>
        {
            entity.ToTable("DeckGenres", "jiten");
            entity.HasKey(dg => new { dg.DeckId, dg.Genre });

            entity.HasIndex(dg => dg.Genre)
                  .HasDatabaseName("IX_DeckGenres_Genre");

            entity.HasIndex(dg => dg.DeckId)
                  .HasDatabaseName("IX_DeckGenres_DeckId");

            entity.HasOne(dg => dg.Deck)
                  .WithMany(d => d.DeckGenres)
                  .HasForeignKey(dg => dg.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckTag>(entity =>
        {
            entity.ToTable("DeckTags", "jiten");
            entity.HasKey(dt => new { dt.DeckId, dt.TagId });

            entity.HasIndex(dt => dt.TagId)
                  .HasDatabaseName("IX_DeckTags_TagId");

            entity.HasIndex(dt => dt.Percentage)
                  .HasDatabaseName("IX_DeckTags_Percentage");

            entity.HasOne(dt => dt.Deck)
                  .WithMany(d => d.DeckTags)
                  .HasForeignKey(dt => dt.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(dt => dt.Tag)
                  .WithMany(t => t.DeckTags)
                  .HasForeignKey(dt => dt.TagId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.ToTable(t => t.HasCheckConstraint("CK_DeckTags_Percentage", "\"Percentage\" >= 0 AND \"Percentage\" <= 100"));
        });

        modelBuilder.Entity<ExternalGenreMapping>(entity =>
        {
            entity.ToTable("ExternalGenreMappings", "jiten");
            entity.HasKey(e => e.ExternalGenreMappingId);
            entity.Property(e => e.ExternalGenreMappingId).ValueGeneratedOnAdd();

            entity.Property(e => e.Provider).IsRequired();
            entity.Property(e => e.ExternalGenreName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.JitenGenre).IsRequired();

            entity.HasIndex(e => new { e.Provider, e.ExternalGenreName, e.JitenGenre })
                  .IsUnique()
                  .HasDatabaseName("IX_ExternalGenreMapping_Provider_ExternalName_JitenGenre");

            entity.HasIndex(e => new { e.Provider, e.ExternalGenreName })
                  .HasDatabaseName("IX_ExternalGenreMapping_Provider_ExternalName");
        });

        modelBuilder.Entity<ExternalTagMapping>(entity =>
        {
            entity.ToTable("ExternalTagMappings", "jiten");
            entity.HasKey(e => e.ExternalTagMappingId);
            entity.Property(e => e.ExternalTagMappingId).ValueGeneratedOnAdd();

            entity.Property(e => e.Provider).IsRequired();
            entity.Property(e => e.ExternalTagName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.TagId).IsRequired();

            entity.HasIndex(e => new { e.Provider, e.ExternalTagName, e.TagId })
                  .IsUnique()
                  .HasDatabaseName("IX_ExternalTagMapping_Provider_ExternalName_TagId");

            entity.HasIndex(e => new { e.Provider, e.ExternalTagName })
                  .HasDatabaseName("IX_ExternalTagMapping_Provider_ExternalName");

            entity.HasOne(e => e.Tag)
                  .WithMany()
                  .HasForeignKey(e => e.TagId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeckRelationship>(entity =>
        {
            entity.ToTable("DeckRelationships", "jiten");
            entity.HasKey(dr => new { dr.SourceDeckId, dr.TargetDeckId, dr.RelationshipType });

            entity.HasOne(dr => dr.SourceDeck)
                  .WithMany(d => d.RelationshipsAsSource)
                  .HasForeignKey(dr => dr.SourceDeckId)
                  .HasConstraintName("FK_DeckRelationships_Decks_SourceDeckId")
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(dr => dr.TargetDeck)
                  .WithMany(d => d.RelationshipsAsTarget)
                  .HasForeignKey(dr => dr.TargetDeckId)
                  .HasConstraintName("FK_DeckRelationships_Decks_TargetDeckId")
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(dr => dr.SourceDeckId).HasDatabaseName("IX_DeckRelationships_SourceDeckId");
            entity.HasIndex(dr => dr.TargetDeckId).HasDatabaseName("IX_DeckRelationships_TargetDeckId");
        });

        modelBuilder.Entity<DeckRelationshipOverride>(entity =>
        {
            entity.ToTable("DeckRelationshipOverrides", "jiten");
            entity.HasKey(o => new { o.LowDeckId, o.HighDeckId });

            entity.HasOne<Deck>()
                  .WithMany()
                  .HasForeignKey(o => o.LowDeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<Deck>()
                  .WithMany()
                  .HasForeignKey(o => o.HighDeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(o => o.HighDeckId).HasDatabaseName("IX_DeckRelationshipOverrides_HighDeckId");
        });

        modelBuilder.Entity<MetadataEdit>(entity =>
        {
            entity.ToTable("MetadataEdits", "jiten");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Fields).HasConversion<int>();
            if (isNpgsql)
            {
                entity.Property(e => e.ChangesJson).HasColumnType("jsonb");
                entity.Property(e => e.SourcesJson).HasColumnType("jsonb");
            }

            entity.HasOne(e => e.Deck)
                  .WithMany()
                  .HasForeignKey(e => e.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("IX_MetadataEdits_Status_CreatedAt");
            entity.HasIndex(e => new { e.DeckId, e.CreatedAt }).HasDatabaseName("IX_MetadataEdits_DeckId_CreatedAt");
            entity.HasIndex(e => new { e.UserId, e.CreatedAt }).HasDatabaseName("IX_MetadataEdits_UserId_CreatedAt");
            entity.HasIndex(e => e.SubmissionId).HasDatabaseName("IX_MetadataEdits_SubmissionId");
        });

        modelBuilder.Entity<MetadataEditCheck>(entity =>
        {
            entity.ToTable("MetadataEditChecks", "jiten");
            entity.HasKey(c => c.Id);
            entity.HasOne(c => c.Edit)
                  .WithMany(e => e.Checks)
                  .HasForeignKey(c => c.MetadataEditId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(c => new { c.MetadataEditId, c.UserId }).IsUnique().HasDatabaseName("IX_MetadataEditChecks_Edit_User");
            entity.HasIndex(c => new { c.UserId, c.CreatedAt }).HasDatabaseName("IX_MetadataEditChecks_UserId_CreatedAt");
        });

        modelBuilder.Entity<DeckMetadataExclusion>(entity =>
        {
            entity.ToTable("DeckMetadataExclusions", "jiten");
            entity.HasKey(x => x.Id);
            entity.HasOne<Deck>()
                  .WithMany()
                  .HasForeignKey(x => x.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.DeckId, x.Kind, x.Value }).IsUnique().HasDatabaseName("IX_DeckMetadataExclusions_Deck_Kind_Value");
        });

        modelBuilder.Entity<MetadataEditSettings>(entity =>
        {
            entity.ToTable("MetadataEditSettings", "jiten");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<MetadataContributor>(entity =>
        {
            entity.ToTable("MetadataContributors", "jiten");
            entity.HasKey(x => x.UserId);
            entity.Property(x => x.UserId).HasMaxLength(450);
        });

        modelBuilder.Entity<Franchise>(entity =>
        {
            entity.ToTable("Franchises", "jiten");
            entity.HasKey(f => f.FranchiseId);
            entity.Property(f => f.FranchiseId).ValueGeneratedOnAdd();
            entity.Property(f => f.OriginalTitle).IsRequired().HasMaxLength(GroupTitles.MaxLength);
            entity.Property(f => f.RomajiTitle).HasMaxLength(GroupTitles.MaxLength);
            entity.Property(f => f.EnglishTitle).HasMaxLength(GroupTitles.MaxLength);
            entity.Property(f => f.NameIsManual).HasDefaultValue(false);

            entity.HasMany(f => f.Decks)
                  .WithOne(d => d.Franchise)
                  .HasForeignKey(d => d.FranchiseId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Deck>().HasIndex(d => d.FranchiseId).HasDatabaseName("IX_Decks_FranchiseId");

        modelBuilder.Entity<FranchiseMember>(entity =>
        {
            entity.ToTable("FranchiseMembers", "jiten");
            entity.HasKey(m => m.DeckId);

            entity.HasOne(m => m.Deck)
                  .WithOne()
                  .HasForeignKey<FranchiseMember>(m => m.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(m => m.Franchise)
                  .WithMany()
                  .HasForeignKey(m => m.FranchiseId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(m => m.FranchiseId).HasDatabaseName("IX_FranchiseMembers_FranchiseId");
        });

        modelBuilder.Entity<Series>(entity =>
        {
            entity.ToTable("Series", "jiten");
            entity.HasKey(s => s.SeriesId);
            entity.Property(s => s.SeriesId).ValueGeneratedOnAdd();
            entity.Property(s => s.OriginalTitle).IsRequired().HasMaxLength(GroupTitles.MaxLength);
            entity.Property(s => s.RomajiTitle).HasMaxLength(GroupTitles.MaxLength);
            entity.Property(s => s.EnglishTitle).HasMaxLength(GroupTitles.MaxLength);
        });

        modelBuilder.Entity<SeriesMember>(entity =>
        {
            entity.ToTable("SeriesMembers", "jiten");
            entity.HasKey(m => new { m.SeriesId, m.DeckId });

            entity.HasOne(m => m.Series)
                  .WithMany(s => s.Members)
                  .HasForeignKey(m => m.SeriesId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(m => m.Deck)
                  .WithMany(d => d.SeriesMemberships)
                  .HasForeignKey(m => m.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(m => m.DeckId).HasDatabaseName("IX_SeriesMembers_DeckId");
        });

        modelBuilder.Entity<FranchiseSuggestionDismissal>(entity =>
        {
            entity.ToTable("FranchiseSuggestionDismissals", "jiten");
            entity.HasKey(x => new { x.DeckId, x.RootKey });
            entity.Property(x => x.RootKey).HasMaxLength(200);

            entity.HasOne(x => x.Deck)
                  .WithMany()
                  .HasForeignKey(x => x.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WordSet>(entity =>
        {
            entity.ToTable("WordSets", "jiten");
            entity.HasKey(ws => ws.SetId);
            entity.Property(ws => ws.Slug).HasMaxLength(50).IsRequired();
            entity.Property(ws => ws.Name).HasMaxLength(100).IsRequired();
            entity.Property(ws => ws.CreatedAt).IsRequired();
            entity.HasIndex(ws => ws.Slug).IsUnique().HasDatabaseName("IX_WordSet_Slug");
            if (isNpgsql)
                entity.Property(ws => ws.RuleJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<WordSetExclusion>(entity =>
        {
            entity.ToTable("WordSetExclusions", "jiten");
            entity.HasKey(e => new { e.SetId, e.WordId, e.ReadingIndex });
            entity.HasOne(e => e.Set)
                  .WithMany(ws => ws.Exclusions)
                  .HasForeignKey(e => e.SetId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WordSetMember>(entity =>
        {
            entity.ToTable("WordSetMembers", "jiten");
            entity.HasKey(wsm => new { wsm.SetId, wsm.WordId, wsm.ReadingIndex });
            entity.HasOne(wsm => wsm.Set)
                  .WithMany(ws => ws.Members)
                  .HasForeignKey(wsm => wsm.SetId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(wsm => new { wsm.WordId, wsm.ReadingIndex })
                  .HasDatabaseName("IX_WordSetMember_WordId_ReadingIndex");
        });

        modelBuilder.Entity<MediaRequest>(entity =>
        {
            entity.ToTable("MediaRequests", "jiten");
            entity.HasKey(mr => mr.Id);
            entity.Property(mr => mr.Id).ValueGeneratedOnAdd();
            entity.Property(mr => mr.Title).IsRequired().HasColumnType("text");
            entity.ToTable(t => t.HasCheckConstraint("CK_MediaRequests_Title_Length", "length(\"Title\") <= 300"));
            entity.Property(mr => mr.Kind).IsRequired().HasDefaultValue(MediaRequestKind.New).HasSentinel(default(MediaRequestKind));
            entity.Property(mr => mr.MediaType).IsRequired();
            entity.Property(mr => mr.ExternalUrl).HasMaxLength(500);
            entity.Property(mr => mr.Description).HasMaxLength(1000);
            entity.Property(mr => mr.Status).IsRequired();
            entity.Property(mr => mr.AdminNote).HasMaxLength(500);
            entity.Property(mr => mr.RequesterId).IsRequired().HasMaxLength(36);
            entity.Property(mr => mr.UpvoteCount).HasDefaultValue(0);
            entity.Property(mr => mr.BoostCount).HasDefaultValue(0);
            entity.Property(mr => mr.CreatedAt).IsRequired();
            entity.Property(mr => mr.UpdatedAt).IsRequired();
            entity.Property(mr => mr.OriginalTitle).HasMaxLength(500);
            entity.Property(mr => mr.RomajiTitle).HasMaxLength(500);
            entity.Property(mr => mr.EnglishTitle).HasMaxLength(500);
            entity.Property(mr => mr.MetadataStatus).HasDefaultValue(MediaRequestMetadataStatus.None);

            // SetNull, not Restrict: deleting a deck must not be blocked by, or cascade into, request history.
            // An Update request whose target was deleted therefore has a null TargetDeckId, which read paths handle.
            entity.HasOne(mr => mr.TargetDeck)
                  .WithMany()
                  .HasForeignKey(mr => mr.TargetDeckId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(mr => mr.FulfilledDeck)
                  .WithMany()
                  .HasForeignKey(mr => mr.FulfilledDeckId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(mr => mr.PossibleDuplicateOfRequest)
                  .WithMany()
                  .HasForeignKey(mr => mr.PossibleDuplicateOfRequestId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(mr => mr.PossibleDuplicateDeck)
                  .WithMany()
                  .HasForeignKey(mr => mr.PossibleDuplicateDeckId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.Property(mr => mr.DuplicateFlagDismissed).HasDefaultValue(false);

            if (isNpgsql)
            {
                entity.HasIndex(mr => new { mr.Status, mr.UpvoteCount })
                      .IsDescending(false, true)
                      .HasDatabaseName("IX_MediaRequest_Status_UpvoteCount");
                entity.HasIndex(mr => new { mr.Status, mr.CreatedAt })
                      .IsDescending(false, true)
                      .HasDatabaseName("IX_MediaRequest_Status_CreatedAt");
            }
            else
            {
                entity.HasIndex(mr => new { mr.Status, mr.UpvoteCount })
                      .HasDatabaseName("IX_MediaRequest_Status_UpvoteCount");
                entity.HasIndex(mr => new { mr.Status, mr.CreatedAt })
                      .HasDatabaseName("IX_MediaRequest_Status_CreatedAt");
            }
            entity.HasIndex(mr => mr.MediaType)
                  .HasDatabaseName("IX_MediaRequest_MediaType");
            entity.HasIndex(mr => mr.RequesterId)
                  .HasDatabaseName("IX_MediaRequest_RequesterId");
            entity.HasIndex(mr => mr.Title)
                  .HasDatabaseName("IX_MediaRequest_Title");
            entity.HasIndex(mr => mr.Kind)
                  .HasDatabaseName("IX_MediaRequest_Kind");
            entity.HasIndex(mr => mr.TargetDeckId)
                  .HasDatabaseName("IX_MediaRequest_TargetDeckId");
        });

        modelBuilder.Entity<MediaRequestGenre>(entity =>
        {
            entity.ToTable("MediaRequestGenres", "jiten");
            entity.HasKey(g => new { g.MediaRequestId, g.Genre });

            entity.HasIndex(g => g.Genre)
                  .HasDatabaseName("IX_MediaRequestGenres_Genre");

            entity.HasOne(g => g.MediaRequest)
                  .WithMany(mr => mr.Genres)
                  .HasForeignKey(g => g.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaRequestTitle>(entity =>
        {
            entity.ToTable("MediaRequestTitles", "jiten");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Title).IsRequired().HasColumnType("text");
            entity.ToTable(t => t.HasCheckConstraint("CK_MediaRequestTitles_Title_Length", "length(\"Title\") <= 500"));

            entity.HasIndex(t => t.MediaRequestId)
                  .HasDatabaseName("IX_MediaRequestTitles_MediaRequestId");

            entity.HasOne(t => t.MediaRequest)
                  .WithMany(mr => mr.Titles)
                  .HasForeignKey(t => t.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaRequestLink>(entity =>
        {
            entity.ToTable("MediaRequestLinks", "jiten");
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Url).IsRequired().HasMaxLength(500);

            entity.HasIndex(l => l.MediaRequestId)
                  .HasDatabaseName("IX_MediaRequestLinks_MediaRequestId");
            entity.HasIndex(l => l.LinkType)
                  .HasDatabaseName("IX_MediaRequestLinks_LinkType");

            entity.HasOne(l => l.MediaRequest)
                  .WithMany(mr => mr.Links)
                  .HasForeignKey(l => l.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaRequestTag>(entity =>
        {
            entity.ToTable("MediaRequestTags", "jiten");
            entity.HasKey(t => new { t.MediaRequestId, t.TagId });

            entity.HasIndex(t => t.TagId)
                  .HasDatabaseName("IX_MediaRequestTags_TagId");

            entity.HasOne(t => t.MediaRequest)
                  .WithMany(mr => mr.Tags)
                  .HasForeignKey(t => t.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(t => t.Tag)
                  .WithMany()
                  .HasForeignKey(t => t.TagId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaRequestUpvote>(entity =>
        {
            entity.ToTable("MediaRequestUpvotes", "jiten");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Id).ValueGeneratedOnAdd();
            entity.Property(u => u.UserId).IsRequired().HasMaxLength(36);
            entity.Property(u => u.CreatedAt).IsRequired();

            entity.HasOne(u => u.MediaRequest)
                  .WithMany(mr => mr.Upvotes)
                  .HasForeignKey(u => u.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(u => new { u.MediaRequestId, u.UserId })
                  .IsUnique()
                  .HasDatabaseName("IX_MediaRequestUpvote_RequestId_UserId");
            // The "voted on" tab seeks by user, which the request-leading unique index cannot serve.
            entity.HasIndex(u => new { u.UserId, u.MediaRequestId })
                  .HasDatabaseName("IX_MediaRequestUpvote_UserId_RequestId");
        });

        modelBuilder.Entity<MediaRequestBoost>(entity =>
        {
            entity.ToTable("MediaRequestBoosts", "jiten");
            entity.HasKey(b => b.Id);
            entity.Property(b => b.Id).ValueGeneratedOnAdd();
            entity.Property(b => b.UserId).IsRequired().HasMaxLength(36);
            entity.Property(b => b.CreatedAt).IsRequired();

            entity.HasOne(b => b.MediaRequest)
                  .WithMany(mr => mr.Boosts)
                  .HasForeignKey(b => b.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(b => new { b.MediaRequestId, b.UserId })
                  .HasDatabaseName("IX_MediaRequestBoost_RequestId_UserId");
            entity.HasIndex(b => new { b.UserId, b.CreatedAt })
                  .HasDatabaseName("IX_MediaRequestBoost_UserId_CreatedAt");
        });

        modelBuilder.Entity<MediaRequestSubscription>(entity =>
        {
            entity.ToTable("MediaRequestSubscriptions", "jiten");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id).ValueGeneratedOnAdd();
            entity.Property(s => s.UserId).IsRequired().HasMaxLength(36);
            entity.Property(s => s.CreatedAt).IsRequired();

            entity.HasOne(s => s.MediaRequest)
                  .WithMany(mr => mr.Subscriptions)
                  .HasForeignKey(s => s.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(s => new { s.MediaRequestId, s.UserId })
                  .IsUnique()
                  .HasDatabaseName("IX_MediaRequestSubscription_RequestId_UserId");
        });

        modelBuilder.Entity<MediaRequestComment>(entity =>
        {
            entity.ToTable("MediaRequestComments", "jiten");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedOnAdd();
            entity.Property(c => c.UserId).IsRequired().HasMaxLength(36);
            entity.Property(c => c.Text).HasMaxLength(500);
            entity.Property(c => c.ParentCommentId);
            entity.Property(c => c.CreatedAt).IsRequired();
            entity.Property(c => c.UpdatedAt);

            entity.HasOne(c => c.MediaRequest)
                  .WithMany(mr => mr.Comments)
                  .HasForeignKey(c => c.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(c => c.ParentComment)
                  .WithMany(c => c.AdminComments)
                  .HasForeignKey(c => c.ParentCommentId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(c => c.MediaRequestId)
                  .HasDatabaseName("IX_MediaRequestComment_MediaRequestId");
            entity.HasIndex(c => c.UserId)
                  .HasDatabaseName("IX_MediaRequestComment_UserId");
            entity.HasIndex(c => c.ParentCommentId)
                  .HasDatabaseName("IX_MediaRequestComment_ParentCommentId");
        });

        modelBuilder.Entity<MediaRequestUpload>(entity =>
        {
            entity.ToTable("MediaRequestUploads", "jiten");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Id).ValueGeneratedOnAdd();
            entity.Property(u => u.FileName).IsRequired().HasMaxLength(255);
            entity.Property(u => u.StoragePath).IsRequired().HasMaxLength(500);
            entity.Property(u => u.FileSize).IsRequired();
            entity.Property(u => u.OriginalFileCount).HasDefaultValue(1);
            entity.Property(u => u.CreatedAt).IsRequired();
            entity.Property(u => u.AdminReviewed).HasDefaultValue(false);
            entity.Property(u => u.AdminNote).HasMaxLength(500);
            entity.Property(u => u.FileDeleted).HasDefaultValue(false);

            entity.HasOne(u => u.Comment)
                  .WithOne(c => c.Upload)
                  .HasForeignKey<MediaRequestUpload>(u => u.MediaRequestCommentId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(u => u.MediaRequest)
                  .WithMany(mr => mr.Uploads)
                  .HasForeignKey(u => u.MediaRequestId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(u => u.MediaRequestCommentId)
                  .IsUnique()
                  .HasDatabaseName("IX_MediaRequestUpload_CommentId");
            entity.HasIndex(u => u.MediaRequestId)
                  .HasDatabaseName("IX_MediaRequestUpload_RequestId");
        });

        modelBuilder.Entity<RequestActivityLog>(entity =>
        {
            entity.ToTable("RequestActivityLogs", "jiten");
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Id).ValueGeneratedOnAdd();
            entity.Property(l => l.UserId).IsRequired().HasMaxLength(36);
            entity.Property(l => l.Action).IsRequired();
            entity.Property(l => l.TargetUserId).HasMaxLength(36);
            entity.Property(l => l.Detail).HasMaxLength(1000);
            entity.Property(l => l.IpAddress).HasMaxLength(45);
            entity.Property(l => l.CreatedAt).IsRequired();

            entity.HasIndex(l => new { l.MediaRequestId, l.CreatedAt })
                  .HasDatabaseName("IX_RequestActivityLog_RequestId_CreatedAt");
            entity.HasIndex(l => new { l.UserId, l.CreatedAt })
                  .HasDatabaseName("IX_RequestActivityLog_UserId_CreatedAt");
            entity.HasIndex(l => new { l.Action, l.CreatedAt })
                  .HasDatabaseName("IX_RequestActivityLog_Action_CreatedAt");
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("Notifications", "jiten");
            entity.HasKey(n => n.Id);
            entity.Property(n => n.Id).ValueGeneratedOnAdd();
            entity.Property(n => n.UserId).IsRequired().HasMaxLength(36);
            entity.Property(n => n.Type).IsRequired();
            entity.Property(n => n.Title).IsRequired().HasMaxLength(200);
            entity.Property(n => n.Message).IsRequired().HasMaxLength(500);
            entity.Property(n => n.LinkUrl).HasMaxLength(300);
            entity.Property(n => n.IsRead).HasDefaultValue(false);
            entity.Property(n => n.CreatedAt).IsRequired();
            entity.Property(n => n.GroupKey).HasMaxLength(100);
            entity.Property(n => n.GroupCount).HasDefaultValue(1);

            if (isNpgsql)
            {
                entity.HasIndex(n => new { n.UserId, n.IsRead, n.CreatedAt })
                      .IsDescending(false, false, true)
                      .HasDatabaseName("IX_Notification_UserId_IsRead_CreatedAt");
            }
            else
            {
                entity.HasIndex(n => new { n.UserId, n.IsRead, n.CreatedAt })
                      .HasDatabaseName("IX_Notification_UserId_IsRead_CreatedAt");
            }
            entity.HasIndex(n => n.CreatedAt)
                  .HasDatabaseName("IX_Notification_CreatedAt");
        });

        modelBuilder.Entity<SiteUpdate>(entity =>
        {
            entity.ToTable("SiteUpdates", "jiten");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Id).ValueGeneratedOnAdd();
            entity.Property(u => u.Title).IsRequired().HasMaxLength(200);
            entity.Property(u => u.BodyMarkdown).IsRequired();
            entity.Property(u => u.NotificationTeaser).HasMaxLength(300);
            entity.Property(u => u.CreatedAt).IsRequired();

            if (isNpgsql)
            {
                entity.HasIndex(u => u.PublishedAt)
                      .IsDescending(true)
                      .HasDatabaseName("IX_SiteUpdate_PublishedAt");
            }
            else
            {
                entity.HasIndex(u => u.PublishedAt)
                      .HasDatabaseName("IX_SiteUpdate_PublishedAt");
            }
        });

        modelBuilder.Entity<Poll>(entity =>
        {
            entity.ToTable("Polls", "jiten");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).ValueGeneratedOnAdd();
            entity.Property(p => p.Question).IsRequired().HasMaxLength(300);
            entity.Property(p => p.DescriptionMarkdown).HasMaxLength(2000);
            entity.Property(p => p.MaxSelections).IsRequired().HasDefaultValue(1);
            entity.Property(p => p.CreatedAt).IsRequired();

            entity.HasMany(p => p.Options)
                  .WithOne(o => o.Poll)
                  .HasForeignKey(o => o.PollId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(p => p.PublishedAt).HasDatabaseName("IX_Poll_PublishedAt");
        });

        modelBuilder.Entity<PollOption>(entity =>
        {
            entity.ToTable("PollOptions", "jiten");
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Id).ValueGeneratedOnAdd();
            entity.Property(o => o.Text).IsRequired().HasMaxLength(200);
            entity.Property(o => o.SortOrder).IsRequired();

            entity.HasIndex(o => o.PollId).HasDatabaseName("IX_PollOption_PollId");
        });

        modelBuilder.Entity<PollVote>(entity =>
        {
            entity.ToTable("PollVotes", "jiten");
            entity.HasKey(v => new { v.PollId, v.UserId, v.OptionId });
            entity.Property(v => v.UserId).IsRequired().HasMaxLength(450);
            entity.Property(v => v.CreatedAt).IsRequired();

            entity.HasOne<Poll>()
                  .WithMany()
                  .HasForeignKey(v => v.PollId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<PollOption>()
                  .WithMany()
                  .HasForeignKey(v => v.OptionId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(v => new { v.PollId, v.OptionId }).HasDatabaseName("IX_PollVote_PollId_OptionId");
        });

        modelBuilder.Entity<CommunityList>(entity =>
        {
            entity.ToTable("CommunityLists", "jiten");
            entity.HasKey(l => l.ListId);
            entity.Property(l => l.ListId).ValueGeneratedOnAdd();
            entity.Property(l => l.OwnerId).IsRequired().HasMaxLength(36);
            entity.Property(l => l.Name).IsRequired().HasMaxLength(CommunityList.MaxNameLength);
            entity.Property(l => l.Description).HasMaxLength(CommunityList.MaxDescriptionLength);
            entity.Property(l => l.Slug).IsRequired().HasMaxLength(CommunityList.MaxSlugLength);
            entity.Property(l => l.FavouriteCount).HasDefaultValue(0);
            entity.Property(l => l.FavouriteMilestoneNotified).HasDefaultValue(0);
            entity.Property(l => l.ItemCount).HasDefaultValue(0);
            entity.Property(l => l.CreatedAt).IsRequired();
            entity.Property(l => l.UpdatedAt).IsRequired();

            if (isNpgsql)
            {
                entity.HasIndex(l => new { l.Status, l.FavouriteCount })
                      .IsDescending(false, true)
                      .HasDatabaseName("IX_CommunityList_Status_FavouriteCount");
                entity.HasIndex(l => new { l.Status, l.PublishedAt })
                      .IsDescending(false, true)
                      .HasDatabaseName("IX_CommunityList_Status_PublishedAt");
                entity.HasIndex(l => new { l.Status, l.UpdatedAt })
                      .IsDescending(false, true)
                      .HasDatabaseName("IX_CommunityList_Status_UpdatedAt");
            }
            else
            {
                entity.HasIndex(l => new { l.Status, l.FavouriteCount })
                      .HasDatabaseName("IX_CommunityList_Status_FavouriteCount");
                entity.HasIndex(l => new { l.Status, l.PublishedAt })
                      .HasDatabaseName("IX_CommunityList_Status_PublishedAt");
                entity.HasIndex(l => new { l.Status, l.UpdatedAt })
                      .HasDatabaseName("IX_CommunityList_Status_UpdatedAt");
            }
            entity.HasIndex(l => l.OwnerId).HasDatabaseName("IX_CommunityList_OwnerId");
        });

        modelBuilder.Entity<CommunityListItem>(entity =>
        {
            entity.ToTable("CommunityListItems", "jiten");
            entity.HasKey(i => new { i.ListId, i.DeckId });
            entity.Property(i => i.Note).HasMaxLength(CommunityListItem.MaxNoteLength);

            entity.HasOne(i => i.List)
                  .WithMany(l => l.Items)
                  .HasForeignKey(i => i.ListId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(i => i.Deck)
                  .WithMany()
                  .HasForeignKey(i => i.DeckId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(i => new { i.ListId, i.Position }).HasDatabaseName("IX_CommunityListItem_ListId_Position");
            entity.HasIndex(i => i.DeckId).HasDatabaseName("IX_CommunityListItem_DeckId");
        });

        modelBuilder.Entity<CommunityListGenre>(entity =>
        {
            entity.ToTable("CommunityListGenres", "jiten");
            entity.HasKey(g => new { g.ListId, g.Genre });

            entity.HasOne(g => g.List)
                  .WithMany(l => l.Genres)
                  .HasForeignKey(g => g.ListId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(g => new { g.Genre, g.ListId }).HasDatabaseName("IX_CommunityListGenre_Genre_ListId");
        });

        modelBuilder.Entity<CommunityListTag>(entity =>
        {
            entity.ToTable("CommunityListTags", "jiten");
            entity.HasKey(t => new { t.ListId, t.TagId });

            entity.HasOne(t => t.List)
                  .WithMany(l => l.Tags)
                  .HasForeignKey(t => t.ListId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(t => t.Tag)
                  .WithMany()
                  .HasForeignKey(t => t.TagId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(t => new { t.TagId, t.ListId }).HasDatabaseName("IX_CommunityListTag_TagId_ListId");
        });

        modelBuilder.Entity<CommunityListFavourite>(entity =>
        {
            entity.ToTable("CommunityListFavourites", "jiten");
            entity.HasKey(f => new { f.ListId, f.UserId });
            entity.Property(f => f.UserId).IsRequired().HasMaxLength(36);
            entity.Property(f => f.CreatedAt).IsRequired();

            entity.HasOne<CommunityList>()
                  .WithMany()
                  .HasForeignKey(f => f.ListId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(f => f.UserId).HasDatabaseName("IX_CommunityListFavourite_UserId");
            entity.HasIndex(f => new { f.CreatedAt, f.ListId }).HasDatabaseName("IX_CommunityListFavourite_CreatedAt_ListId");
        });

        modelBuilder.Entity<CommunityListReport>(entity =>
        {
            entity.ToTable("CommunityListReports", "jiten");
            entity.HasKey(r => r.ReportId);
            entity.Property(r => r.ReportId).ValueGeneratedOnAdd();
            entity.Property(r => r.ReporterId).IsRequired().HasMaxLength(36);
            entity.Property(r => r.Reason).IsRequired().HasMaxLength(CommunityListReport.MaxReasonLength);
            entity.Property(r => r.ResolvedBy).HasMaxLength(36);
            entity.Property(r => r.CreatedAt).IsRequired();

            entity.HasOne<CommunityList>()
                  .WithMany()
                  .HasForeignKey(r => r.ListId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(r => new { r.ListId, r.ReporterId })
                  .IsUnique()
                  .HasFilter("\"ResolvedAt\" IS NULL")
                  .HasDatabaseName("IX_CommunityListReport_Open_ListId_ReporterId");
            entity.HasIndex(r => r.ResolvedAt).HasDatabaseName("IX_CommunityListReport_ResolvedAt");
        });

        modelBuilder.Entity<CommunityListActivityDaily>(entity =>
        {
            entity.ToTable("CommunityListActivityDaily", "jiten");
            entity.HasKey(a => new { a.ListId, a.Date });
            entity.HasOne<CommunityList>()
                  .WithMany()
                  .HasForeignKey(a => a.ListId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ForumTopic>(entity =>
        {
            entity.ToTable("ForumTopics", "jiten");
            entity.HasKey(t => new { t.Subject, t.SubjectId });
            entity.HasIndex(t => t.TopicId).IsUnique().HasDatabaseName("IX_ForumTopic_TopicId");
        });

        modelBuilder.Entity<DifficultyVote>(entity =>
        {
            entity.ToTable("DifficultyVotes", "jiten");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.IsValid).HasDefaultValue(true);
            entity.Property(e => e.Source).HasDefaultValue(DifficultyVoteSource.Manual);

            entity.HasOne(e => e.DeckLow)
                .WithMany().HasForeignKey(e => e.DeckLowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.DeckHigh)
                .WithMany().HasForeignKey(e => e.DeckHighId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.UserId).HasDatabaseName("IX_DifficultyVotes_UserId");
            entity.HasIndex(e => e.DeckLowId).HasDatabaseName("IX_DifficultyVotes_DeckLowId");
            entity.HasIndex(e => e.DeckHighId).HasDatabaseName("IX_DifficultyVotes_DeckHighId");

            if (isNpgsql)
            {
                entity.HasIndex(e => new { e.UserId, e.DeckLowId, e.DeckHighId })
                    .IsUnique()
                    .HasFilter("\"IsValid\" = true")
                    .HasDatabaseName("IX_DifficultyVotes_Unique");
            }
            else
            {
                entity.HasIndex(e => new { e.UserId, e.DeckLowId, e.DeckHighId })
                    .IsUnique()
                    .HasDatabaseName("IX_DifficultyVotes_Unique");
            }
        });

        modelBuilder.Entity<DifficultyRating>(entity =>
        {
            entity.ToTable("DifficultyRatings", "jiten");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(e => e.Deck)
                .WithMany().HasForeignKey(e => e.DeckId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.DeckId })
                .IsUnique()
                .HasDatabaseName("IX_DifficultyRatings_UserDeck");
        });

        modelBuilder.Entity<SkippedComparison>(entity =>
        {
            entity.ToTable("SkippedComparisons", "jiten");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasIndex(e => new { e.UserId, e.DeckLowId, e.DeckHighId })
                .IsUnique()
                .HasDatabaseName("IX_SkippedComparisons_UserPair");
        });

        modelBuilder.Entity<BlacklistedComparisonDeck>(entity =>
        {
            entity.ToTable("BlacklistedComparisonDecks", "jiten");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(e => e.Deck)
                .WithMany().HasForeignKey(e => e.DeckId).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.DeckId })
                .IsUnique()
                .HasDatabaseName("IX_BlacklistedComparisonDecks_UserDeck");
        });

        modelBuilder.Entity<DifficultyRankGroup>(entity =>
        {
            entity.ToTable("DifficultyRankGroups", "jiten");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasIndex(e => new { e.UserId, e.MediaTypeGroup, e.SortIndex })
                .IsUnique()
                .HasDatabaseName("IX_DifficultyRankGroups_UserGroupSort");
        });

        modelBuilder.Entity<DifficultyRankItem>(entity =>
        {
            entity.ToTable("DifficultyRankItems", "jiten");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(e => e.Group)
                .WithMany(g => g.Items)
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Deck)
                .WithMany()
                .HasForeignKey(e => e.DeckId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.DeckId })
                .IsUnique()
                .HasDatabaseName("IX_DifficultyRankItems_UserDeck");

            entity.HasIndex(e => e.GroupId)
                .HasDatabaseName("IX_DifficultyRankItems_GroupId");
        });

        base.OnModelCreating(modelBuilder);
    }
}
