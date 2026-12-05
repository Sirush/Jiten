using Hangfire;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Jobs;
using Jiten.Core;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services.UserVoices;

public enum UserVoiceError
{
    None,
    Invalid,
    LimitReached,
    NotFound
}

public sealed record UserVoiceResult(UserVoice? Voice, UserVoiceError Error = UserVoiceError.None, string? Message = null)
{
    public static UserVoiceResult Fail(UserVoiceError error, string message) => new(null, error, message);
}

/// <summary>Recordings and the clips spoken in a user's voice live in the private storage zone; nothing here is ever served from a public URL.</summary>
public sealed class UserVoiceService(
    IServiceScopeFactory scopeFactory,
    IBackgroundJobClient backgroundJobs,
    TimeProvider time,
    ILogger<UserVoiceService> logger)
{
    /// <summary>Mirrors MAX_CLIPS in the worker's reference cache.</summary>
    public const int MaxClips = 16;
    public const double MinClipSeconds = 1;
    public const double MaxClipSeconds = 30;
    public const double MinTotalSeconds = 10;
    public const double MaxTotalSeconds = 60;
    public const int MaxUploadBytes = 8_000_000;

    /// <summary>How long the record of a deleted voice is kept to answer a misuse claim; the privacy policy states the same period.</summary>
    public static readonly TimeSpan DeletedRecordRetention = TimeSpan.FromDays(5 * 365);

    public async Task<List<UserVoiceDto>> ListAsync(string userId, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await db.UserVoices.AsNoTracking()
                       .Where(v => v.UserId == userId && v.DeletedAt == null)
                       .OrderBy(v => v.UserVoiceId)
                       .Select(v => new UserVoiceDto(UserVoiceIds.Format(v.UserVoiceId), v.Name, UserVoiceDto.StatusOf(v.Number), v.DurationSeconds))
                       .ToListAsync(ct);
    }

    /// <summary>One draft at a time: starting a new voice discards the owner's earlier unsaved one.</summary>
    public async Task<UserVoiceResult> CreateDraftAsync(string userId, string? name, IReadOnlyList<byte[]> clips, CancellationToken ct)
    {
        if (ValidateName(name, out var trimmed) is { } invalidName) return invalidName;

        double total = 0;
        foreach (var clip in clips)
        {
            if (!WavInspector.TryGetDuration(clip, out var seconds, out var error))
                return UserVoiceResult.Fail(UserVoiceError.Invalid, error);
            if (seconds is < MinClipSeconds or > MaxClipSeconds)
                return UserVoiceResult.Fail(UserVoiceError.Invalid, $"Each recording must last between {MinClipSeconds:0} and {MaxClipSeconds:0} seconds");
            total += seconds;
        }

        if (total is < MinTotalSeconds or > MaxTotalSeconds + 0.5)
            return UserVoiceResult.Fail(UserVoiceError.Invalid, $"The recordings must add up to between {MinTotalSeconds:0} and {MaxTotalSeconds:0} seconds");

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        UserVoice voice;
        List<UserVoice> drafts;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.LockForTransactionAsync(OwnerLockClass, userId, ct);
            var existing = await db.UserVoices.Where(v => v.UserId == userId && v.DeletedAt == null).ToListAsync(ct);
            if (existing.Count(v => v.Number != null) >= UserVoice.MaxPerUser) return KeptLimitReached();

            voice = new UserVoice
            {
                UserId = userId, Name = trimmed, ClipCount = clips.Count, DurationSeconds = Math.Round(total, 2), ConsentedAt = now, CreatedAt = now
            };
            db.UserVoices.Add(voice);
            drafts = existing.Where(v => v.Number == null).ToList();
            foreach (var draft in drafts) draft.DeletedAt = now;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        foreach (var draft in drafts) EnqueueFileDeletion(draft);

        try
        {
            var cdn = scope.ServiceProvider.GetRequiredService<ICdnService>();
            await Task.WhenAll(clips.Select((clip, index) =>
                cdn.UploadFile(clip, UserVoiceIds.ReferencePath(userId, voice.UserVoiceId, index), secure: true)));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Storing the recordings of user voice {Key} failed", voice.UserVoiceId);
            voice.DeletedAt = now;
            await db.SaveChangesAsync(CancellationToken.None);
            EnqueueFileDeletion(voice);
            throw;
        }

        return new UserVoiceResult(voice);
    }

    private static UserVoiceResult KeptLimitReached() =>
        UserVoiceResult.Fail(UserVoiceError.LimitReached, $"An account can keep up to {UserVoice.MaxPerUser} voices");

    /// <summary>Keeping a voice drops its draft sample clips, since they carry the draft mark.</summary>
    public async Task<UserVoiceResult> ActivateAsync(string userId, int key, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        UserVoice? voice;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.LockForTransactionAsync(OwnerLockClass, userId, ct);
            voice = await db.UserVoices.FirstOrDefaultAsync(v => v.UserVoiceId == key && v.UserId == userId && v.DeletedAt == null, ct);
            if (voice == null) return UserVoiceResult.Fail(UserVoiceError.NotFound, "Voice not found");
            if (voice.Number != null) return new UserVoiceResult(voice);

            var active = await db.UserVoices.CountAsync(v => v.UserId == userId && v.DeletedAt == null && v.Number != null, ct);
            if (active >= UserVoice.MaxPerUser) return KeptLimitReached();

            var now = time.GetUtcNow().UtcDateTime;
            var monthAgo = now - TimeSpan.FromDays(30);
            var keptRecently = await db.UserVoices.CountAsync(v => v.UserId == userId && v.KeptAt != null && v.KeptAt > monthAgo, ct);
            if (keptRecently >= UserVoice.MaxKeptPerMonth)
                return UserVoiceResult.Fail(UserVoiceError.LimitReached,
                    $"An account can keep up to {UserVoice.MaxKeptPerMonth} new voices in 30 days. Try again later.");

            await db.Database.LockForTransactionAsync(NumberLockClass, "", ct);
            var next = (await db.UserVoices.MaxAsync(v => v.Number, ct) ?? 0) + 1;
            if (next >= UserVoiceIds.NumberLimit)
            {
                logger.LogError("No user voice number is left to assign");
                return UserVoiceResult.Fail(UserVoiceError.LimitReached, "No more voices can be kept");
            }

            voice.Number = next;
            voice.KeptAt = now;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            if (next >= UserVoiceIds.NumberLimit * NumberWarningShare)
                logger.LogWarning("User voice numbers: {Used} of {Limit} assigned", next, UserVoiceIds.NumberLimit - 1);
        }

        try
        {
            await DeleteClipsAsync(voice.UserId, voice.UserVoiceId, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Deleting the draft clips of user voice {Key} failed", voice.UserVoiceId);
        }

        return new UserVoiceResult(voice);
    }

    /// <summary>Serialises one account's creates and keeps, so parallel requests cannot each pass the voice limits.</summary>
    private const int OwnerLockClass = 0x55564F;

    /// <summary>Serialises number assignment across accounts, so two voices kept at once never pick the same number.</summary>
    private const int NumberLockClass = 0x55564E;

    private const double NumberWarningShare = 0.8;

    public async Task<UserVoiceResult> RenameAsync(string userId, int key, string? name, CancellationToken ct)
    {
        if (ValidateName(name, out var trimmed) is { } invalidName) return invalidName;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var voice = await db.UserVoices.FirstOrDefaultAsync(v => v.UserVoiceId == key && v.UserId == userId && v.DeletedAt == null, ct);
        if (voice == null) return UserVoiceResult.Fail(UserVoiceError.NotFound, "Voice not found");

        voice.Name = trimmed;
        await db.SaveChangesAsync(ct);
        return new UserVoiceResult(voice);
    }

    private static UserVoiceResult? ValidateName(string? name, out string trimmed)
    {
        trimmed = name?.Trim() ?? "";
        return trimmed.Length is 0 or > UserVoice.NameMaxLength
            ? UserVoiceResult.Fail(UserVoiceError.Invalid, $"A voice needs a name of at most {UserVoice.NameMaxLength} characters")
            : null;
    }

    /// <summary>A null user id is a takedown of any voice; the row stays as the record of who the number belonged to.</summary>
    public async Task<bool> DeleteAsync(string? userId, int key, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var voice = await db.UserVoices.FirstOrDefaultAsync(v => v.UserVoiceId == key && v.DeletedAt == null && (userId == null || v.UserId == userId), ct);
        if (voice == null) return false;

        voice.DeletedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        EnqueueFileDeletion(voice);
        return true;
    }

    /// <summary>Null unless the voice belongs to this user; a draft counts only for its owner's samples.</summary>
    public async Task<UserVoiceReference?> FindReferenceAsync(string userId, int key, bool allowDraft, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var voice = await db.UserVoices.AsNoTracking()
                            .Where(v => v.UserVoiceId == key && v.UserId == userId && v.DeletedAt == null)
                            .Select(v => new { v.ClipCount, v.Number })
                            .FirstOrDefaultAsync(ct);
        if (voice == null || (!allowDraft && voice.Number == null)) return null;
        return new UserVoiceReference(key, voice.Number, voice.ClipCount, userId);
    }

    public async Task<Dictionary<string, UserVoiceReference>> GetActiveReferencesAsync(string userId, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var voices = await db.UserVoices.AsNoTracking()
                             .Where(v => v.UserId == userId && v.DeletedAt == null && v.Number != null)
                             .Select(v => new { v.UserVoiceId, v.Number, v.ClipCount })
                             .ToListAsync(ct);
        return voices.ToDictionary(v => UserVoiceIds.Format(v.UserVoiceId), v => new UserVoiceReference(v.UserVoiceId, v.Number, v.ClipCount, userId),
                                   StringComparer.Ordinal);
    }

    public async Task<bool> ExistsAsync(int key)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await db.UserVoices.AsNoTracking().AnyAsync(v => v.UserVoiceId == key && v.DeletedAt == null);
    }

    public async Task<UserVoice?> FindByNumberAsync(int number, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await db.UserVoices.AsNoTracking().FirstOrDefaultAsync(v => v.Number == number, ct);
    }

    public async Task<byte[]?> ReadReferenceClipAsync(int key, int index, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var userId = await db.UserVoices.AsNoTracking()
                             .Where(v => v.UserVoiceId == key && v.DeletedAt == null && index >= 0 && index < v.ClipCount)
                             .Select(v => v.UserId)
                             .FirstOrDefaultAsync(ct);

        return userId == null
            ? null
            : await scope.ServiceProvider.GetRequiredService<ICdnService>().DownloadFile(UserVoiceIds.ReferencePath(userId, key, index), secure: true);
    }

    /// <summary>Available at any tier: an uploaded file stays downloadable after a subscription ends.</summary>
    public async Task<byte[]?> ReadRecordingAsync(string userId, int key, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var clipCount = await db.UserVoices.AsNoTracking()
                                .Where(v => v.UserVoiceId == key && v.UserId == userId && v.DeletedAt == null)
                                .Select(v => v.ClipCount)
                                .FirstOrDefaultAsync(ct);
        if (clipCount == 0) return null;

        var cdn = scope.ServiceProvider.GetRequiredService<ICdnService>();
        var clips = await Task.WhenAll(Enumerable.Range(0, clipCount)
                                                 .Select(index => cdn.DownloadFile(UserVoiceIds.ReferencePath(userId, key, index), secure: true)));
        var found = clips.OfType<byte[]>().ToList();
        return found.Count == 0 ? null : WavInspector.Concatenate(found);
    }

    public async Task<int> PurgeExpiredRecordsAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var cutoff = time.GetUtcNow().UtcDateTime - DeletedRecordRetention;
        return await db.UserVoices.Where(v => v.DeletedAt != null && v.DeletedAt < cutoff).ExecuteDeleteAsync(ct);
    }

    private void EnqueueFileDeletion(UserVoice voice) =>
        backgroundJobs.Enqueue<UserVoiceFileDeletionJob>(job => job.Run(voice.UserVoiceId));

    /// <summary>Acts only on a voice already marked deleted, and takes the owner and clip count from its row, so a wrong or stale key cannot reach a live voice or another account's files.</summary>
    public async Task<bool> DeleteFilesOfDeletedVoiceAsync(int key, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var voice = await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserVoices.AsNoTracking()
                               .Where(v => v.UserVoiceId == key)
                               .Select(v => new { v.UserId, v.ClipCount, v.DeletedAt })
                               .FirstOrDefaultAsync(ct);
        if (voice?.DeletedAt == null) return false;

        var cdn = scope.ServiceProvider.GetRequiredService<ICdnService>();
        await Task.WhenAll(Enumerable.Range(0, voice.ClipCount)
                                     .Select(index => cdn.DeleteFile(UserVoiceIds.ReferencePath(voice.UserId, key, index), secure: true)));
        await DeleteClipsAsync(voice.UserId, key, ct);
        return true;
    }

    private async Task DeleteClipsAsync(string userId, int key, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var cdn = scope.ServiceProvider.GetRequiredService<ICdnService>();
        var voiceId = UserVoiceIds.Format(key);
        var clips = await db.SpeechClips.AsNoTracking()
                            .Where(c => c.VoiceId == voiceId)
                            .Select(c => new { c.Kind, c.Hash })
                            .ToListAsync(ct);
        await Task.WhenAll(clips.Select(clip => cdn.DeleteFile(SpeechClipLocation.UserVoicePath(userId, key, clip.Kind, clip.Hash), secure: true)));
        var hashes = clips.Select(c => c.Hash).ToList();
        await db.SpeechClips.Where(c => c.VoiceId == voiceId && hashes.Contains(c.Hash)).ExecuteDeleteAsync(ct);
    }
}
