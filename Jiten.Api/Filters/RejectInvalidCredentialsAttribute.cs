using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.IdentityModel.Tokens;

namespace Jiten.Api.Helpers;

/// <summary>
/// Answers 401 on a public route when the request presents a credential that is not valid, instead of serving it as a guest.
/// An expired session token still counts as a guest, so a reader whose session ended keeps the page.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RejectInvalidCredentialsAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (http.User.Identity?.IsAuthenticated == true)
            return;
        if (!http.Request.Headers.ContainsKey("X-Api-Key") && string.IsNullOrEmpty(http.Request.Headers.Authorization))
            return;
        if (http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Failure is SecurityTokenExpiredException)
            return;

        context.Result = new ChallengeResult();
    }
}
