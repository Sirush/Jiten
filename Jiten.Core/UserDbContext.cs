using Jiten.Core.Data;
using Jiten.Core.Data.Authentication;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Jiten.Core.Services.Popularity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Jiten.Core;

public class UserDbContext : IdentityDbContext<User>
{
    public UserDbContext()
    {
    }

    public UserDbContext(DbContextOptions<UserDbContext> options)
        : base(options)
    {
    }

    public DbSet<UserCoverage> UserCoverages { get; set; }
    public DbSet<UserCoverageChunk> UserCoverageChunks { get; set; }
    public DbSet<RefreshToken> RefreshTokens { get; set; }
    public DbSet<UserMetadata> UserMetadatas { get; set; }
    public DbSet<UserSettings> UserSettings { get; set; }
    public DbSet<ApiKey> ApiKeys { get; set; }
    public DbSet<UserDeckPreference> UserDeckPreferences { get; set; }
    public DbSet<UserMediaListEntry> UserMediaListEntries { get; set; }
    public DbSet<DeckDownload> DeckDownloads { get; set; }
    public DbSet<UserFsrsSettings> UserFsrsSettings { get; set; }
    public DbSet<UserKanjiFsrsSettings> UserKanjiFsrsSettings { get; set; }
    public DbSet<FsrsParameterHistory> FsrsParameterHistories { get; set; }

