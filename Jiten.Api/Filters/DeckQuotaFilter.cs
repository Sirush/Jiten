using System.Globalization;
using Jiten.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jiten.Api.Helpers;

/// <summary>
/// Caps the distinct decks one account or IP can download or page through per UTC day, so a bulk clone stalls
/// while re-downloading or paging an already counted deck stays free.
/// </summary>
public sealed class DeckQuotaFilter(IDeckAccessBudget budget) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionArguments.TryGetValue("id", out var idArgument) && idArgument is int deckId &&
            await budget.ChargeDecksAsync([deckId.ToString(CultureInfo.InvariantCulture)]) is { } refusal)
        {
            context.Result = refusal.ToActionResult(context.HttpContext);
            return;
        }

        await next();
    }
}

/// <summary>Refuses a list page once the caller has used up the day's rows; the action itself reports the rows it serves.</summary>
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
    public static ContentResult ToActionResult(this DeckAccessRefusal refusal, HttpContext http)
    {
        SetRetryAfter(refusal, http);
        return new ContentResult { StatusCode = StatusCodes.Status429TooManyRequests, ContentType = "text/plain", Content = refusal.Message };
    }

    public static IResult ToResult(this DeckAccessRefusal refusal, HttpContext http)
    {
        SetRetryAfter(refusal, http);
        return Results.Text(refusal.Message, "text/plain", statusCode: StatusCodes.Status429TooManyRequests);
    }

    private static void SetRetryAfter(DeckAccessRefusal refusal, HttpContext http) =>
        http.Response.Headers.RetryAfter = ((int)Math.Ceiling(refusal.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
