using System.Globalization;
using Jiten.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jiten.Api.Helpers;

public abstract class DeckIdQuotaFilter : IAsyncActionFilter
{
    protected abstract Task<DeckAccessRefusal?> ChargeAsync(int deckId);

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionArguments.TryGetValue("id", out var idArgument) && idArgument is int deckId &&
            await ChargeAsync(deckId) is { } refusal)
        {
            context.Result = refusal.ToActionResult(context.HttpContext);
            return;
        }

        await next();
    }
}

public sealed class DeckQuotaFilter(IDeckAccessBudget budget) : DeckIdQuotaFilter
{
    protected override Task<DeckAccessRefusal?> ChargeAsync(int deckId) => budget.ChargeDeckAsync(DeckAccessBudget.EntryFor(deckId), download: false);
}

public sealed class DeckDownloadQuotaFilter(IDeckAccessBudget budget) : DeckIdQuotaFilter
{
    protected override Task<DeckAccessRefusal?> ChargeAsync(int deckId) => budget.ChargeDeckAsync(DeckAccessBudget.EntryFor(deckId), download: true);
}

public sealed class KanjiListQuotaFilter(IDeckAccessBudget budget) : DeckIdQuotaFilter
{
    protected override Task<DeckAccessRefusal?> ChargeAsync(int deckId) => budget.ChargeKanjiListAsync(deckId);
}

public sealed class DeckRowBudgetFilter(IDeckAccessBudget budget) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (await budget.CheckRowsAsync() is { } refusal)
        {
            context.Result = refusal.ToActionResult(context.HttpContext);
            return;
        }

        await next();
    }
}

public static class DeckAccessRefusalExtensions
{
    private sealed record GuestCheckBody(string Message, bool GuestCheck);

    public static ActionResult ToActionResult(this DeckAccessRefusal refusal, HttpContext http)
    {
        if (refusal.NeedsGuestCheck)
            return new JsonResult(new GuestCheckBody(refusal.Message, true)) { StatusCode = StatusCodes.Status403Forbidden };

        SetRetryAfter(refusal, http);
        return new ContentResult { StatusCode = StatusCodes.Status429TooManyRequests, ContentType = "text/plain", Content = refusal.Message };
    }

    public static IResult ToResult(this DeckAccessRefusal refusal, HttpContext http)
    {
        if (refusal.NeedsGuestCheck)
            return Results.Json(new GuestCheckBody(refusal.Message, true), statusCode: StatusCodes.Status403Forbidden);

        SetRetryAfter(refusal, http);
        return Results.Text(refusal.Message, "text/plain", statusCode: StatusCodes.Status429TooManyRequests);
    }

    private static void SetRetryAfter(DeckAccessRefusal refusal, HttpContext http) =>
        http.Response.Headers.RetryAfter = ((int)Math.Ceiling(refusal.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