    public IQueryable<FsrsParameterBlock> ParameterBlocks(CardType cardType) => cardType switch
    {
        CardType.Word => UserFsrsSettings,
        CardType.Kanji => UserKanjiFsrsSettings,
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, null)
    };

    public DbSet<FsrsCard> FsrsCards { get; set; }
    public DbSet<FsrsReviewLog> FsrsReviewLogs { get; set; }
    public DbSet<FsrsCardArchive> FsrsCardArchives { get; set; }
    public IQueryable<FsrsCard> WordCards => FsrsCards.WhereWordCards();
    public IQueryable<FsrsCard> KanjiCards => FsrsCards.WhereKanjiCards();
    public IQueryable<FsrsCard> CardsOfType(CardType cardType) => FsrsCards.WhereCardType(cardType);

    public IQueryable<FsrsCardArchive> WordCardArchives => FsrsCardArchives.WhereWordCards();
    public IQueryable<FsrsCardArchive> KanjiCardArchives => FsrsCardArchives.WhereKanjiCards();
    public IQueryable<FsrsCardArchive> ArchivesOfType(CardType cardType) => FsrsCardArchives.WhereCardType(cardType);

    /// <summary>Filters through the Card navigation rather than from CardsOfType, so callers that read l.Card share its single join.</summary>
    public IQueryable<FsrsReviewLog> ReviewLogsOf(CardType cardType) => cardType switch
    {
        CardType.Word => FsrsReviewLogs.Where(l => l.Card.WordId != null),
        CardType.Kanji => FsrsReviewLogs.Where(l => l.Card.CardType == CardType.Kanji && l.Card.KanjiCharacter != null),
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, null)
    };

    /// <summary>Raw-SQL form of <see cref="WordCards"/> for a "FsrsCards" row aliased as <paramref name="alias"/>, or unaliased when null.</summary>
    public static string WordCardSqlFilterOn(string? alias) => alias == null ? "\"WordId\" IS NOT NULL" : $"{alias}.\"WordId\" IS NOT NULL";
    public DbSet<CardBatch> CardBatches { get; set; }
    public DbSet<ReadingCheckRun> ReadingCheckRuns { get; set; }
    public DbSet<UserReviewDaily> UserReviewDailies { get; set; }

    public DbSet<UserAccomplishment> UserAccomplishments { get; set; }
    public DbSet<UserProfile> UserProfiles { get; set; }
    public DbSet<UserPinnedDeck> UserPinnedDecks { get; set; }
    public DbSet<UserFavouriteWord> UserFavouriteWords { get; set; }
    public DbSet<UserKanjiGrid> UserKanjiGrids { get; set; }

    public DbSet<UserWordSetState> UserWordSetStates { get; set; }
    public DbSet<UserStudyDeck> UserStudyDecks { get; set; }
    public DbSet<UserStudyDeckWord> UserStudyDeckWords { get; set; }
    public DbSet<UserStudyDeckKanji> UserStudyDeckKanji { get; set; }
    public DbSet<UserExampleSentence> UserExampleSentences { get; set; }
    public DbSet<UserCustomMeaning> UserCustomMeanings { get; set; }
    public DbSet<UserKanjiNote> UserKanjiNotes { get; set; }
    public DbSet<UserHiddenDefinition> UserHiddenDefinitions { get; set; }

    public DbSet<PromoCode> PromoCodes { get; set; }
    public DbSet<UserPromoCredit> UserPromoCredits { get; set; }
    public DbSet<UserLegalDocumentState> UserLegalDocumentStates { get; set; }
    public DbSet<BillingEmailLog> BillingEmailLogs { get; set; }
    public DbSet<UserFrequencyList> UserFrequencyLists { get; set; }
    public DbSet<UserRoadmap> UserRoadmaps { get; set; }
    public DbSet<UserCardMedia> UserCardMedia { get; set; }
    public DbSet<UserVoice> UserVoices { get; set; }
    public DbSet<UserTranscription> UserTranscriptions { get; set; }
    public DbSet<UserTranscriptionPart> UserTranscriptionParts { get; set; }
    public DbSet<UserTranscriptionUsage> UserTranscriptionUsages { get; set; }

    private static void ConfigureParameterBlock<T>(EntityTypeBuilder<T> entity, bool isNpgsql, ValueConverter<string, Guid> guidToString)
        where T : FsrsParameterBlock
    {
        entity.HasKey(s => s.UserId);
        if (isNpgsql)
        {
            entity.Property(s => s.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(s => s.ParametersJson).HasColumnType("jsonb").IsRequired();
            entity.Property(s => s.PreviousParametersJson).HasColumnType("jsonb");
        }
        else
        {
            entity.Property(s => s.ParametersJson).IsRequired();
        }
        entity.Property(s => s.DesiredRetention).HasColumnType("double precision");
        entity.Ignore(s => s.Parameters);

        entity.HasOne<User>()
              .WithOne()
              .HasForeignKey<T>(s => s.UserId)
              .OnDelete(DeleteBehavior.Cascade);
    }

    private static readonly string KanjiRowFilter = $"\"CardType\" = {(int)CardType.Kanji}";

    private static readonly string CardKeyCheck =
        $"(\"CardType\" = {(int)CardType.Word} AND \"WordId\" IS NOT NULL AND \"KanjiCharacter\" IS NULL) OR " +
        $"(\"CardType\" = {(int)CardType.Kanji} AND \"WordId\" IS NULL AND \"KanjiCharacter\" IS NOT NULL)";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var isNpgsql = Database.ProviderName?.Contains("Npgsql") == true;

        var guidToString = new ValueConverter<string, Guid>(
            v => Guid.Parse(v),
            v => v.ToString());

        if (isNpgsql)
            modelBuilder.HasDefaultSchema("user");

        modelBuilder.Entity<User>(entity =>
        {
            if (isNpgsql)
            {
                entity.Property(e => e.Id).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(e => e.SignupSourceJson).HasColumnType("jsonb");
            }

            entity.Property(e => e.DisplayName).HasMaxLength(20);
            entity.Property(e => e.NormalizedDisplayName).HasMaxLength(20);
            entity.HasIndex(e => e.NormalizedDisplayName).IsUnique();
        });

        modelBuilder.Entity<IdentityUserClaim<string>>(entity =>
        {
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
        });

        modelBuilder.Entity<IdentityUserLogin<string>>(entity =>
        {
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
        });

        modelBuilder.Entity<IdentityUserToken<string>>(entity =>
        {
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
        });

        modelBuilder.Entity<IdentityUserRole<string>>(entity =>
        {
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
        });


        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(rt => rt.Token);
            entity.Property(rt => rt.JwtId).IsRequired();
            entity.Property(rt => rt.ExpiryDate).IsRequired();
            if (isNpgsql)
                entity.Property(rt => rt.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.HasOne(rt => rt.User)
                  .WithMany()
                  .HasForeignKey(rt => rt.UserId);

            entity.HasIndex(rt => rt.UserId);
        });

        modelBuilder.Entity<UserCoverage>(entity =>
        {
            entity.HasKey(uc => new { uc.UserId, uc.DeckId }).HasName("PK_UserCoverages");
            entity.Property(uc => uc.Coverage).IsRequired();
            entity.Property(uc => uc.UniqueCoverage).IsRequired();
            if (isNpgsql)
                entity.Property(uc => uc.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(uc => uc.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(uc => uc.UserId).HasDatabaseName("IX_UserCoverage_UserId");
        });

        modelBuilder.Entity<UserCoverageChunk>(entity =>
        {
            entity.HasKey(uc => new { uc.UserId, uc.Metric, uc.ChunkIndex }).HasName("PK_UserCoverageChunks");
            if (isNpgsql)
            {
                entity.Property(uc => uc.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(uc => uc.Values).HasColumnType("smallint[]").IsRequired();
            }
            entity.Property(uc => uc.Metric).HasColumnType("smallint").IsRequired();
            entity.Property(uc => uc.ComputedAt).IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(uc => uc.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(uc => uc.UserId).HasDatabaseName("IX_UserCoverageChunks_UserId");
        });

        modelBuilder.Entity<UserMetadata>(entity =>
        {
            entity.HasKey(um => um.UserId);
            entity.Property(um => um.CoverageRefreshedAt).IsRequired(false);
            entity.Property(um => um.CoverageDirty).IsRequired();
            entity.Property(um => um.CoverageDirtyAt).IsRequired(false);
            entity.Property(um => um.ReviewRollupDirty).HasDefaultValue(false);
            entity.Property(um => um.ReviewRollupRebuiltAt).IsRequired(false);
            if (isNpgsql)
            {
                entity.Property(um => um.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

                // Partial: the sweep runs every 15 minutes and the flag is false for nearly every row.
                entity.HasIndex(um => um.ReviewRollupDirty)
                      .HasDatabaseName("IX_UserMetadatas_ReviewRollupDirty")
                      .HasFilter("\"ReviewRollupDirty\"");
            }

            entity.HasOne<User>()
                  .WithOne()
                  .HasForeignKey<UserMetadata>(um => um.UserId);
        });

        modelBuilder.Entity<UserSettings>(entity =>
        {
            entity.HasKey(us => us.UserId);
            if (isNpgsql)
            {
                entity.Property(us => us.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(us => us.MediaFilterPresetsJson).HasColumnType("jsonb").HasDefaultValue("{}");
                entity.Property(us => us.SmartDeckJson).HasColumnType("jsonb").HasDefaultValue("{}");
                entity.Property(us => us.DisplayProfilesJson).HasColumnType("jsonb").HasDefaultValue("{}");
                entity.Property(us => us.DismissedNoticesJson).HasColumnType("jsonb").HasDefaultValue("[]");
                entity.Property(us => us.GrantedNoticesJson).HasColumnType("jsonb").HasDefaultValue("[]");
                entity.Property(us => us.MutedNotificationGroupsJson).HasColumnType("jsonb").HasDefaultValue("[]");
                entity.Property(us => us.OnboardingJson).HasColumnType("jsonb").HasDefaultValue("{}");
                entity.Property(us => us.AudioJson).HasColumnType("jsonb").HasDefaultValue("{}");
            }
            else
            {
                entity.Property(us => us.MediaFilterPresetsJson).HasDefaultValue("{}");
                entity.Property(us => us.SmartDeckJson).HasDefaultValue("{}");
                entity.Property(us => us.DisplayProfilesJson).HasDefaultValue("{}");
                entity.Property(us => us.DismissedNoticesJson).HasDefaultValue("[]");
                entity.Property(us => us.GrantedNoticesJson).HasDefaultValue("[]");
                entity.Property(us => us.MutedNotificationGroupsJson).HasDefaultValue("[]");
                entity.Property(us => us.OnboardingJson).HasDefaultValue("{}");
            }

            entity.HasOne<User>()
                  .WithOne()
                  .HasForeignKey<UserSettings>(us => us.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.HasKey(k => k.Id);
            if (isNpgsql)
                entity.Property(k => k.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(k => k.Hash).IsRequired().HasMaxLength(88);
            entity.Property(k => k.CreatedAt).IsRequired();
            entity.Property(k => k.IsRevoked).HasDefaultValue(false);

            entity.HasOne(k => k.User)
                  .WithOne()
                  .HasForeignKey<ApiKey>(k => k.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(k => k.Hash)
                  .IsUnique()
                  .HasDatabaseName("IX_ApiKey_Hash");

            entity.HasIndex(k => k.UserId)
                  .HasDatabaseName("IX_ApiKey_UserId");

            entity.HasIndex(k => new { k.UserId, k.IsRevoked })
                  .HasDatabaseName("IX_ApiKey_UserId_IsRevoked");
        });

        modelBuilder.Entity<UserDeckPreference>(entity =>
        {
            entity.HasKey(udp => new { udp.UserId, udp.DeckId });
            if (isNpgsql)
                entity.Property(udp => udp.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(udp => udp.Status).IsRequired();
            entity.Property(udp => udp.IsFavourite).IsRequired();
            entity.Property(udp => udp.IsIgnored).IsRequired();
            entity.Property(udp => udp.UpdatedAt).IsRequired();
            entity.Property(udp => udp.Note).HasMaxLength(UserDeckPreference.MaxNoteLength);
            entity.Property(udp => udp.IsPrivate).HasDefaultValue(false);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(udp => udp.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(udp => udp.UserId).HasDatabaseName("IX_UserDeckPreference_UserId");
            entity.HasIndex(udp => new { udp.UserId, udp.IsFavourite }).HasDatabaseName("IX_UserDeckPreference_UserId_IsFavourite");
            entity.HasIndex(udp => new { udp.UserId, udp.Status }).HasDatabaseName("IX_UserDeckPreference_UserId_Status");
            entity.HasIndex(udp => new { udp.UserId, udp.IsIgnored }).HasDatabaseName("IX_UserDeckPreference_UserId_IsIgnored");

            entity.HasOne(udp => udp.CurrentEntry)
                  .WithMany()
                  .HasForeignKey(udp => udp.CurrentEntryId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<UserMediaListEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            if (isNpgsql)
                entity.Property(r => r.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(r => r.State).IsRequired();
            entity.Property(r => r.CreatedAt).IsRequired();
            entity.Property(r => r.UpdatedAt).IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.SeriesEntry)
                  .WithMany()
                  .HasForeignKey(r => r.SeriesEntryId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(r => new { r.UserId, r.DeckId }).HasDatabaseName("IX_UserMediaListEntry_UserId_DeckId");
        });

        modelBuilder.Entity<DeckDownload>(entity =>
        {
            entity.ToTable("DeckDownloads", "user");
            entity.HasKey(dd => new { dd.UserId, dd.DeckId });
            if (isNpgsql)
                entity.Property(dd => dd.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(dd => dd.FirstDownloadAt).IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(dd => dd.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // FSRS
        modelBuilder.Entity<FsrsCard>(entity =>
        {
            entity.HasKey(c => c.CardId);
            entity.ToTable(t => t.HasCheckConstraint("CK_FsrsCard_CardKey", CardKeyCheck));
            if (isNpgsql)
                entity.Property(c => c.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.HasIndex(c => new { c.UserId, c.WordId, c.ReadingIndex }).IsUnique();
            entity.HasIndex(c => new { c.UserId, c.KanjiCharacter })
                  .IsUnique()
                  .HasDatabaseName("IX_FsrsCard_UserId_KanjiCharacter")
                  .HasFilter(KanjiRowFilter);
            entity.HasIndex(c => c.UserId);
            entity.HasIndex(c => new { c.UserId, c.State, c.Due }).HasDatabaseName("IX_FsrsCard_UserId_State_Due");
            entity.HasIndex(c => new { c.UserId, c.SourceBatchId })
                  .HasDatabaseName("IX_FsrsCard_UserId_SourceBatchId")
                  .HasFilter("\"SourceBatchId\" IS NOT NULL");
            entity.Property(c => c.CreatedAt).HasDefaultValueSql(isNpgsql ? "now() at time zone 'utc'" : "datetime('now')");

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(c => c.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CardBatch>(entity =>
        {
            entity.HasKey(b => b.BatchId);
            if (isNpgsql)
                entity.Property(b => b.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(b => b.Details)
                  .HasConversion(d => CardBatchDetailsJson.Write(d), json => CardBatchDetailsJson.Read(json))
                  .IsRequired();
            if (isNpgsql)
                entity.Property(b => b.Details).HasColumnType("jsonb");
            entity.HasIndex(b => new { b.UserId, b.CreatedAt }).HasDatabaseName("IX_CardBatch_UserId_CreatedAt");

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(b => b.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReadingCheckRun>(entity =>
        {
            entity.HasKey(r => r.Id);
            if (isNpgsql)
            {
                entity.Property(r => r.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(r => r.AnswersJson).HasColumnType("jsonb");
            }

            entity.HasIndex(r => new { r.UserId, r.CreatedAt });
            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FsrsReviewLog>(entity =>
        {
            entity.HasKey(l => l.ReviewLogId);
            entity.HasOne(r => r.Card)
                  .WithMany(c => c.ReviewLogs)
                  .HasForeignKey(r => r.CardId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(r => new { r.CardId, r.ReviewDateTime }).IsUnique();
            entity.Property(r => r.State).HasConversion<short?>();
        });

        modelBuilder.Entity<FsrsCardArchive>(entity =>
        {
            entity.HasKey(a => a.ArchiveId);
            entity.ToTable(t => t.HasCheckConstraint("CK_FsrsCardArchive_CardKey", CardKeyCheck));
            if (isNpgsql)
                entity.Property(a => a.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasIndex(a => new { a.UserId, a.WordId, a.ReadingIndex })
                  .IsUnique()
                  .HasDatabaseName("IX_FsrsCardArchive_UserId_WordId_ReadingIndex");
            entity.HasIndex(a => new { a.UserId, a.KanjiCharacter })
                  .IsUnique()
                  .HasDatabaseName("IX_FsrsCardArchive_UserId_KanjiCharacter")
                  .HasFilter(KanjiRowFilter);
            entity.HasIndex(a => new { a.UserId, a.ArchivedAt })
                  .HasDatabaseName("IX_FsrsCardArchive_UserId_ArchivedAt");
            entity.Property(a => a.HistoryMerged).HasDefaultValue(false);
            entity.Property(a => a.HistoryTruncated).HasDefaultValue(false);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(a => a.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserReviewDaily>(entity =>
        {
            entity.HasKey(d => new { d.UserId, d.LocalDate });
            if (isNpgsql)
                entity.Property(d => d.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(d => d.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserAccomplishment>(entity =>
        {
            entity.HasKey(ua => ua.AccomplishmentId);
            if (isNpgsql)
                entity.Property(ua => ua.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(ua => ua.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(ua => ua.UserId).HasDatabaseName("IX_UserAccomplishment_UserId");
            entity.HasIndex(ua => new { ua.UserId, ua.MediaType })
                  .IsUnique()
                  .HasDatabaseName("IX_UserAccomplishment_UserId_MediaType");
        });

        modelBuilder.Entity<UserPinnedDeck>(entity =>
        {
            entity.HasKey(p => new { p.UserId, p.DeckId });
            if (isNpgsql)
                entity.Property(p => p.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(p => p.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserFavouriteWord>(entity =>
        {
            entity.HasKey(w => new { w.UserId, w.WordId, w.ReadingIndex });
            if (isNpgsql)
                entity.Property(w => w.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(w => w.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserProfile>(entity =>
        {
            entity.HasKey(up => up.UserId);
            if (isNpgsql)
                entity.Property(up => up.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(up => up.IsPublic).HasDefaultValue(false);
            entity.Property(up => up.IsMediaListPublic).HasDefaultValue(false);
            entity.Property(up => up.Bio).HasMaxLength(UserProfile.MaxBioLength);
            entity.Property(up => up.AvatarKanji).HasMaxLength(2);
            entity.Property(up => up.AvatarColour).HasMaxLength(16);
            entity.Property(up => up.AvatarStyle).HasMaxLength(16);
            entity.Property(up => up.HeaderColour).HasMaxLength(16);
            entity.Property(up => up.LinksJson).HasDefaultValue("[]");
            entity.Property(up => up.PrivacyJson).HasDefaultValue("{}");
            if (isNpgsql)
            {
                entity.Property(up => up.LinksJson).HasColumnType("jsonb");
                entity.Property(up => up.PrivacyJson).HasColumnType("jsonb");
            }

            entity.HasOne<User>()
                  .WithOne()
                  .HasForeignKey<UserProfile>(up => up.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserKanjiGrid>(entity =>
        {
            entity.HasKey(ukg => ukg.UserId);
            if (isNpgsql)
            {
                entity.Property(ukg => ukg.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(ukg => ukg.KanjiScoresJson).HasColumnType("jsonb").IsRequired();
            }
            else
            {
                entity.Property(ukg => ukg.KanjiScoresJson).IsRequired();
            }
            entity.Property(ukg => ukg.LastComputedAt).IsRequired();
            entity.Ignore(ukg => ukg.KanjiScores);

            entity.HasOne<User>()
                  .WithOne()
                  .HasForeignKey<UserKanjiGrid>(ukg => ukg.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserFsrsSettings>(entity =>
        {
            ConfigureParameterBlock(entity, isNpgsql, guidToString);
            if (isNpgsql)
            {
                entity.Property(ufs => ufs.SettingsJson).HasColumnType("jsonb").HasDefaultValue("{}");
            }
            else
            {
                entity.Property(ufs => ufs.SettingsJson).HasDefaultValue("{}");
            }
        });

        modelBuilder.Entity<UserKanjiFsrsSettings>(entity => ConfigureParameterBlock(entity, isNpgsql, guidToString));

        modelBuilder.Entity<FsrsParameterHistory>(entity =>
        {
            entity.HasKey(h => h.Id);
            if (isNpgsql)
            {
                entity.Property(h => h.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(h => h.ParametersJson).HasColumnType("jsonb").IsRequired();
            }
            else
            {
                entity.Property(h => h.ParametersJson).IsRequired();
            }
            entity.HasIndex(h => new { h.UserId, h.CreatedAtUtc });

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(h => h.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserStudyDeck>(entity =>
        {
            entity.HasKey(usd => usd.UserStudyDeckId);
            if (isNpgsql)
                entity.Property(usd => usd.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(usd => usd.DeckId).IsRequired(false);
            entity.Property(usd => usd.Name).HasMaxLength(200);
            entity.Property(usd => usd.Description).HasMaxLength(2000);
            entity.Property(usd => usd.CreatedAt).IsRequired();

            if (isNpgsql)
            {
                entity.HasIndex(usd => new { usd.UserId, usd.DeckId })
                      .IsUnique()
                      .HasFilter("\"DeckId\" IS NOT NULL");

                entity.HasIndex([nameof(UserStudyDeck.UserId)], "IX_UserStudyDeck_UserId_Smart")
                      .IsUnique()
                      .HasFilter("\"DeckType\" = 3");
            }

            entity.HasIndex(usd => usd.UserId).HasDatabaseName("IX_UserStudyDeck_UserId");

            entity.Property(usd => usd.FrequencyMediaType).HasColumnType("smallint").IsRequired(false);
            entity.Property(usd => usd.FrequencyListId).IsRequired(false);

            entity.HasIndex(usd => usd.FrequencyListId)
                  .HasDatabaseName("IX_UserStudyDeck_FrequencyListId");

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(usd => usd.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserStudyDeckWord>(entity =>
        {
            entity.HasKey(w => new { w.UserStudyDeckId, w.WordId, w.ReadingIndex });
            entity.HasIndex(w => new { w.UserStudyDeckId, w.SortOrder });
            if (isNpgsql)
            {
                entity.HasIndex(w => new { w.UserStudyDeckId, w.Occurrences })
                      .IsDescending(false, true);
            }
            else
            {
                entity.HasIndex(w => new { w.UserStudyDeckId, w.Occurrences });
            }

            entity.HasOne(w => w.StudyDeck)
                  .WithMany(sd => sd.Words)
                  .HasForeignKey(w => w.UserStudyDeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserStudyDeckKanji>(entity =>
        {
            entity.HasKey(k => new { k.UserStudyDeckId, k.KanjiCharacter });
            entity.HasIndex(k => new { k.UserStudyDeckId, k.SortOrder });
            entity.HasOne(k => k.StudyDeck)
                  .WithMany(sd => sd.KanjiList)
                  .HasForeignKey(k => k.UserStudyDeckId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserExampleSentence>(entity =>
        {
            entity.HasKey(e => e.UserExampleSentenceId);
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(e => e.Text).HasMaxLength(150).IsRequired();
            entity.Property(e => e.Source).HasMaxLength(150);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql(isNpgsql ? "now() at time zone 'utc'" : "datetime('now')");

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.WordId, e.ReadingIndex, e.SortOrder })
                  .IsUnique()
                  .HasDatabaseName("IX_UserExampleSentence_UserId_WordId_ReadingIndex_SortOrder");

            entity.HasIndex(e => new { e.UserId, e.WordId, e.ReadingIndex })
                  .HasDatabaseName("IX_UserExampleSentence_UserId_WordId_ReadingIndex");
        });

        modelBuilder.Entity<UserCustomMeaning>(entity =>
        {
            entity.HasKey(e => e.UserCustomMeaningId);
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(e => e.Text).HasMaxLength(UserCustomMeaning.TextMaxLength);
            entity.Property(e => e.CardNote).HasMaxLength(UserCustomMeaning.CardNoteMaxLength);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql(isNpgsql ? "now() at time zone 'utc'" : "datetime('now')");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql(isNpgsql ? "now() at time zone 'utc'" : "datetime('now')");

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.WordId })
                  .IsUnique()
                  .HasDatabaseName("IX_UserCustomMeaning_UserId_WordId");
        });

        modelBuilder.Entity<UserKanjiNote>(entity =>
        {
            entity.HasKey(e => e.UserKanjiNoteId);
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(e => e.KanjiCharacter).HasMaxLength(2).IsRequired();
            entity.Property(e => e.Keyword).HasMaxLength(UserKanjiNote.KeywordMaxLength);
            entity.Property(e => e.Text).HasMaxLength(UserKanjiNote.TextMaxLength);
            entity.Property(e => e.CardNote).HasMaxLength(UserKanjiNote.CardNoteMaxLength);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql(isNpgsql ? "now() at time zone 'utc'" : "datetime('now')");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql(isNpgsql ? "now() at time zone 'utc'" : "datetime('now')");

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.KanjiCharacter })
                  .IsUnique()
                  .HasDatabaseName("IX_UserKanjiNote_UserId_KanjiCharacter");
        });

        modelBuilder.Entity<UserHiddenDefinition>(entity =>
        {
            entity.HasKey(e => new { e.UserId, e.WordId });
            if (isNpgsql)
                entity.Property(e => e.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserWordSetState>(entity =>
        {
            entity.HasKey(uwss => new { uwss.UserId, uwss.SetId });
            if (isNpgsql)
                entity.Property(uwss => uwss.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(uwss => uwss.CreatedAt).IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(uwss => uwss.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(uwss => uwss.UserId).HasDatabaseName("IX_UserWordSetState_UserId");
        });

        modelBuilder.Entity<PromoCode>(entity =>
        {
            entity.HasKey(pc => pc.CodeId);
            entity.Property(pc => pc.Code).IsRequired().HasMaxLength(12);
            entity.Property(pc => pc.Description).HasMaxLength(500);
            entity.Property(pc => pc.CurrentUses).HasDefaultValue(0);
            entity.Property(pc => pc.IsActive).HasDefaultValue(true);
            entity.Property(pc => pc.GrantsFullTier).HasDefaultValue(false);
            entity.Property(pc => pc.CreatedAt).IsRequired();

            entity.HasIndex(pc => pc.Code).IsUnique().HasDatabaseName("IX_PromoCode_Code");
        });

        modelBuilder.Entity<UserPromoCredit>(entity =>
        {
            entity.HasKey(upc => upc.UserPromoCreditId);
            if (isNpgsql)
                entity.Property(upc => upc.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(upc => upc.RemainingDays).IsRequired();
            entity.Property(upc => upc.GrantedAt).IsRequired();
            entity.Property(upc => upc.Source).HasDefaultValue(PromoCreditSource.Redemption);
            entity.Property(upc => upc.GrantsFullTier).HasDefaultValue(false);
            entity.Property(upc => upc.ThankYouMessage).HasMaxLength(1000);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(upc => upc.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            // PromoCodeId is null for admin grants; the FK is optional and non-cascading.
            entity.HasOne<PromoCode>()
                  .WithMany()
                  .HasForeignKey(upc => upc.PromoCodeId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(upc => upc.UserId).HasDatabaseName("IX_UserPromoCredit_UserId");
            entity.HasIndex(upc => new { upc.UserId, upc.PromoCodeId })
                  .IsUnique()
                  .HasDatabaseName("IX_UserPromoCredit_UserId_PromoCodeId");
        });

        // Deliberately no FK to Users on either evidence table: the rows are proof of a past relationship
        // (notice, acceptance, legally required sends) and must survive account deletion untouched.
        modelBuilder.Entity<UserLegalDocumentState>(entity =>
        {
            entity.HasKey(s => s.Id);
            if (isNpgsql)
                entity.Property(s => s.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(s => s.Version).HasMaxLength(32).IsRequired();

            entity.HasIndex(s => new { s.UserId, s.Document, s.Version })
                  .IsUnique()
                  .HasDatabaseName("IX_UserLegalDocumentState_UserId_Document_Version");
        });

        modelBuilder.Entity<BillingEmailLog>(entity =>
        {
            entity.HasKey(l => l.Id);
            if (isNpgsql)
                entity.Property(l => l.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(l => l.SubscriptionId).HasMaxLength(64);
            entity.Property(l => l.SentAt).IsRequired();

            entity.HasIndex(l => new { l.UserId, l.Kind }).HasDatabaseName("IX_BillingEmailLog_UserId_Kind");
        });

        modelBuilder.Entity<UserRoadmap>(entity =>
        {
            entity.HasKey(r => r.Id);
            if (isNpgsql)
            {
                entity.Property(r => r.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(r => r.DefinitionJson).HasColumnType("jsonb").IsRequired();
                entity.Property(r => r.StepsJson).HasColumnType("jsonb").IsRequired();
            }
            else
            {
                entity.Property(r => r.DefinitionJson).IsRequired();
                entity.Property(r => r.StepsJson).IsRequired();
            }

            entity.Property(r => r.Name).HasMaxLength(100).IsRequired();
            entity.Property(r => r.FailureReason).HasMaxLength(500);
            entity.Property(r => r.CreatedAt).IsRequired();
            entity.Ignore(r => r.Definition);
            entity.Ignore(r => r.Payload);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(r => r.UserId).HasDatabaseName("IX_UserRoadmap_UserId");
        });

        modelBuilder.Entity<UserFrequencyList>(entity =>
        {
            entity.HasKey(f => f.Id);
            if (isNpgsql)
            {
                entity.Property(f => f.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
                entity.Property(f => f.DefinitionJson).HasColumnType("jsonb").IsRequired();
            }
            else
            {
                entity.Property(f => f.DefinitionJson).IsRequired();
            }
            entity.Property(f => f.Name).HasMaxLength(100).IsRequired();
            entity.Property(f => f.PublicSlug).HasMaxLength(32);
            entity.Property(f => f.ZipUrl).HasMaxLength(1024);
            entity.Property(f => f.CsvUrl).HasMaxLength(1024);
            entity.Property(f => f.CreatedAt).IsRequired();
            if (isNpgsql)
                entity.Property(f => f.RankedWordsBlob).HasColumnType("bytea").IsRequired(false);
            else
                entity.Property(f => f.RankedWordsBlob).IsRequired(false);
            entity.Property(f => f.BlobGeneratedAt).IsRequired(false);
            entity.Ignore(f => f.Definition);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(f => f.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(f => f.UserId).HasDatabaseName("IX_UserFrequencyList_UserId");

            // Unique share slug where set. On Postgres a filtered index keeps multiple NULLs legal;
            // SQLite already treats NULLs as distinct, so a plain unique index suffices there.
            if (isNpgsql)
            {
                entity.HasIndex(f => f.PublicSlug)
                      .IsUnique()
                      .HasFilter("\"PublicSlug\" IS NOT NULL")
                      .HasDatabaseName("IX_UserFrequencyList_PublicSlug");
            }
            else
            {
                entity.HasIndex(f => f.PublicSlug).IsUnique().HasDatabaseName("IX_UserFrequencyList_PublicSlug");
            }
        });

        modelBuilder.Entity<UserVoice>(entity =>
        {
            entity.HasKey(v => v.UserVoiceId);
            if (isNpgsql)
                entity.Property(v => v.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(v => v.Name).HasMaxLength(UserVoice.NameMaxLength).IsRequired();
            entity.HasIndex(v => v.UserId).HasDatabaseName("IX_UserVoice_UserId");
            entity.HasIndex(v => v.Number).IsUnique().HasDatabaseName("IX_UserVoice_Number");
        });

        modelBuilder.Entity<UserTranscription>(entity =>
        {
            entity.HasKey(t => t.Id);
            if (isNpgsql)
                entity.Property(t => t.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(t => t.ExternalId).HasMaxLength(UserTranscription.ExternalIdMaxLength);
            entity.Property(t => t.Title).HasMaxLength(UserTranscription.TitleMaxLength).IsRequired();
            entity.Property(t => t.Channel).HasMaxLength(UserTranscription.ChannelMaxLength);
            entity.Property(t => t.JobId).HasMaxLength(UserTranscription.JobIdMaxLength);
            entity.Property(t => t.StableStreamId).HasMaxLength(UserTranscription.StreamIdMaxLength);
            entity.Property(t => t.FailureReason).HasMaxLength(UserTranscription.FailureReasonMaxLength);
            entity.Ignore(t => t.UsageChannel);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(t => t.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(t => new { t.UserId, t.CreatedAt }).HasDatabaseName("IX_UserTranscription_UserId_CreatedAt");
            entity.HasIndex(t => new { t.UserId, t.Source, t.ExternalId }).HasDatabaseName("IX_UserTranscription_UserId_Source_ExternalId");

            if (isNpgsql)
            {
                entity.HasIndex(t => t.UserId).HasDatabaseName("IX_UserTranscription_UserId_WaitingFiles")
                      .HasFilter("\"Method\" <> 1 AND \"Status\" IN (0, 1, 3)");
                entity.HasIndex(t => t.JobQueuedAt).HasDatabaseName("IX_UserTranscription_JobQueuedAt").HasFilter("\"JobId\" IS NOT NULL");
                entity.HasIndex(t => t.LastUploadAt).HasDatabaseName("IX_UserTranscription_Active_LastUploadAt").HasFilter("\"Status\" = 2");
                entity.HasIndex(t => t.UpdatedAt).HasDatabaseName("IX_UserTranscription_Uploading_UpdatedAt").HasFilter("\"Status\" = 0");
            }
        });

        modelBuilder.Entity<UserTranscriptionPart>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.StreamId).HasMaxLength(UserTranscription.StreamIdMaxLength);
            entity.Property(p => p.StoragePath).HasMaxLength(512).IsRequired();

            entity.HasOne<UserTranscription>()
                  .WithMany()
                  .HasForeignKey(p => p.TranscriptionId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(p => new { p.TranscriptionId, p.Sequence }).HasDatabaseName("IX_UserTranscriptionPart_TranscriptionId_Sequence");
        });

        modelBuilder.Entity<UserTranscriptionUsage>(entity =>
        {
            entity.HasKey(u => u.Id);
            if (isNpgsql)
                entity.Property(u => u.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(u => u.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(u => new { u.UserId, u.Hour, u.Channel }).IsUnique().HasDatabaseName("IX_UserTranscriptionUsage_UserId_Hour_Channel");
            entity.HasIndex(u => u.Hour).HasDatabaseName("IX_UserTranscriptionUsage_Hour");
        });

        modelBuilder.Entity<UserCardMedia>(entity =>
        {
            entity.HasKey(m => m.Id);
            if (isNpgsql)
                entity.Property(m => m.UserId).HasConversion(guidToString).HasColumnType("uuid").IsRequired();
            entity.Property(m => m.StoragePath).HasMaxLength(512).IsRequired();
            entity.Property(m => m.ContentType).HasMaxLength(100).IsRequired();
            entity.Property(m => m.CreatedAt).IsRequired();
            entity.Property(m => m.PreviousStoragePath).HasMaxLength(512);
            entity.Property(m => m.PreviousContentType).HasMaxLength(100);

            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(m => m.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(m => m.UserId).HasDatabaseName("IX_UserCardMedia_UserId");

            entity.HasIndex(m => new { m.UserId, m.WordId, m.ReadingIndex, m.Kind })
                  .IsUnique()
                  .HasDatabaseName("IX_UserCardMedia_UserId_WordId_ReadingIndex_Kind");
        });


        base.OnModelCreating(modelBuilder);
    }

    public override int SaveChanges()
    {
        AddTimestamps();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        AddTimestamps();
        return base.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Only a stronger status or a new favourite refreshes the date, so toggling a row down and up cannot keep it forever young.</summary>
    private static bool SignalStrengthened(EntityEntry<UserDeckPreference> entry)
    {
        var before = entry.OriginalValues;
        var after = entry.Entity;
        var statusUp = PopularityWeights.ForStatus(after.Status) > PopularityWeights.ForStatus(before.GetValue<DeckStatus>(nameof(UserDeckPreference.Status)));
        var favouriteAdded = after.IsFavourite && !before.GetValue<bool>(nameof(UserDeckPreference.IsFavourite));
        return statusUp || favouriteAdded;
    }

    private void AddTimestamps()
    {
        foreach (var entry in ChangeTracker.Entries<UserDeckPreference>())
        {
            if (entry.State == EntityState.Added)
                entry.Entity.UpdatedAt = DateTime.UtcNow;
            else if (entry.State == EntityState.Modified && SignalStrengthened(entry))
                entry.Entity.UpdatedAt = DateTime.UtcNow;
        }

        var entryNow = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries<UserMediaListEntry>())
        {
            if (entry.State == EntityState.Added && entry.Entity.CreatedAt == default)
                entry.Entity.CreatedAt = entryNow;
            if (entry.State is EntityState.Added or EntityState.Modified)
                entry.Entity.UpdatedAt = entryNow;
        }

        var userEntities = ChangeTracker.Entries()
                                        .Where(x => x is { Entity: User, State: EntityState.Added or EntityState.Modified });

        foreach (var entity in userEntities)
        {
            var now = DateTime.UtcNow;
            if (entity.State == EntityState.Added)
            {
                ((User)entity.Entity).CreatedAt = now;
            }

            ((User)entity.Entity).UpdatedAt = now;
        }
    }
}
