using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jiten.Api.Authorization;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Services;
using Jiten.Api.Telemetry;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Providers;
using Jiten.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/requests")]
[Produces("application/json")]
[Authorize]
[EnableRateLimiting("fixed")]
public partial class RequestController(
    JitenDbContext context,
    UserDbContext userContext,
    ICurrentUserService currentUserService,
    RequestActivityService activityService,
    NotificationService notificationService,
    ICdnService cdnService,
    IMemoryCache memoryCache,
    IUserLimitsService userLimits,
    MediaRequestMetadataService requestMetadata,
    ILogger<RequestController> logger) : ControllerBase
{
    private static readonly HashSet<string> AllowedExtensions =
        [".srt", ".ass", ".ssa", ".epub", ".zip", ".rar", ".7z", ".txt", ".mokuro"];

    private const long MaxUploadSize = 104_857_600; // 100MB
    // The transport limit covers the whole multipart body, so it needs headroom over the file payload it carries;
    // without it a file just under 100MB is killed by Kestrel before the controller can explain why.
    private const long MaxRequestBodySize = MaxUploadSize + 1_048_576;
    private const long MaxUploadBytesPerDay = 500 * 1024 * 1024; // 500MB per 24h
    private const int MonthlyBoostLimit = 5;
    private const string TurnaroundCacheKey = "requests:turnaround";
    private const int DuplicateHintLimit = 5;
    private const int MaxCommentLength = 500;
    private const int CommentRateLimitPerFiveMin = 5;
    private const int CommentRateLimitPerHour = 25;

    private static readonly object[] UploadRateLimitLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    private static readonly object[] CommentRateLimitLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    private static object LockFor(object[] stripes, string userId) => stripes[(uint)StringComparer.Ordinal.GetHashCode(userId) % stripes.Length];
    private record CommentRateWindow(int Count, long WindowEndTicks);
    private record UploadRateWindow(long Bytes, long WindowEndTicks);
    [HttpGet]
    public async Task<IResult> GetRequests(
        [FromQuery] MediaType? mediaType = null,
        [FromQuery] MediaRequestStatus? status = null,
        [FromQuery] MediaRequestKind? kind = null,
        [FromQuery] string sort = "votes",
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 20,
        [FromQuery] bool mine = false,
        [FromQuery] bool contributed = false,
        [FromQuery] bool voted = false,
        [FromQuery] bool excludeOwn = false,
        [FromQuery] string? search = null,
        [FromQuery] string? attachments = null,
        [FromQuery] string? genres = null,
        [FromQuery] string? excludeGenres = null,
        [FromQuery] string? tags = null,
        [FromQuery] string? excludeTags = null)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        limit = Math.Clamp(limit, 1, mine || contributed || voted ? 200 : 50);

        var query = context.MediaRequests.AsNoTracking().AsQueryable();

        if (mine)
            query = query.Where(r => r.RequesterId == userId);
        else if (contributed)
        {
            var contributedRequestIds = context.MediaRequestComments
                .Where(c => c.UserId == userId)
                .Where(c => context.MediaRequestUploads.Any(u => u.MediaRequestCommentId == c.Id && !u.FileDeleted))
                .Select(c => c.MediaRequestId)
                .Distinct();
            query = query.Where(r => contributedRequestIds.Contains(r.Id) && (!excludeOwn || r.RequesterId != userId));
        }
        else if (voted)
        {
            query = query.Where(r => context.MediaRequestUpvotes.Any(u => u.MediaRequestId == r.Id && u.UserId == userId)
                                     && (!excludeOwn || r.RequesterId != userId));
        }

        if (!string.IsNullOrWhiteSpace(search))
            query = ApplyTitleSearch(query, search);

        query = ApplyGenreTagFilters(query, new GenreTagFilter(genres, excludeGenres, tags, excludeTags));

        if (mediaType.HasValue)
            query = query.Where(r => r.MediaType == mediaType.Value);

        if (kind.HasValue)
            query = query.Where(r => r.Kind == kind.Value);

        if (status.HasValue)
            query = query.Where(r => r.Status == status.Value);

        if (attachments == "yes")
            query = query.Where(r => context.MediaRequestUploads.Any(u => u.MediaRequestId == r.Id && !u.FileDeleted));
        else if (attachments == "no")
            query = query.Where(r => !context.MediaRequestUploads.Any(u => u.MediaRequestId == r.Id && !u.FileDeleted));

        var totalCount = await query.CountAsync();

        query = sort switch {
            "recent" => query.OrderByDescending(r => r.CreatedAt),
            "completed" => query.OrderByDescending(r => r.CompletedAt).ThenByDescending(r => r.CreatedAt),
            // "top"/default: rank by effective score (raw votes + boosts weighted). Counts stay separate on the row.
            _ => query.OrderByDescending(r => r.UpvoteCount + r.BoostCount * MediaRequest.BoostWeight).ThenByDescending(r => r.CreatedAt),
        };

        var requests = await query.Skip(offset).Take(limit).ToListAsync();
        var requestIds = requests.Select(r => r.Id).ToList();

        var userUpvotes = await context.MediaRequestUpvotes
            .AsNoTracking()
            .Where(u => requestIds.Contains(u.MediaRequestId) && u.UserId == userId)
            .Select(u => u.MediaRequestId)
            .ToListAsync();

        // A request can only be boosted once per user, ever, so this is an all-time check.
        var userBoosts = await context.MediaRequestBoosts
            .AsNoTracking()
            .Where(b => requestIds.Contains(b.MediaRequestId) && b.UserId == userId)
            .Select(b => b.MediaRequestId)
            .ToListAsync();

        var userSubscriptions = await context.MediaRequestSubscriptions
            .AsNoTracking()
            .Where(s => requestIds.Contains(s.MediaRequestId) && s.UserId == userId)
            .Select(s => s.MediaRequestId)
            .ToListAsync();

        var commentCounts = await context.MediaRequestComments
            .AsNoTracking()
            .Where(c => requestIds.Contains(c.MediaRequestId))
            .GroupBy(c => c.MediaRequestId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);

        var uploadCounts = await context.MediaRequestUploads
            .AsNoTracking()
            .Where(u => requestIds.Contains(u.MediaRequestId) && !u.FileDeleted)
            .GroupBy(u => u.MediaRequestId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);

        var referencedDeckIds = requests
            .SelectMany(r => new[] { r.FulfilledDeckId, r.TargetDeckId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var deckTitles = referencedDeckIds.Count > 0
            ? await context.Decks.AsNoTracking()
                .Where(d => referencedDeckIds.Contains(d.DeckId))
                .ToDictionaryAsync(d => d.DeckId, d => d.OriginalTitle)
            : new Dictionary<int, string>();

        var isAdmin = User.IsInRole("Administrator");
        Dictionary<string, string?> requesterNames = new();
        if (isAdmin)
        {
            var requesterIds = requests.Select(r => r.RequesterId).Distinct().ToList();
            if (requesterIds.Count > 0)
            {
                requesterNames = await userContext.Users.AsNoTracking()
                    .Where(u => requesterIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.UserName })
                    .ToDictionaryAsync(u => u.Id, u => u.UserName);
            }
        }

        var upvoteSet = new HashSet<int>(userUpvotes);
        var boostSet = new HashSet<int>(userBoosts);
        var subSet = new HashSet<int>(userSubscriptions);
        var genresAndTags = await LoadGenresAndTagsAsync(requests);

        var dtos = requests.Select(r => new MediaRequestDto
        {
            Id = r.Id,
            Title = r.Title,
            Kind = r.Kind,
            MediaType = r.MediaType,
            ExternalUrl = r.ExternalUrl,
            ExternalLinkType = r.ExternalLinkType,
            Description = r.Description,
            Status = r.Status,
            AdminNote = r.AdminNote,
            TargetDeckId = r.TargetDeckId,
            TargetDeckTitle = r.TargetDeckId.HasValue
                ? deckTitles.GetValueOrDefault(r.TargetDeckId.Value)
                : null,
            FulfilledDeckId = r.FulfilledDeckId,
            FulfilledDeckTitle = r.FulfilledDeckId.HasValue
                ? deckTitles.GetValueOrDefault(r.FulfilledDeckId.Value)
                : null,
            UpvoteCount = r.UpvoteCount,
            BoostCount = r.BoostCount,
            CommentCount = commentCounts.GetValueOrDefault(r.Id, 0),
            UploadCount = uploadCounts.GetValueOrDefault(r.Id, 0),
            HasUserUpvoted = upvoteSet.Contains(r.Id),
            HasUserBoosted = boostSet.Contains(r.Id),
            IsSubscribed = subSet.Contains(r.Id),
            IsOwnRequest = r.RequesterId == userId,
            RequesterName = isAdmin ? requesterNames.GetValueOrDefault(r.RequesterId) : null,
            CreatedAt = r.CreatedAt,
            CompletedAt = r.CompletedAt
        }.WithMetadata(r, genresAndTags)).ToList();

        return Results.Ok(new PaginatedResponse<List<MediaRequestDto>>(dtos, totalCount, limit, offset));
    }

    [HttpGet("facets")]
    public async Task<IResult> GetRequestFacets(
        [FromQuery] MediaType? mediaType = null,
        [FromQuery] MediaRequestStatus? status = null,
        [FromQuery] MediaRequestKind? kind = null,
        [FromQuery] bool mine = false,
        [FromQuery] bool contributed = false,
        [FromQuery] bool voted = false,
        [FromQuery] bool excludeOwn = false,
        [FromQuery] string? search = null,
        [FromQuery] string? attachments = null,
        [FromQuery] string? genres = null,
        [FromQuery] string? excludeGenres = null,
        [FromQuery] string? tags = null,
        [FromQuery] string? excludeTags = null)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var genreTagFilter = new GenreTagFilter(genres, excludeGenres, tags, excludeTags);

        // Shared scope (tab, search, genres and tags) applied to every facet.
        IQueryable<MediaRequest> BaseQuery()
        {
            var q = context.MediaRequests.AsNoTracking().AsQueryable();
            if (mine)
                q = q.Where(r => r.RequesterId == userId);
            else if (contributed)
            {
                var contributedRequestIds = context.MediaRequestComments
                    .Where(c => c.UserId == userId)
                    .Where(c => context.MediaRequestUploads.Any(u => u.MediaRequestCommentId == c.Id && !u.FileDeleted))
                    .Select(c => c.MediaRequestId)
                    .Distinct();
                q = q.Where(r => contributedRequestIds.Contains(r.Id) && (!excludeOwn || r.RequesterId != userId));
            }
            else if (voted)
            {
                q = q.Where(r => context.MediaRequestUpvotes.Any(u => u.MediaRequestId == r.Id && u.UserId == userId)
                                 && (!excludeOwn || r.RequesterId != userId));
            }

            if (!string.IsNullOrWhiteSpace(search))
                q = ApplyTitleSearch(q, search);

            return ApplyGenreTagFilters(q, genreTagFilter);
        }

        // Each facet's counts reflect the OTHER active filters but ignore its own selection,
        // so picking a value never zeroes out the rest of that dimension.
        IQueryable<MediaRequest> WithMediaType(IQueryable<MediaRequest> q) =>
            mediaType.HasValue ? q.Where(r => r.MediaType == mediaType.Value) : q;
        IQueryable<MediaRequest> WithStatus(IQueryable<MediaRequest> q) =>
            status.HasValue ? q.Where(r => r.Status == status.Value) : q;
        IQueryable<MediaRequest> WithKind(IQueryable<MediaRequest> q) =>
            kind.HasValue ? q.Where(r => r.Kind == kind.Value) : q;
        IQueryable<MediaRequest> WithAttachments(IQueryable<MediaRequest> q) =>
            attachments == "yes"
                ? q.Where(r => context.MediaRequestUploads.Any(u => u.MediaRequestId == r.Id && !u.FileDeleted))
                : attachments == "no"
                    ? q.Where(r => !context.MediaRequestUploads.Any(u => u.MediaRequestId == r.Id && !u.FileDeleted))
                    : q;

        var mediaTypeCounts = await WithAttachments(WithKind(WithStatus(BaseQuery())))
            .GroupBy(r => r.MediaType)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync();

        var statusCounts = await WithAttachments(WithKind(WithMediaType(BaseQuery())))
            .GroupBy(r => r.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync();

        var kindCounts = await WithAttachments(WithStatus(WithMediaType(BaseQuery())))
            .GroupBy(r => r.Kind)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync();

        var attachmentBase = WithKind(WithStatus(WithMediaType(BaseQuery())));
        var attachmentTotal = await attachmentBase.CountAsync();
        var attachmentsYes = await attachmentBase
            .CountAsync(r => context.MediaRequestUploads.Any(u => u.MediaRequestId == r.Id && !u.FileDeleted));

        var fullyFiltered = WithAttachments(attachmentBase);
        var genreCounts = await fullyFiltered.SelectMany(r => r.Genres)
            .GroupBy(g => g.Genre)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => (int)g.Key, g => g.Count);
        var tagCounts = await fullyFiltered.SelectMany(r => r.Tags)
            .GroupBy(t => t.TagId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);

        return Results.Ok(new
        {
            mediaTypes = mediaTypeCounts.ToDictionary(x => (int)x.Key, x => x.Count),
            mediaTypeTotal = mediaTypeCounts.Sum(x => x.Count),
            statuses = statusCounts.ToDictionary(x => (int)x.Key, x => x.Count),
            statusTotal = statusCounts.Sum(x => x.Count),
            kinds = kindCounts.ToDictionary(x => (int)x.Key, x => x.Count),
            kindTotal = kindCounts.Sum(x => x.Count),
            attachmentsYes,
            attachmentsNo = attachmentTotal - attachmentsYes,
            attachmentTotal,
            genreCounts,
            tagCounts,
        });
    }

    [HttpGet("turnaround")]
    public async Task<IResult> GetRequestTurnaround()
    {
        if (string.IsNullOrEmpty(currentUserService.UserId))
            return Results.Unauthorized();

        var stats = await memoryCache.GetOrCreateAsync(TurnaroundCacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6);
            return await ComputeTurnaroundAsync();
        });

        return Results.Ok(stats);
    }

    /// <summary>Fulfilment speed measured from the first upload, with still-open requests counted as censored rather than dropped.</summary>
    private async Task<RequestTurnaroundDto> ComputeTurnaroundAsync()
    {
        var now = DateTime.UtcNow;

        // A deleted file still started the clock, so the sample keeps it; only a surviving file makes an open request actionable.
        var firstUploads = await context.MediaRequestUploads.AsNoTracking()
            .GroupBy(u => u.MediaRequestId)
            .Select(g => new { RequestId = g.Key, First = g.Min(u => u.CreatedAt) })
            .ToDictionaryAsync(x => x.RequestId, x => x.First);

        var liveUploads = (await context.MediaRequestUploads.AsNoTracking()
            .Where(u => !u.FileDeleted)
            .Select(u => u.MediaRequestId)
            .Distinct()
            .ToListAsync()).ToHashSet();

        var rows = await context.MediaRequests.AsNoTracking()
            .Where(r => r.Status == MediaRequestStatus.Open
                        || r.Status == MediaRequestStatus.InProgress
                        || r.Status == MediaRequestStatus.Completed)
            .Select(r => new { r.Id, r.Status, r.CreatedAt, r.CompletedAt })
            .ToListAsync();

        var observations = new List<(double Days, bool Completed)>();
        var awaitingAges = new List<double>();
        var readyToProcess = 0;

        foreach (var r in rows)
        {
            var isOpen = r.Status != MediaRequestStatus.Completed;
            if (isOpen)
            {
                if (liveUploads.Contains(r.Id)) readyToProcess++;
                else awaitingAges.Add((now - r.CreatedAt).TotalDays);
            }

            if (!firstUploads.TryGetValue(r.Id, out var uploadedAt)) continue;

            var end = isOpen ? now : r.CompletedAt;
            if (end == null) continue;

            var days = (end.Value - uploadedAt).TotalDays;
            if (days >= 0) observations.Add((days, !isOpen));
        }

        return new RequestTurnaroundDto
        {
            MedianDays = KaplanMeierQuantile(observations, 0.5),
            P75Days = KaplanMeierQuantile(observations, 0.75),
            SampleSize = observations.Count,
            ReadyToProcess = readyToProcess,
            AwaitingFile = awaitingAges.Count,
            MedianAwaitingFileDays = Percentile(awaitingAges, 0.5),
        };
    }

    /// <summary>Time by which the given share of requests is fulfilled, or null when follow-up never reaches that share.</summary>
    private static double? KaplanMeierQuantile(List<(double Days, bool Completed)> observations, double quantile)
    {
        if (observations.Count == 0) return null;

        var ordered = observations.OrderBy(o => o.Days).ToList();
        var survival = 1.0;
        var i = 0;

        while (i < ordered.Count)
        {
            var t = ordered[i].Days;
            var atRisk = ordered.Count - i;
            var events = 0;
            var j = i;

            while (j < ordered.Count && ordered[j].Days.Equals(t))
            {
                if (ordered[j].Completed) events++;
                j++;
            }

            if (events > 0)
            {
                survival *= 1.0 - (double)events / atRisk;
                if (survival <= 1.0 - quantile) return t;
            }

            i = j;
        }

        return null;
    }

    private static double? Percentile(List<double> values, double quantile)
    {
        if (values.Count == 0) return null;

        var ordered = values.OrderBy(v => v).ToList();
        var index = (int)Math.Floor(quantile * (ordered.Count - 1));
        return ordered[index];
    }

    [HttpGet("{id:int}")]
    public async Task<IResult> GetRequest(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var request = await context.MediaRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id);

        if (request == null)
            return Results.NotFound("Request not found");

        var hasUpvoted = await context.MediaRequestUpvotes.AsNoTracking()
            .AnyAsync(u => u.MediaRequestId == id && u.UserId == userId);

        // Boosting a request is a once-ever action per user, so this is an all-time check.
        var hasBoosted = await context.MediaRequestBoosts.AsNoTracking()
            .AnyAsync(b => b.MediaRequestId == id && b.UserId == userId);

        var isSubscribed = await context.MediaRequestSubscriptions.AsNoTracking()
            .AnyAsync(s => s.MediaRequestId == id && s.UserId == userId);

        var commentCount = await context.MediaRequestComments.AsNoTracking()
            .CountAsync(c => c.MediaRequestId == id);

        var uploadCount = await context.MediaRequestUploads.AsNoTracking()
            .CountAsync(u => u.MediaRequestId == id && !u.FileDeleted);

        string? deckTitle = null;
        if (request.FulfilledDeckId.HasValue)
        {
            deckTitle = await context.Decks.AsNoTracking()
                .Where(d => d.DeckId == request.FulfilledDeckId.Value)
                .Select(d => d.OriginalTitle)
                .FirstOrDefaultAsync();
        }

        string? targetDeckTitle = null;
        if (request.TargetDeckId.HasValue)
        {
            targetDeckTitle = await context.Decks.AsNoTracking()
                .Where(d => d.DeckId == request.TargetDeckId.Value)
                .Select(d => d.OriginalTitle)
                .FirstOrDefaultAsync();
        }

        var isAdmin = User.IsInRole("Administrator");
        string? requesterName = null;
        if (isAdmin)
        {
            requesterName = await userContext.Users.AsNoTracking()
                .Where(u => u.Id == request.RequesterId)
                .Select(u => u.UserName)
                .FirstOrDefaultAsync();
        }

        var dto = new MediaRequestDto
        {
            Id = request.Id,
            Title = request.Title,
            Kind = request.Kind,
            MediaType = request.MediaType,
            ExternalUrl = request.ExternalUrl,
            ExternalLinkType = request.ExternalLinkType,
            Description = request.Description,
            Status = request.Status,
            AdminNote = request.AdminNote,
            TargetDeckId = request.TargetDeckId,
            TargetDeckTitle = targetDeckTitle,
            FulfilledDeckId = request.FulfilledDeckId,
            FulfilledDeckTitle = deckTitle,
            UpvoteCount = request.UpvoteCount,
            BoostCount = request.BoostCount,
            CommentCount = commentCount,
            UploadCount = uploadCount,
            HasUserUpvoted = hasUpvoted,
            HasUserBoosted = hasBoosted,
            IsSubscribed = isSubscribed,
            IsOwnRequest = request.RequesterId == userId,
            RequesterName = requesterName,
            CreatedAt = request.CreatedAt,
            CompletedAt = request.CompletedAt
        }.WithMetadata(request, await LoadGenresAndTagsAsync([request]));

        return Results.Ok(dto);
    }

    [HttpPost]
    public async Task<IResult> CreateRequest([FromBody] CreateMediaRequestRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        if (!ModelState.IsValid)
            return Results.ValidationProblem(ModelState.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value!.Errors.Select(e => e.ErrorMessage).ToArray()));

        var targetValidation = ValidateKindAndTarget(model.Kind, model.TargetDeckId);
        if (targetValidation != null)
            return targetValidation;

        var isUpdate = model.Kind == MediaRequestKind.Update;
        var target = isUpdate ? await LoadTargetDeckAsync(model.TargetDeckId!.Value) : null;
        if (isUpdate && target == null)
            return TargetDeckProblem("Referenced deck does not exist.");

        var trimmedTitle = model.Title?.Trim() ?? string.Empty;
        // An update request's title is the target media's title, so an empty one is filled in rather than rejected.
        if (trimmedTitle.Length == 0)
        {
            if (target == null)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["title"] = ["Title must not be empty or whitespace."]
                });

            trimmedTitle = target.OriginalTitle;
        }

        if (!string.IsNullOrWhiteSpace(model.ExternalUrl) &&
            (!Uri.TryCreate(model.ExternalUrl.Trim(), UriKind.Absolute, out var parsedUrl) ||
             (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps)))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["externalUrl"] = ["ExternalUrl must be a valid http or https URL."]
            });

        if (isUpdate)
        {
            var alreadyRequested = await context.MediaRequests.AsNoTracking()
                .AnyAsync(r => r.RequesterId == userId
                               && r.Kind == MediaRequestKind.Update
                               && r.TargetDeckId == model.TargetDeckId
                               && (r.Status == MediaRequestStatus.Open || r.Status == MediaRequestStatus.InProgress));

            if (alreadyRequested)
                return Results.Problem(
                    title: "Duplicate request",
                    detail: "You already have an open update request for this media. Comment on it instead.",
                    statusCode: StatusCodes.Status409Conflict);
        }

        var externalLinkType = !string.IsNullOrWhiteSpace(model.ExternalUrl)
            ? InferLinkType(model.ExternalUrl)
            : (LinkType?)null;

        var request = new MediaRequest
        {
            Title = trimmedTitle,
            Kind = model.Kind,
            // The target deck decides the media type: an update request cannot disagree with the deck it points at.
            MediaType = target?.MediaType ?? model.MediaType,
            TargetDeckId = isUpdate ? model.TargetDeckId : null,
            ExternalUrl = model.ExternalUrl?.Trim(),
            ExternalLinkType = externalLinkType,
            Description = model.Description?.Trim(),
            RequesterId = userId,
            UpvoteCount = 1
        };

        if (MediaRequestMetadataService.WouldQueueFetch(null, request.ExternalUrl) && !requestMetadata.TryConsumeRequesterBudget(userId))
            return LinkBudgetExceeded();

        var queueMetadataFetch = await requestMetadata.ApplyLinkChangeAsync(request, null);

        var limits = await userLimits.GetLimitsAsync(userId);

        try
        {
            await using var transaction = await context.Database
                .BeginTransactionAsync(System.Data.IsolationLevel.Serializable);

            var activeCount = await context.MediaRequests
                .CountAsync(r => r.RequesterId == userId &&
                                 (r.Status == MediaRequestStatus.Open ||
                                  r.Status == MediaRequestStatus.InProgress));

            if (activeCount >= limits.ActiveMediaRequests)
                return Results.Problem(
                    title: "Quota exceeded",
                    detail: LimitMessages.ActiveMediaRequests(limits),
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    extensions: new Dictionary<string, object?>
                    {
                        ["activeCount"] = activeCount,
                        ["limit"] = limits.ActiveMediaRequests,
                        ["plusLimit"] = limits.Allowances.ActiveMediaRequests.Plus,
                        ["isPlus"] = limits.IsPlus
                    });

            context.MediaRequests.Add(request);
            await context.SaveChangesAsync();

            // Auto-upvote
            context.MediaRequestUpvotes.Add(new MediaRequestUpvote
            {
                MediaRequestId = request.Id,
                UserId = userId
            });

            // Auto-subscribe
            context.MediaRequestSubscriptions.Add(new MediaRequestSubscription
            {
                MediaRequestId = request.Id,
                UserId = userId
            });

            activityService.LogWithoutSave(request.Id, userId, RequestAction.RequestCreated,
                JsonSerializer.Serialize(new
                {
                    request.Title,
                    kind = request.Kind.ToString(),
                    mediaType = request.MediaType.ToString(),
                    request.TargetDeckId,
                    request.ExternalUrl
                }),
                ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            if (queueMetadataFetch)
                requestMetadata.QueueFetch(request.Id, request.ExternalUrl);

            logger.LogInformation("Request created: Id={Id}, Title={Title}, UserId={UserId}",
                request.Id, request.Title, userId);

            return Results.Created($"/api/requests/{request.Id}", new { id = request.Id });
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == "40001")
        {
            return Results.Problem(
                title: "Quota exceeded",
                detail: LimitMessages.ActiveMediaRequests(limits),
                statusCode: StatusCodes.Status422UnprocessableEntity,
                extensions: new Dictionary<string, object?>
                {
                    ["activeCount"] = limits.ActiveMediaRequests,
                    ["limit"] = limits.ActiveMediaRequests,
                    ["plusLimit"] = limits.Allowances.ActiveMediaRequests.Plus,
                    ["isPlus"] = limits.IsPlus
                });
        }
    }

    [HttpGet("my-quota")]
    public async Task<IResult> GetMyQuota()
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var activeCount = await context.MediaRequests
            .CountAsync(r => r.RequesterId == userId &&
                             (r.Status == MediaRequestStatus.Open ||
                              r.Status == MediaRequestStatus.InProgress));

        var limits = await userLimits.GetLimitsAsync(userId);
        return Results.Ok(new
        {
            activeCount,
            limit = limits.ActiveMediaRequests,
            plusLimit = limits.Allowances.ActiveMediaRequests.Plus,
            isPlus = limits.IsPlus
        });
    }

    [HttpDelete("{id:int}")]
    public async Task<IResult> DeleteRequest(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var request = await context.MediaRequests
            .Include(r => r.Comments)
            .Include(r => r.Upvotes)
            .Include(r => r.Boosts)
            .Include(r => r.Subscriptions)
            .Include(r => r.Uploads)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (request == null)
            return Results.NotFound("Request not found");

        if (request.RequesterId != userId)
            return Results.Forbid();

        // Best-effort CDN cleanup for uploaded files
        foreach (var upload in request.Uploads.Where(u => !u.FileDeleted))
        {
            try
            {
                await cdnService.DeleteFile(upload.StoragePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete CDN file {Path} for request {Id}", upload.StoragePath, id);
            }
        }

        // Log before deleting (activity logs are kept)
        activityService.LogWithoutSave(request.Id, userId, RequestAction.RequestDeleted,
            JsonSerializer.Serialize(new { request.Title }),
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        context.MediaRequestUploads.RemoveRange(request.Uploads);
        context.MediaRequestComments.RemoveRange(request.Comments);
        context.MediaRequestUpvotes.RemoveRange(request.Upvotes);
        context.MediaRequestBoosts.RemoveRange(request.Boosts);
        context.MediaRequestSubscriptions.RemoveRange(request.Subscriptions);
        context.MediaRequests.Remove(request);

        await context.SaveChangesAsync();

        logger.LogInformation("Request deleted: Id={Id}, UserId={UserId}", id, userId);

        return Results.Ok(new { success = true });
    }

    [HttpPost("{id:int}/upvote")]
    public async Task<IResult> ToggleUpvote(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var requestExists = await context.MediaRequests.AsNoTracking().AnyAsync(r => r.Id == id);
        if (!requestExists)
            return Results.NotFound("Request not found");

        var existing = await context.MediaRequestUpvotes
            .FirstOrDefaultAsync(u => u.MediaRequestId == id && u.UserId == userId);

        bool upvoted;
        await using var transaction = await context.Database.BeginTransactionAsync();

        if (existing != null)
        {
            context.MediaRequestUpvotes.Remove(existing);

            // Upvoting subscribes, so withdrawing it unsubscribes; the Subscribe button restores a wanted one.
            var subscription = await context.MediaRequestSubscriptions
                .FirstOrDefaultAsync(s => s.MediaRequestId == id && s.UserId == userId);
            if (subscription != null)
                context.MediaRequestSubscriptions.Remove(subscription);

            await context.SaveChangesAsync();

            await context.MediaRequests
                .Where(r => r.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.UpvoteCount, r => Math.Max(0, r.UpvoteCount - 1)));

            upvoted = false;
        }
        else
        {
            context.MediaRequestUpvotes.Add(new MediaRequestUpvote
            {
                MediaRequestId = id,
                UserId = userId
            });

            // Auto-subscribe on upvote (if not already subscribed)
            var isSubscribed = await context.MediaRequestSubscriptions
                .AnyAsync(s => s.MediaRequestId == id && s.UserId == userId);

            if (!isSubscribed)
            {
                context.MediaRequestSubscriptions.Add(new MediaRequestSubscription
                {
                    MediaRequestId = id,
                    UserId = userId
                });
            }

            try
            {
                await context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation())
            {
                await transaction.RollbackAsync();
                return Results.Ok(new { upvoted = true, upvoteCount = await GetUpvoteCount(id), subscribed = true });
            }

            await context.MediaRequests
                .Where(r => r.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.UpvoteCount, r => r.UpvoteCount + 1));

            upvoted = true;
        }

        await transaction.CommitAsync();

        return Results.Ok(new { upvoted, upvoteCount = await GetUpvoteCount(id), subscribed = upvoted });
    }

    private async Task<int> GetUpvoteCount(int id)
    {
        var upvoteCount = await context.MediaRequests.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => r.UpvoteCount)
            .FirstAsync();
        return Math.Max(0, upvoteCount);
    }

    [HttpGet("{id:int}/upvote")]
    public async Task<IResult> CheckUpvote(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var hasUpvoted = await context.MediaRequestUpvotes.AsNoTracking()
            .AnyAsync(u => u.MediaRequestId == id && u.UserId == userId);

        return Results.Ok(new { upvoted = hasUpvoted });
    }

    /// <summary>
    /// Applies a permanent +<see cref="MediaRequest.BoostWeight"/> votes boost to a request. Every Jiten+ user
    /// gets <see cref="MonthlyBoostLimit"/> boosts per calendar month (UTC).
    /// </summary>
    [HttpPost("{id:int}/boost")]
    [JitenPlus(Feature = "request-boosts")]
    public async Task<IResult> BoostRequest(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var request = await context.MediaRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        // Only active requests are boostable — boosting is about steering what gets worked on next.
        if (request.Status != MediaRequestStatus.Open && request.Status != MediaRequestStatus.InProgress)
            return Results.BadRequest("Only open or in-progress requests can be boosted.");

        var now = DateTime.UtcNow;
        var (monthStart, nextMonthStart) = CurrentMonthWindow(now);

        // A request can only ever be boosted once per user, so the uniqueness check is all-time.
        var alreadyBoosted = await context.MediaRequestBoosts.AsNoTracking()
            .AnyAsync(b => b.UserId == userId && b.MediaRequestId == id);

        if (alreadyBoosted)
            return Results.Problem(
                title: "Already boosted",
                detail: "You have already boosted this request. Each request can only be boosted once.",
                statusCode: StatusCodes.Status409Conflict);

        // The 5-per-month allowance is separate: it caps how many distinct requests you can boost each month.
        var usedThisMonth = await context.MediaRequestBoosts.AsNoTracking()
            .CountAsync(b => b.UserId == userId && b.CreatedAt >= monthStart && b.CreatedAt < nextMonthStart);
        if (usedThisMonth >= MonthlyBoostLimit)
            return Results.Problem(
                title: "No boosts left",
                detail: $"You have used all {MonthlyBoostLimit} of your monthly boosts. Your allowance resets on {nextMonthStart:MMMM d} (UTC).",
                statusCode: StatusCodes.Status422UnprocessableEntity,
                extensions: new Dictionary<string, object?>
                {
                    ["used"] = usedThisMonth,
                    ["limit"] = MonthlyBoostLimit,
                    ["remaining"] = 0,
                    ["resetAt"] = nextMonthStart
                });

        await using var transaction = await context.Database.BeginTransactionAsync();

        context.MediaRequestBoosts.Add(new MediaRequestBoost
        {
            MediaRequestId = id,
            UserId = userId,
            CreatedAt = now
        });
        await context.SaveChangesAsync();

        await context.MediaRequests
            .Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.BoostCount, r => r.BoostCount + 1));

        await transaction.CommitAsync();

        var boostCount = request.BoostCount + 1;
        var used = usedThisMonth + 1;
        logger.LogInformation("Request boosted: Id={Id}, UserId={UserId}, BoostCount={BoostCount}", id, userId, boostCount);

        return Results.Ok(new
        {
            boostCount,
            balance = new
            {
                used,
                limit = MonthlyBoostLimit,
                remaining = Math.Max(0, MonthlyBoostLimit - used),
                resetAt = nextMonthStart
            }
        });
    }

    [HttpGet("boost-balance")]
    [JitenPlus(Feature = "request-boosts")]
    public async Task<IResult> GetBoostBalance()
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var (monthStart, nextMonthStart) = CurrentMonthWindow(DateTime.UtcNow);
        var used = await context.MediaRequestBoosts.AsNoTracking()
            .CountAsync(b => b.UserId == userId && b.CreatedAt >= monthStart && b.CreatedAt < nextMonthStart);

        return Results.Ok(new
        {
            used,
            limit = MonthlyBoostLimit,
            remaining = Math.Max(0, MonthlyBoostLimit - used),
            resetAt = nextMonthStart
        });
    }

    [HttpPost("{id:int}/subscribe")]
    public async Task<IResult> Subscribe(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var requestExists = await context.MediaRequests.AsNoTracking().AnyAsync(r => r.Id == id);
        if (!requestExists)
            return Results.NotFound("Request not found");

        var existing = await context.MediaRequestSubscriptions
            .AnyAsync(s => s.MediaRequestId == id && s.UserId == userId);

        if (existing)
            return Results.Ok(new { subscribed = true });

        context.MediaRequestSubscriptions.Add(new MediaRequestSubscription
        {
            MediaRequestId = id,
            UserId = userId
        });

        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
        }

        return Results.Ok(new { subscribed = true });
    }

    [HttpDelete("{id:int}/subscribe")]
    public async Task<IResult> Unsubscribe(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var subscription = await context.MediaRequestSubscriptions
            .FirstOrDefaultAsync(s => s.MediaRequestId == id && s.UserId == userId);

        if (subscription == null)
            return Results.Ok(new { subscribed = false });

        context.MediaRequestSubscriptions.Remove(subscription);

        await context.SaveChangesAsync();
        return Results.Ok(new { subscribed = false });
    }

    [HttpGet("{id:int}/subscribe")]
    public async Task<IResult> CheckSubscription(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var isSubscribed = await context.MediaRequestSubscriptions.AsNoTracking()
            .AnyAsync(s => s.MediaRequestId == id && s.UserId == userId);

        return Results.Ok(new { subscribed = isSubscribed });
    }

    [HttpPost("{id:int}/comments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBodySize)]
    public async Task<IResult> AddComment(int id, [FromForm] string? text, [FromForm] IFormFile[]? files)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var hasText = !string.IsNullOrWhiteSpace(text);
        var hasFiles = files is { Length: > 0 };

        if (!hasText && !hasFiles)
            return Results.BadRequest("Comment text or files are required");

        if (hasText && text!.Trim().Length > MaxCommentLength)
            return Results.BadRequest($"Comment text must not exceed {MaxCommentLength} characters");

        var request = await context.MediaRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id);

        if (request == null)
            return Results.NotFound("Request not found");

        if (request.Status != MediaRequestStatus.Open && request.Status != MediaRequestStatus.InProgress)
            return Results.BadRequest("Comments are only allowed on open or in-progress requests");

        long totalSize = 0;
        if (hasFiles)
        {
            foreach (var file in files!)
            {
                var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (!AllowedExtensions.Contains(ext))
                    return Results.BadRequest($"File type '{ext}' is not allowed. Accepted: {string.Join(", ", AllowedExtensions)}");
            }

            totalSize = files.Sum(f => f.Length);
            if (totalSize > MaxUploadSize)
                return Results.BadRequest("Total file size exceeds 100MB");
        }

        var commentLock = LockFor(CommentRateLimitLocks, userId);
        lock (commentLock)
        {
            var now = DateTime.UtcNow;
            if (!memoryCache.TryGetValue($"c5m:{userId}", out CommentRateWindow? w5) || w5 == null || now.Ticks >= w5.WindowEndTicks)
                w5 = new CommentRateWindow(0, now.AddMinutes(5).Ticks);
            if (!memoryCache.TryGetValue($"c1h:{userId}", out CommentRateWindow? w1h) || w1h == null || now.Ticks >= w1h.WindowEndTicks)
                w1h = new CommentRateWindow(0, now.AddHours(1).Ticks);

            if (w5.Count >= CommentRateLimitPerFiveMin)
            {
                var retryAfter = Math.Max(1, (int)Math.Ceiling(TimeSpan.FromTicks(w5.WindowEndTicks - now.Ticks).TotalSeconds));
                Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "request-comment"),
                                                new KeyValuePair<string, object?>("partition", "user"));
                return Results.Problem("You are posting too frequently. Please wait before commenting again.", statusCode: 429);
            }
            if (w1h.Count >= CommentRateLimitPerHour)
            {
                var retryAfter = Math.Max(1, (int)Math.Ceiling(TimeSpan.FromTicks(w1h.WindowEndTicks - now.Ticks).TotalSeconds));
                Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "request-comment"),
                                                new KeyValuePair<string, object?>("partition", "user"));
                return Results.Problem("You have reached the hourly comment limit. Please try again later.", statusCode: 429);
            }

            memoryCache.Set($"c5m:{userId}", w5 with { Count = w5.Count + 1 }, TimeSpan.FromTicks(w5.WindowEndTicks - now.Ticks));
            memoryCache.Set($"c1h:{userId}", w1h with { Count = w1h.Count + 1 }, TimeSpan.FromTicks(w1h.WindowEndTicks - now.Ticks));
        }

        if (hasFiles)
        {
            var cacheKey = $"upload_bytes:{userId}";
            var uploadLock = LockFor(UploadRateLimitLocks, userId);
            lock (uploadLock)
            {
                var now = DateTime.UtcNow;
                if (!memoryCache.TryGetValue(cacheKey, out UploadRateWindow? window) || window == null || now.Ticks >= window.WindowEndTicks)
                    window = new UploadRateWindow(0L, now.AddHours(24).Ticks);

                if (window.Bytes + totalSize > MaxUploadBytesPerDay)
                {
                    var remainingMb = Math.Max(0, (MaxUploadBytesPerDay - window.Bytes) / (1024 * 1024));
                    var retryAfter = Math.Max(1, (int)Math.Ceiling(TimeSpan.FromTicks(window.WindowEndTicks - now.Ticks).TotalSeconds));
                    Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                    RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "request-upload-bytes"),
                                                    new KeyValuePair<string, object?>("partition", "user"));
                    return Results.Problem(
                        $"Upload limit of {MaxUploadBytesPerDay / (1024 * 1024)}MB per 24 hours exceeded. Remaining: {remainingMb}MB",
                        statusCode: 429);
                }

                memoryCache.Set(cacheKey, window with { Bytes = window.Bytes + totalSize }, TimeSpan.FromTicks(window.WindowEndTicks - now.Ticks));
            }
        }

        var comment = new MediaRequestComment
        {
            MediaRequestId = id,
            UserId = userId,
            Text = hasText ? text!.Trim() : null
        };

        string? uploadedStoragePath = null;

        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            context.MediaRequestComments.Add(comment);
            await context.SaveChangesAsync();

            if (hasFiles)
            {
                int originalFileCount = files!.Length;
                var displayName = files.Length == 1
                    ? SanitiseFileName(files[0].FileName)
                    : string.Join(", ", files.Select(f => SanitiseFileName(f.FileName)));

                if (displayName.Length > 255)
                {
                    var suffix = originalFileCount > 1 ? $"... (+{originalFileCount} files)" : "...";
                    displayName = displayName[..(255 - suffix.Length)] + suffix;
                }

                using var ms = new MemoryStream();
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    foreach (var file in files)
                    {
                        var entry = archive.CreateEntry(SanitiseFileName(file.FileName), CompressionLevel.Fastest);
                        await using var entryStream = entry.Open();
                        await file.CopyToAsync(entryStream);
                    }
                }

                var fileBytes = ms.ToArray();
                var storagePath = $"requests/{id}/{Guid.NewGuid():N}.zip";
                await cdnService.UploadFile(fileBytes, storagePath);
                uploadedStoragePath = storagePath;

                var upload = new MediaRequestUpload
                {
                    MediaRequestCommentId = comment.Id,
                    MediaRequestId = id,
                    FileName = displayName,
                    StoragePath = storagePath,
                    FileSize = fileBytes.Length,
                    OriginalFileCount = originalFileCount
                };

                context.MediaRequestUploads.Add(upload);

                activityService.LogWithoutSave(id, userId, RequestAction.FileUploaded,
                    JsonSerializer.Serialize(new { commentId = comment.Id, fileName = displayName, fileSize = fileBytes.Length }),
                    ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

                await context.SaveChangesAsync();
            }
            else
            {
                var textPreview = comment.Text!.Length > 100 ? comment.Text[..100] + "..." : comment.Text;
                activityService.LogWithoutSave(id, userId, RequestAction.CommentAdded,
                    JsonSerializer.Serialize(new { commentId = comment.Id, textPreview }),
                    ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

                await context.SaveChangesAsync();
            }

            await transaction.CommitAsync();
        }
        catch (Exception) when (uploadedStoragePath != null)
        {
            logger.LogError("Failed to complete comment+upload transaction, cleaning up CDN file {Path}", uploadedStoragePath);
            try { await cdnService.DeleteFile(uploadedStoragePath); }
            catch { /* best effort */ }
            throw;
        }

        if (hasFiles)
        {
            try
            {
                if (userId != request.RequesterId)
                {
                    await notificationService.Notify(
                        request.RequesterId,
                        NotificationType.RequestFileUploaded,
                        "File uploaded to your request",
                        $"A file was uploaded to \"{request.Title}\".",
                        $"/requests/{id}");
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to send file upload notification for request {Id}", id);
            }
        }

        return Results.Ok(new { id = comment.Id });
    }

    [HttpPut("{id:int}/comments/{commentId:int}")]
    public async Task<IResult> EditComment(int id, int commentId, [FromBody] AddMediaRequestCommentRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var trimmedText = model.Text?.Trim();
        if (string.IsNullOrEmpty(trimmedText))
            return Results.BadRequest("Comment text must not be empty.");
        if (trimmedText.Length > MaxCommentLength)
            return Results.BadRequest($"Comment text must not exceed {MaxCommentLength} characters.");

        var request = await context.MediaRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        var comment = await context.MediaRequestComments.FirstOrDefaultAsync(c => c.Id == commentId && c.MediaRequestId == id);
        if (comment == null)
            return Results.NotFound("Comment not found");

        if (comment.UserId != userId)
            return Results.Forbid();

        // Admin comments can be edited regardless of request status; normal comments only on open/in-progress.
        if (comment.ParentCommentId == null &&
            request.Status != MediaRequestStatus.Open && request.Status != MediaRequestStatus.InProgress)
            return Results.BadRequest("Comments cannot be edited on completed or rejected requests.");

        comment.Text = trimmedText;
        comment.UpdatedAt = DateTime.UtcNow;

        var textPreview = trimmedText.Length > 100 ? trimmedText[..100] + "..." : trimmedText;
        activityService.LogWithoutSave(id, userId, RequestAction.CommentEdited,
            JsonSerializer.Serialize(new { commentId, textPreview }),
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        await context.SaveChangesAsync();

        return Results.Ok(new { success = true });
    }

    [HttpPost("{id:int}/comments/{commentId:int}/admin-comment")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> AddAdminComment(int id, int commentId, [FromBody] AddMediaRequestCommentRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var trimmedText = model.Text?.Trim();
        if (string.IsNullOrEmpty(trimmedText))
            return Results.BadRequest("Comment text must not be empty.");
        if (trimmedText.Length > MaxCommentLength)
            return Results.BadRequest($"Comment text must not exceed {MaxCommentLength} characters.");

        var request = await context.MediaRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        var parent = await context.MediaRequestComments.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == commentId && c.MediaRequestId == id);
        if (parent == null)
            return Results.NotFound("Comment not found");
        if (parent.ParentCommentId != null)
            return Results.BadRequest("Cannot add an admin comment to another admin comment.");

        var comment = new MediaRequestComment
        {
            MediaRequestId = id,
            UserId = userId,
            Text = trimmedText,
            ParentCommentId = commentId
        };

        context.MediaRequestComments.Add(comment);
        await context.SaveChangesAsync();

        var textPreview = trimmedText.Length > 100 ? trimmedText[..100] + "..." : trimmedText;
        activityService.LogWithoutSave(id, userId, RequestAction.AdminCommentAdded,
            JsonSerializer.Serialize(new { commentId = comment.Id, parentCommentId = commentId, textPreview }),
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        await context.SaveChangesAsync();

        try
        {
            if (parent.UserId != userId)
            {
                await notificationService.Notify(
                    parent.UserId,
                    NotificationType.RequestAdminComment,
                    "An admin replied to your comment",
                    $"An admin commented on your comment on \"{request.Title}\".",
                    $"/requests/{id}");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to send admin comment notification for request {Id}", id);
        }

        return Results.Ok(new { id = comment.Id });
    }

    [HttpPut("{id:int}/edit-description")]
    public async Task<IResult> EditDescription(int id, [FromBody] EditRequestDescriptionRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        if (!ModelState.IsValid)
            return Results.ValidationProblem(ModelState.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value!.Errors.Select(e => e.ErrorMessage).ToArray()));

        if (!string.IsNullOrWhiteSpace(model.ExternalUrl) &&
            (!Uri.TryCreate(model.ExternalUrl.Trim(), UriKind.Absolute, out var parsedUrl) ||
             (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps)))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["externalUrl"] = ["ExternalUrl must be a valid http or https URL."]
            });

        var request = await context.MediaRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        if (request.RequesterId != userId)
            return Results.Forbid();

        if (request.Status != MediaRequestStatus.Open && request.Status != MediaRequestStatus.InProgress)
            return Results.BadRequest("Request cannot be edited in its current status.");

        // Omitting the target leaves it untouched, so a plain description edit never has to resend it.
        var retargeted = model.TargetDeckId.HasValue && model.TargetDeckId != request.TargetDeckId;
        if (model.TargetDeckId.HasValue)
        {
            if (request.Kind != MediaRequestKind.Update)
                return TargetDeckProblem("Only update requests can target existing media.");

            if (model.TargetDeckId is not > 0)
                return TargetDeckProblem("Select the media this request updates.");

            var target = await LoadTargetDeckAsync(model.TargetDeckId.Value);
            if (target == null)
                return TargetDeckProblem("Referenced deck does not exist.");

            if (retargeted)
            {
                var alreadyRequested = await context.MediaRequests.AsNoTracking()
                    .AnyAsync(r => r.Id != id
                                   && r.RequesterId == userId
                                   && r.Kind == MediaRequestKind.Update
                                   && r.TargetDeckId == model.TargetDeckId
                                   && (r.Status == MediaRequestStatus.Open || r.Status == MediaRequestStatus.InProgress));

                if (alreadyRequested)
                    return Results.Problem(
                        title: "Duplicate request",
                        detail: "You already have another open update request for this media.",
                        statusCode: StatusCodes.Status409Conflict);

                request.TargetDeckId = model.TargetDeckId;
                request.MediaType = target.MediaType;
            }
        }

        var externalLinkType = !string.IsNullOrWhiteSpace(model.ExternalUrl)
            ? InferLinkType(model.ExternalUrl)
            : (LinkType?)null;

        var previousUrl = request.ExternalUrl;
        var newUrl = model.ExternalUrl?.Trim();
        if (MediaRequestMetadataService.WouldQueueFetch(previousUrl, newUrl) && !requestMetadata.TryConsumeRequesterBudget(userId))
            return LinkBudgetExceeded();

        request.Description = model.Description?.Trim();
        request.ExternalUrl = newUrl;
        request.ExternalLinkType = externalLinkType;
        request.UpdatedAt = DateTime.UtcNow;

        var queueMetadataFetch = await requestMetadata.ApplyLinkChangeAsync(request, previousUrl);

        activityService.LogWithoutSave(id, userId, RequestAction.RequestEditedByRequester,
            retargeted ? JsonSerializer.Serialize(new { newTargetDeckId = request.TargetDeckId }) : null,
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        await context.SaveChangesAsync();

        if (queueMetadataFetch)
            requestMetadata.QueueFetch(request.Id, request.ExternalUrl);

        return Results.Ok(new { success = true });
    }

    [HttpGet("{id:int}/comments")]
    public async Task<IResult> GetComments(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var isAdmin = User.IsInRole("Administrator");

        var request = await context.MediaRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id);

        if (request == null)
            return Results.NotFound("Request not found");

        var comments = await context.MediaRequestComments.AsNoTracking()
            .Include(c => c.Upload)
            .Where(c => c.MediaRequestId == id)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync();

        Dictionary<string, string?> userNames = new();
        if (isAdmin)
        {
            var allUserIds = comments.Select(c => c.UserId).Distinct().ToList();

            if (allUserIds.Count > 0)
            {
                var users = await userContext.Users
                    .AsNoTracking()
                    .Where(u => allUserIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.UserName })
                    .ToListAsync();

                userNames = users.ToDictionary(u => u.Id, u => u.UserName);
            }
        }

        MediaRequestCommentDto BuildDto(MediaRequestComment c)
        {
            var isAdminComment = c.ParentCommentId != null;
            var role = isAdminComment ? "Admin" : (c.UserId == request.RequesterId ? "Requester" : "Contributor");

            MediaRequestUploadDto? uploadDto = null;
            if (c.Upload != null)
            {
                if (isAdmin)
                {
                    uploadDto = new MediaRequestUploadAdminDto
                    {
                        Id = c.Upload.Id,
                        FileName = c.Upload.FileName,
                        FileSize = c.Upload.FileSize,
                        OriginalFileCount = c.Upload.OriginalFileCount,
                        CreatedAt = c.Upload.CreatedAt,
                        UploaderName = userNames.GetValueOrDefault(c.UserId),
                        AdminReviewed = c.Upload.AdminReviewed,
                        AdminNote = c.Upload.AdminNote,
                        FileDeleted = c.Upload.FileDeleted
                    };
                }
                else
                {
                    uploadDto = new MediaRequestUploadDto
                    {
                        Id = c.Upload.Id,
                        FileSize = c.Upload.FileSize,
                        OriginalFileCount = c.Upload.OriginalFileCount,
                        CreatedAt = c.Upload.CreatedAt
                    };
                }
            }

            return new MediaRequestCommentDto
            {
                Id = c.Id,
                Text = c.Text,
                Role = role,
                IsOwnComment = c.UserId == userId,
                IsAdminComment = isAdminComment,
                UserName = isAdmin ? userNames.GetValueOrDefault(c.UserId) : null,
                Upload = uploadDto,
                CreatedAt = c.CreatedAt,
                UpdatedAt = c.UpdatedAt
            };
        }

        var repliesByParent = comments
            .Where(c => c.ParentCommentId != null)
            .GroupBy(c => c.ParentCommentId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.CreatedAt).ToList());

        var dtos = comments
            .Where(c => c.ParentCommentId == null)
            .Select(c =>
            {
                var dto = BuildDto(c);
                if (repliesByParent.TryGetValue(c.Id, out var replies))
                    dto.AdminComments = replies.Select(BuildDto).ToList();
                return dto;
            })
            .ToList();

        return Results.Ok(dtos);
    }

    [HttpGet("duplicate-check")]
    public async Task<IResult> DuplicateCheck([FromQuery] string? title, [FromQuery] int? targetDeckId, [FromQuery] string? externalUrl,
        [FromQuery] MediaType? mediaType, [FromServices] MediaDuplicateService duplicateFinder)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var existingUpdateRequests = targetDeckId is > 0
            ? await context.MediaRequests.AsNoTracking()
                .Where(r => r.Kind == MediaRequestKind.Update
                            && r.TargetDeckId == targetDeckId
                            && (r.Status == MediaRequestStatus.Open || r.Status == MediaRequestStatus.InProgress))
                .OrderByDescending(r => r.UpvoteCount + r.BoostCount * MediaRequest.BoostWeight)
                .Take(5)
                .Select(r => new DuplicateCheckRequestDto
                {
                    Id = r.Id,
                    Title = r.Title,
                    MediaType = r.MediaType,
                    Status = r.Status,
                    UpvoteCount = r.UpvoteCount + r.BoostCount * MediaRequest.BoostWeight
                })
                .ToListAsync()
            : [];

        string?[] urls = [externalUrl];
        var existingDecks = await duplicateFinder.FindDecks(title, urls, DuplicateHintLimit, mediaType);
        var existingRequests = await duplicateFinder.FindRequests(title, urls, DuplicateHintLimit, mediaType);

        return Results.Ok(new DuplicateCheckResultDto
        {
            ExistingDecks = existingDecks,
            ExistingRequests = existingRequests,
            ExistingUpdateRequests = existingUpdateRequests
        });
    }

    // Admin endpoints

    [HttpPut("{id:int}/status")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> UpdateStatus(int id, [FromBody] UpdateRequestStatusRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var request = await context.MediaRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        // Same-status no-op
        if (request.Status == model.Status)
            return Results.Ok(new { success = true });

        // Validate transition
        var allowed = GetAllowedTransitions(request.Status);
        if (!allowed.Contains(model.Status))
            return Results.Conflict($"Cannot transition from {request.Status} to {model.Status}");

        // A deck created from this request is already linked, so completing it needs no payload deck id
        var fulfilledDeckId = model.FulfilledDeckId ?? request.FulfilledDeckId;

        // Validate payload rules
        if (model.Status == MediaRequestStatus.Completed)
        {
            if (!fulfilledDeckId.HasValue)
                return Results.BadRequest("fulfilledDeckId is required when completing a request");

            var deckExists = await context.Decks.AsNoTracking()
                .AnyAsync(d => d.DeckId == fulfilledDeckId.Value);
            if (!deckExists)
                return Results.BadRequest("Referenced deck does not exist");
        }

        if (model.Status == MediaRequestStatus.Rejected)
        {
            if (string.IsNullOrWhiteSpace(model.AdminNote))
                return Results.BadRequest("adminNote is required when rejecting a request");
        }

        if (model.Status != MediaRequestStatus.Completed && model.FulfilledDeckId.HasValue)
            return Results.BadRequest("fulfilledDeckId must be omitted for non-Completed status");

        request.Status = model.Status;
        request.AdminNote = model.AdminNote?.Trim();
        if (model.Status == MediaRequestStatus.Completed)
            request.FulfilledDeckId = fulfilledDeckId;
        request.UpdatedAt = DateTime.UtcNow;
        if (model.Status is MediaRequestStatus.Completed or MediaRequestStatus.Rejected)
            request.CompletedAt = DateTime.UtcNow;

        var action = model.Status switch
        {
            MediaRequestStatus.Open => RequestAction.StatusChangedToOpen,
            MediaRequestStatus.InProgress => RequestAction.StatusChangedToInProgress,
            MediaRequestStatus.Completed => RequestAction.StatusChangedToCompleted,
            MediaRequestStatus.Rejected => RequestAction.StatusChangedToRejected,
            _ => RequestAction.StatusChangedToInProgress
        };

        var detail = model.Status switch
        {
            MediaRequestStatus.Completed => JsonSerializer.Serialize(new { deckId = fulfilledDeckId, model.AdminNote }),
            MediaRequestStatus.Rejected => JsonSerializer.Serialize(new { model.AdminNote }),
            _ => null
        };

        activityService.LogWithoutSave(id, userId, action, detail,
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        await context.SaveChangesAsync();

        // Best-effort notification dispatch
        try
        {
            var isUpdateRequest = request.Kind == MediaRequestKind.Update;
            var completionVerb = isUpdateRequest ? "updated" : "completed";

            var notifTitle = model.Status switch
            {
                MediaRequestStatus.Open => "Request reopened",
                MediaRequestStatus.InProgress => "Request in progress",
                MediaRequestStatus.Completed => isUpdateRequest ? "Media updated" : "Request completed",
                MediaRequestStatus.Rejected => "Request rejected",
                _ => "Request updated"
            };

            var notifMessage = model.Status switch
            {
                MediaRequestStatus.Open => $"\"{request.Title}\" has been reopened.",
                MediaRequestStatus.InProgress => $"\"{request.Title}\" is now being worked on.",
                MediaRequestStatus.Completed => string.IsNullOrWhiteSpace(model.AdminNote)
                    ? $"\"{request.Title}\" has been {completionVerb}!"
                    : $"\"{request.Title}\" has been {completionVerb}! Note: {model.AdminNote}",
                MediaRequestStatus.Rejected => $"\"{request.Title}\" has been rejected. Reason: {model.AdminNote}",
                _ => $"\"{request.Title}\" status has changed."
            };

            var notifType = model.Status == MediaRequestStatus.Completed
                ? NotificationType.RequestCompleted
                : NotificationType.RequestStatusChanged;

            var linkUrl = model.Status == MediaRequestStatus.Completed && fulfilledDeckId.HasValue
                ? $"/decks/media/{fulfilledDeckId.Value}/detail"
                : $"/requests/{id}";

            if (model.Status == MediaRequestStatus.Open || model.Status == MediaRequestStatus.InProgress)
            {
                if (request.RequesterId != userId)
                    await notificationService.Notify(request.RequesterId, notifType, notifTitle, notifMessage, linkUrl);
            }
            else if (model.Status == MediaRequestStatus.Rejected || model.Status == MediaRequestStatus.Completed)
            {
                var subscriberIds = await context.MediaRequestSubscriptions.AsNoTracking()
                    .Where(s => s.MediaRequestId == id && s.UserId != userId)
                    .Select(s => s.UserId)
                    .ToListAsync();

                if (!subscriberIds.Contains(request.RequesterId) && request.RequesterId != userId)
                    subscriberIds.Add(request.RequesterId);

                await notificationService.NotifyMany(subscriberIds, notifType, notifTitle, notifMessage, linkUrl);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to send notifications for request {Id}", id);
        }

        logger.LogInformation("Request status updated: Id={Id}, Status={Status}, AdminUserId={UserId}",
            id, model.Status, userId);

        return Results.Ok(new { success = true });
    }

    [HttpGet("{id:int}/activity-log")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> GetActivityLog(int id)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var logs = await context.RequestActivityLogs.AsNoTracking()
            .Where(l => l.MediaRequestId == id)
            .OrderByDescending(l => l.CreatedAt)
            .Take(100)
            .ToListAsync();

        var userIds = logs.Select(l => l.UserId).Distinct().ToList();
        var userNames = userIds.Count > 0
            ? await userContext.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.UserName)
            : new Dictionary<string, string?>();

        var dtos = logs.Select(l => new RequestActivityLogDto
        {
            Id = l.Id,
            MediaRequestId = l.MediaRequestId,
            UserId = l.UserId,
            UserName = userNames.GetValueOrDefault(l.UserId),
            TargetUserId = l.TargetUserId,
            Action = l.Action,
            Detail = l.Detail,
            CreatedAt = l.CreatedAt
        }).ToList();

        return Results.Ok(dtos);
    }

    [HttpGet("~/api/admin/request-activity")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> GetGlobalActivityLog(
        [FromQuery] string? userId = null,
        [FromQuery] RequestAction? action = null,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50)
    {
        var currentUserId = currentUserService.UserId;
        if (string.IsNullOrEmpty(currentUserId))
            return Results.Unauthorized();

        limit = Math.Clamp(limit, 1, 100);

        var query = context.RequestActivityLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrEmpty(userId))
            query = query.Where(l => l.UserId == userId);

        if (action.HasValue)
            query = query.Where(l => l.Action == action.Value);

        var totalCount = await query.CountAsync();

        var logs = await query
            .OrderByDescending(l => l.CreatedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync();

        // Fetch request titles for display
        var requestIds = logs.Where(l => l.MediaRequestId.HasValue)
            .Select(l => l.MediaRequestId!.Value)
            .Distinct()
            .ToList();

        var requestTitles = requestIds.Count > 0
            ? await context.MediaRequests.AsNoTracking()
                .Where(r => requestIds.Contains(r.Id))
                .ToDictionaryAsync(r => r.Id, r => r.Title)
            : new Dictionary<int, string>();

        var userIds = logs.Select(l => l.UserId).Distinct().ToList();
        var userNames = userIds.Count > 0
            ? await userContext.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.UserName)
            : new Dictionary<string, string?>();

        var dtos = logs.Select(l => new RequestActivityLogDto
        {
            Id = l.Id,
            MediaRequestId = l.MediaRequestId,
            RequestTitle = l.MediaRequestId.HasValue
                ? requestTitles.GetValueOrDefault(l.MediaRequestId.Value)
                : null,
            UserId = l.UserId,
            UserName = userNames.GetValueOrDefault(l.UserId),
            TargetUserId = l.TargetUserId,
            Action = l.Action,
            Detail = l.Detail,
            CreatedAt = l.CreatedAt
        }).ToList();

        return Results.Ok(new PaginatedResponse<List<RequestActivityLogDto>>(dtos, totalCount, limit, offset));
    }

    [HttpGet("~/api/admin/request-user-summary/{targetUserId}")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> GetUserSummary(string targetUserId)
    {
        var currentUserId = currentUserService.UserId;
        if (string.IsNullOrEmpty(currentUserId))
            return Results.Unauthorized();

        var summary = new RequestUserSummaryDto
        {
            RequestCount = await context.MediaRequests.AsNoTracking()
                .CountAsync(r => r.RequesterId == targetUserId),
            UpvoteCount = await context.MediaRequestUpvotes.AsNoTracking()
                .CountAsync(u => u.UserId == targetUserId),
            BoostCount = await context.MediaRequestBoosts.AsNoTracking()
                .CountAsync(b => b.UserId == targetUserId),
            SubscriptionCount = await context.MediaRequestSubscriptions.AsNoTracking()
                .CountAsync(s => s.UserId == targetUserId),
            UploadCount = await context.MediaRequestUploads.AsNoTracking()
                .CountAsync(u => u.Comment != null && u.Comment.UserId == targetUserId),
            FulfilledCount = await context.MediaRequests.AsNoTracking()
                .CountAsync(r => r.RequesterId == targetUserId && r.Status == MediaRequestStatus.Completed)
        };

        return Results.Ok(summary);
    }

    [HttpDelete("{id:int}/uploads/{uploadId:int}")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> DeleteUpload(int id, int uploadId)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var upload = await context.MediaRequestUploads
            .Include(u => u.Comment)
            .FirstOrDefaultAsync(u => u.Id == uploadId && u.MediaRequestId == id);

        if (upload == null)
            return Results.NotFound("Upload not found");

        if (!upload.FileDeleted)
        {
            try
            {
                await cdnService.DeleteFile(upload.StoragePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete CDN file {Path}", upload.StoragePath);
            }
        }

        activityService.LogWithoutSave(id, userId, RequestAction.FileDeletedByAdmin,
            JsonSerializer.Serialize(new { uploadId, upload.FileName }),
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        upload.FileDeleted = true;

        await context.SaveChangesAsync();

        logger.LogInformation("Upload deleted by admin: UploadId={UploadId}, RequestId={RequestId}, AdminUserId={UserId}",
            uploadId, id, userId);

        return Results.Ok(new { success = true });
    }

    [HttpPut("{id:int}/uploads/{uploadId:int}/review")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> ReviewUpload(int id, int uploadId, [FromBody] AdminReviewUploadRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var upload = await context.MediaRequestUploads
            .Include(u => u.Comment)
            .FirstOrDefaultAsync(u => u.Id == uploadId && u.MediaRequestId == id);

        if (upload == null)
            return Results.NotFound("Upload not found");

        upload.AdminReviewed = model.AdminReviewed;
        upload.AdminNote = model.AdminNote?.Trim();

        var uploaderUserId = upload.Comment?.UserId;
        if (uploaderUserId != null)
        {
            var action = model.AdminReviewed ? RequestAction.ContributionValidated : RequestAction.ContributionRevoked;
            activityService.LogWithoutSave(id, userId, action,
                JsonSerializer.Serialize(new { uploadId, upload.FileName }),
                targetUserId: uploaderUserId,
                ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());
        }

        await context.SaveChangesAsync();

        return Results.Ok(new { success = true });
    }

    [HttpGet("{id:int}/uploads/{uploadId:int}/download")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> DownloadUpload(int id, int uploadId)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var upload = await context.MediaRequestUploads.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == uploadId && u.MediaRequestId == id);

        if (upload == null)
            return Results.NotFound("Upload not found");

        if (upload.FileDeleted)
            return Results.Problem("File has been deleted", statusCode: 410);

        var cdnUrl = cdnService.GetCdnUrl(upload.StoragePath);
        return Results.Ok(new { url = cdnUrl });
    }

    /// <summary>Proxies the zip bytes; the public pull zone sends no CORS headers for archives, so the browser cannot read them directly.</summary>
    [HttpGet("{id:int}/uploads/{uploadId:int}/file")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> DownloadUploadFile(int id, int uploadId)
    {
        var upload = await context.MediaRequestUploads.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == uploadId && u.MediaRequestId == id);

        if (upload == null)
            return Results.NotFound("Upload not found");

        if (upload.FileDeleted)
            return Results.Problem("File has been deleted", statusCode: 410);

        var bytes = await cdnService.DownloadFile(upload.StoragePath);
        if (bytes == null)
            return Results.NotFound("File is missing from storage");

        return Results.File(bytes, "application/zip", $"request-{id}-upload-{uploadId}.zip");
    }

    [HttpPut("{id:int}/edit")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> EditRequest(int id, [FromBody] AdminEditMediaRequestRequest model)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        if (!ModelState.IsValid)
            return Results.ValidationProblem(ModelState.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value!.Errors.Select(e => e.ErrorMessage).ToArray()));

        var trimmedTitle = model.Title.Trim();
        if (trimmedTitle.Length == 0)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["title"] = ["Title must not be empty or whitespace."]
            });

        if (!string.IsNullOrWhiteSpace(model.ExternalUrl) &&
            (!Uri.TryCreate(model.ExternalUrl.Trim(), UriKind.Absolute, out var parsedUrl) ||
             (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps)))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["externalUrl"] = ["ExternalUrl must be a valid http or https URL."]
            });

        var targetValidation = ValidateKindAndTarget(model.Kind, model.TargetDeckId);
        if (targetValidation != null)
            return targetValidation;

        var isUpdate = model.Kind == MediaRequestKind.Update;
        var target = isUpdate ? await LoadTargetDeckAsync(model.TargetDeckId!.Value) : null;
        if (isUpdate && target == null)
            return TargetDeckProblem("Referenced deck does not exist.");

        var request = await context.MediaRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        var oldTitle = request.Title;
        var oldKind = request.Kind;
        var previousUrl = request.ExternalUrl;
        var externalLinkType = !string.IsNullOrWhiteSpace(model.ExternalUrl)
            ? InferLinkType(model.ExternalUrl)
            : (LinkType?)null;

        request.Title = trimmedTitle;
        request.Kind = model.Kind;
        request.MediaType = target?.MediaType ?? model.MediaType;
        request.TargetDeckId = isUpdate ? model.TargetDeckId : null;
        request.ExternalUrl = model.ExternalUrl?.Trim();
        request.ExternalLinkType = externalLinkType;
        request.Description = model.Description?.Trim();
        request.UpdatedAt = DateTime.UtcNow;

        var queueMetadataFetch = await requestMetadata.ApplyLinkChangeAsync(request, previousUrl);

        activityService.LogWithoutSave(id, userId, RequestAction.RequestEditedByAdmin,
            JsonSerializer.Serialize(new
            {
                oldTitle,
                newTitle = request.Title,
                oldKind = oldKind.ToString(),
                newKind = request.Kind.ToString(),
                request.TargetDeckId
            }),
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        await context.SaveChangesAsync();

        if (queueMetadataFetch)
            requestMetadata.QueueFetch(request.Id, request.ExternalUrl);

        logger.LogInformation("Request edited by admin: Id={Id}, AdminUserId={UserId}", id, userId);

        return Results.Ok(new { success = true });
    }

    /// <summary>Reads the link again even when it has not changed. The lookup waits its turn on the provider's queue.</summary>
    [HttpPost("{id:int}/refetch-metadata")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> RefetchMetadata(int id)
    {
        var request = await context.MediaRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        if (string.IsNullOrWhiteSpace(request.ExternalUrl))
            return Results.BadRequest("This request has no link to read.");

        if (!requestMetadata.QueueFetch(request.Id, request.ExternalUrl))
        {
            request.MetadataStatus = MediaRequestMetadataStatus.Unsupported;
            await context.SaveChangesAsync();
            return Results.BadRequest("No metadata source reads this link.");
        }

        request.MetadataStatus = MediaRequestMetadataStatus.Pending;
        await context.SaveChangesAsync();

        logger.LogInformation("Request metadata refetch queued: Id={Id}", id);
        return Results.Ok(new { metadataStatus = request.MetadataStatus });
    }

    /// <summary>Clears both duplicate flags; later lookups of the same link leave them unset.</summary>
    [HttpPost("{id:int}/dismiss-duplicate")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> DismissDuplicate(int id)
    {
        var request = await context.MediaRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
            return Results.NotFound("Request not found");

        request.PossibleDuplicateOfRequestId = null;
        request.PossibleDuplicateDeckId = null;
        request.DuplicateFlagDismissed = true;
        await context.SaveChangesAsync();

        logger.LogInformation("Request duplicate flag dismissed: Id={Id}", id);
        return Results.Ok(new { success = true });
    }

    /// <summary>Queues a lookup for every request whose link has never been read successfully, or for all linked requests.</summary>
    [HttpPost("~/api/admin/requests/backfill-metadata")]
    [Authorize("RequiresAdmin")]
    public async Task<IResult> BackfillMetadata([FromQuery] bool all = false)
    {
        var candidates = await context.MediaRequests
            .Where(r => r.ExternalUrl != null && r.ExternalUrl != "")
            .Where(r => all || r.MetadataStatus != MediaRequestMetadataStatus.Fetched)
            .Select(r => new { r.Id, r.ExternalUrl })
            .ToListAsync();

        var queuedIds = new List<int>();
        var unsupportedIds = new List<int>();
        foreach (var candidate in candidates)
        {
            if (requestMetadata.QueueFetch(candidate.Id, candidate.ExternalUrl))
                queuedIds.Add(candidate.Id);
            else
                unsupportedIds.Add(candidate.Id);
        }

        await context.MediaRequests.Where(r => queuedIds.Contains(r.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.MetadataStatus, MediaRequestMetadataStatus.Pending));
        await context.MediaRequests.Where(r => unsupportedIds.Contains(r.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.MetadataStatus, MediaRequestMetadataStatus.Unsupported));

        logger.LogInformation("Request metadata backfill queued {Queued} lookups, {Unsupported} unsupported links", queuedIds.Count,
            unsupportedIds.Count);
        return Results.Ok(new { queued = queuedIds.Count, unsupported = unsupportedIds.Count });
    }

    private IResult LinkBudgetExceeded()
    {
        Response.Headers.RetryAfter = "3600";
        RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "request-link-budget"),
                                        new KeyValuePair<string, object?>("partition", "user"));
        return Results.Problem(
            title: "Too many link changes",
            detail: "You've added or changed too many links in the last hour. Please try again later.",
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    private static IQueryable<MediaRequest> ApplyTitleSearch(IQueryable<MediaRequest> query, string search)
    {
        var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var pattern = $"%{escaped}%";
        return query.Where(r => EF.Functions.ILike(r.Title, pattern, "\\")
                                || (r.OriginalTitle != null && EF.Functions.ILike(r.OriginalTitle, pattern, "\\"))
                                || (r.RomajiTitle != null && EF.Functions.ILike(r.RomajiTitle, pattern, "\\"))
                                || (r.EnglishTitle != null && EF.Functions.ILike(r.EnglishTitle, pattern, "\\")));
    }

    /// <summary>Same rules as the media list.</summary>
    private static IQueryable<MediaRequest> ApplyGenreTagFilters(IQueryable<MediaRequest> query, GenreTagFilter filter)
    {
        foreach (var genre in filter.IncludedGenres)
            query = query.Where(r => r.Genres.Any(g => g.Genre == genre));

        var excludedGenres = filter.ExcludedGenres;
        if (excludedGenres.Count > 0)
            query = query.Where(r => !r.Genres.Any(g => excludedGenres.Contains(g.Genre)));

        foreach (var tagId in filter.IncludedTags)
            query = query.Where(r => r.Tags.Any(t => t.TagId == tagId));

        var excludedTags = filter.ExcludedTags;
        if (excludedTags.Count > 0)
            query = query.Where(r => !r.Tags.Any(t => excludedTags.Contains(t.TagId)));

        return query;
    }

    private async Task<RequestGenresAndTags> LoadGenresAndTagsAsync(List<MediaRequest> requests)
    {
        var requestIds = requests.Select(r => r.Id).ToList();
        if (requestIds.Count == 0)
            return new RequestGenresAndTags([], [], [], []);

        var duplicateRequestIds = requests.Select(r => r.PossibleDuplicateOfRequestId).OfType<int>().Distinct().ToList();
        var activeRequestTitles = duplicateRequestIds.Count == 0
            ? new Dictionary<int, string>()
            : await context.MediaRequests.AsNoTracking()
                .Where(r => duplicateRequestIds.Contains(r.Id)
                            && (r.Status == MediaRequestStatus.Open || r.Status == MediaRequestStatus.InProgress))
                .ToDictionaryAsync(r => r.Id, r => r.Title);

        var duplicateDeckIds = requests.Select(r => r.PossibleDuplicateDeckId).OfType<int>().Distinct().ToList();
        var duplicateDeckTitles = duplicateDeckIds.Count == 0
            ? new Dictionary<int, string>()
            : await context.Decks.AsNoTracking()
                .Where(d => duplicateDeckIds.Contains(d.DeckId))
                .ToDictionaryAsync(d => d.DeckId, d => d.OriginalTitle);

        var genres = await context.MediaRequestGenres.AsNoTracking()
            .Where(g => requestIds.Contains(g.MediaRequestId))
            .Select(g => new { g.MediaRequestId, g.Genre })
            .ToListAsync();

        var tags = await context.MediaRequestTags.AsNoTracking()
            .Where(t => requestIds.Contains(t.MediaRequestId))
            .Select(t => new { t.MediaRequestId, t.TagId, t.Tag.Name, t.Percentage })
            .ToListAsync();

        return new RequestGenresAndTags(
            genres.GroupBy(g => g.MediaRequestId)
                  .ToDictionary(g => g.Key, g => g.Select(x => x.Genre).OrderBy(x => x).ToList()),
            tags.GroupBy(t => t.MediaRequestId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.Percentage).ThenBy(t => t.Name)
                                                .Select(t => new TagWithPercentageDto { TagId = t.TagId, Name = t.Name, Percentage = t.Percentage })
                                                .ToList()),
            activeRequestTitles,
            duplicateDeckTitles);
    }

    private sealed record TargetDeckInfo(MediaType MediaType, string OriginalTitle);

    private Task<TargetDeckInfo?> LoadTargetDeckAsync(int deckId) =>
        context.Decks.AsNoTracking()
            .Where(d => d.DeckId == deckId)
            .Select(d => new TargetDeckInfo(d.MediaType, d.OriginalTitle))
            .FirstOrDefaultAsync();

    private static IResult TargetDeckProblem(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["targetDeckId"] = [message] });

    private static IResult? ValidateKindAndTarget(MediaRequestKind kind, int? targetDeckId)
    {
        if (kind == MediaRequestKind.Update)
            return targetDeckId is > 0 ? null : TargetDeckProblem("Select the media this request updates.");

        // Rejected rather than silently cleared so a client sending a stale target is visible.
        return targetDeckId.HasValue ? TargetDeckProblem("Only update requests can target existing media.") : null;
    }

    private static HashSet<MediaRequestStatus> GetAllowedTransitions(MediaRequestStatus current) => current switch
    {
        MediaRequestStatus.Open => [MediaRequestStatus.InProgress, MediaRequestStatus.Rejected, MediaRequestStatus.Completed],
        MediaRequestStatus.InProgress => [MediaRequestStatus.Rejected, MediaRequestStatus.Completed],
        MediaRequestStatus.Completed => [MediaRequestStatus.Open],
        MediaRequestStatus.Rejected => [MediaRequestStatus.Open],
        _ => []
    };

    // Calendar-month window in UTC: [first of this month 00:00, first of next month 00:00).
    private static (DateTime MonthStart, DateTime NextMonthStart) CurrentMonthWindow(DateTime utcNow)
    {
        var monthStart = new DateTime(utcNow.Year, utcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return (monthStart, monthStart.AddMonths(1));
    }

    private static string SanitiseFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return SanitiseFileNameRegex().Replace(name, "_");
    }

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]")]
    private static partial Regex SanitiseFileNameRegex();

    private static LinkType InferLinkType(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? ExternalUrlParser.DetectLinkType(uri) : LinkType.Web;
}
