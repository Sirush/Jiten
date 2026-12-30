using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Api.Telemetry;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Jiten.Api.Controllers;

[ApiController]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/guest-pass")]
public class GuestPassController(IDeckAccessBudget deckAccess, IConfiguration configuration, IHttpClientFactory httpClientFactory) : ControllerBase
{
    [HttpPost]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Create([FromBody] GuestPassRequest request)
    {
        if (!await RecaptchaValidator.ValidateAsync(configuration, httpClientFactory, ClientIp.Resolve(HttpContext), request.RecaptchaResponse))
            return BadRequest(new { message = "Check failed. Try again." });

        await deckAccess.GrantGuestPassAsync();
        return NoContent();
    }
}
