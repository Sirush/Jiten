using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Google.Apis.Auth;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly UserManager<User> _userManager;
    private readonly SignInManager<User> _signInManager;
    private readonly RoleManager<IdentityRole> _roleManager;
    private readonly TokenService _tokenService;
    private const string AgeConfirmationRequired = "Confirm that you are at least 15, or have permission from a parent or guardian.";

    private readonly IEmailSender _emailSender;
    private readonly UserDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly UrlEncoder _urlEncoder;
    private readonly IMemoryCache _memoryCache;
    private readonly ApiKeyService _apiKeyService;
    private readonly ILogger<AuthController> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IUserActivityTracker _activityTracker;
    private readonly Microsoft.Extensions.Options.IOptions<Services.Legal.LegalDocumentsOptions> _legalOptions;

    private static readonly TimeSpan EmailRequestCooldown = TimeSpan.FromMinutes(15);

    public AuthController(
        UserManager<User> userManager,
        SignInManager<User> signInManager,
        RoleManager<IdentityRole> roleManager,
        TokenService tokenService,
        IEmailSender emailSender,
        UserDbContext context,
        IConfiguration configuration,
        UrlEncoder urlEncoder,
        IMemoryCache memoryCache,
        ApiKeyService apiKeyService,
        ILogger<AuthController> logger,
        IHttpClientFactory httpClientFactory,
        IUserActivityTracker activityTracker,
        Microsoft.Extensions.Options.IOptions<Services.Legal.LegalDocumentsOptions> legalOptions)
    {
        _legalOptions = legalOptions;
        _userManager = userManager;
        _signInManager = signInManager;
        _roleManager = roleManager;
        _tokenService = tokenService;
        _emailSender = emailSender;
        _context = context;
        _configuration = configuration;
        _urlEncoder = urlEncoder;
        _memoryCache = memoryCache;
        _apiKeyService = apiKeyService;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _activityTracker = activityTracker;
    }

    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest model)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        if (!await ValidateRecaptcha(model.RecaptchaResponse))
            return BadRequest(new { message = "Recaptcha verification failed." });

        if (!model.TosAccepted)
            return BadRequest(new { message = "You must accept the terms of service to register." });

        if (!model.AgeConfirmed)
            return BadRequest(new { message = AgeConfirmationRequired });

        var userName = model.Username.Trim();
        var email = model.Email.Trim();

        var usernameError = UsernameValidator.Validate(userName);
        if (usernameError != null)
            return BadRequest(new { message = usernameError });

        var userExists = await _userManager.FindByNameAsync(userName);
        if (userExists != null) return Conflict(new { message = "Username already exists." });

        var emailExists = await _userManager.FindByEmailAsync(email);
        if (emailExists != null) return Conflict(new { message = "Email already registered." });

        var user = new User
                   {
                       UserName = userName, Email = email, SecurityStamp = Guid.NewGuid().ToString(), TosAcceptedAt = DateTime.UtcNow,
                       ReceivesNewsletter = model.ReceiveNewsletter, SignupSourceJson = SignupSourceSanitizer.ToJson(model.SignupSource)
                   };

        var result = await _userManager.CreateAsync(user, model.Password);
        if (!result.Succeeded)
        {
            var errors = result.Errors.Select(e => e.Description).ToArray();
            _logger.LogWarning("User registration failed: Username={Username}, Errors={Errors}", userName, string.Join(" ", errors));
            return BadRequest(new { message = "User creation failed. " + string.Join(" ", errors), errors });
        }

        await _userManager.AddToRoleAsync(user, nameof(UserRole.User));
        await RecordRegistrationTosAcceptanceAsync(user);

        var code = await _userManager.GenerateEmailConfirmationTokenAsync(user);
        code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));

        var url = "https://jiten.moe";
        var callbackUrl = $"{url}/confirm-email?userId={user.Id}&code={code}";

        await _emailSender.SendEmailAsync(email, "Jiten - Confirm your email",
                                          $"Please confirm your account by <a href='{HtmlEncoder.Default.Encode(callbackUrl)}'>clicking here</a>." +
                                          $"<br/>Do not share this link with anyone.<br/>If you did not request an account creation, please ignore this email.");

        _logger.LogInformation("User registered successfully: UserId={UserId}, Username={Username}", user.Id, userName);
        return Ok(new { message = "Registration successful. Please check your email to confirm your account." });
    }

    [HttpGet("confirm-email")]
    public async Task<IActionResult> ConfirmEmail([FromQuery] string userId, [FromQuery] string code)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(code))
            return BadRequest("User ID and code are required.");

        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
            return NotFound("User not found.");

        try
        {
            code = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return BadRequest("Invalid token format.");
        }

        var result = await _userManager.ConfirmEmailAsync(user, code);
        if (result.Succeeded)
        {
            _logger.LogInformation("Email confirmed: UserId={UserId}", userId);
            return Ok(new { message = "Email confirmed successfully. You can now log in." });
        }

        _logger.LogWarning("Email confirmation failed: UserId={UserId}", userId);
        return BadRequest(new { message = "Email confirmation failed.", errors = result.Errors.Select(e => e.Description) });
    }

    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] LoginRequest model)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var user = await _userManager.FindByNameAsync(model.UsernameOrEmail)
                   ?? await _userManager.FindByEmailAsync(model.UsernameOrEmail);

        if (user == null)
            return Unauthorized(new { message = "Invalid credentials." });

        var result = await _signInManager.PasswordSignInAsync(user, model.Password, isPersistent: false, lockoutOnFailure: true);

        if (result.IsLockedOut)
        {
            _logger.LogWarning("Login attempt for locked account: UserId={UserId}", user.Id);
            return Unauthorized(new { message = "Account locked due to too many failed login attempts. Please try again later." });
        }

        if (result.IsNotAllowed)
        {
            if (!await _userManager.IsEmailConfirmedAsync(user))
            {
                _logger.LogWarning("Login attempt with unconfirmed email: UserId={UserId}", user.Id);
                return Unauthorized(new { message = "Email not confirmed. Please check your email or resend confirmation." });
            }

            _logger.LogWarning("Login not allowed: UserId={UserId}", user.Id);
            return Unauthorized(new { message = "Login not allowed for an unknown reason." });
        }

        if (!result.Succeeded)
        {
            _logger.LogWarning("Failed login attempt: UserId={UserId}", user.Id);
            return Unauthorized(new { message = "Invalid credentials." });
        }

        var tokens = await _tokenService.GenerateTokens(user);
        await _context.SaveChangesAsync(); // Save refresh token
        await _activityTracker.BumpAsync(user.Id);
        _logger.LogInformation("User logged in: UserId={UserId}, Username={Username}", user.Id, user.UserName);
        return Ok(tokens);
    }

    // A refresh token is rotated (marked used) the moment it is redeemed. If the 200
    // response is lost in transit — e.g. the connection drops while the API is restarting
    // during a deploy — the client still holds the old token and will retry with it.
    // Within this grace window that retry is treated as benign and issues a fresh pair
    // instead of logging the user out. Reuse outside the window is treated as invalid.
    private static readonly TimeSpan RefreshReuseGraceWindow = TimeSpan.FromSeconds(60);

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshTokenRequest model)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var principal = _tokenService.GetPrincipalFromExpiredToken(model.AccessToken);

        string? principalUserId = null;
        if (principal != null)
        {
            principalUserId = principal.Claims.FirstOrDefault(c => c.Type == ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(principalUserId)) return BadRequest(new { message = "Invalid token claims." });
        }

        var oldRefreshToken = await _context.RefreshTokens
            .FirstOrDefaultAsync(rt => rt.Token == model.RefreshToken);

        // Hard failures: unknown token, presented by a different user, revoked, or expired.
        if (oldRefreshToken == null
            || (principalUserId != null && oldRefreshToken.UserId != principalUserId)
            || oldRefreshToken.IsRevoked
            || oldRefreshToken.ExpiryDate < DateTime.UtcNow)
        {
            _logger.LogInformation("Refresh rejected: Reason={Reason}, UserId={UserId}",
                                   oldRefreshToken == null ? "unknown-token"
                                   : oldRefreshToken.IsRevoked ? "revoked"
                                   : oldRefreshToken.ExpiryDate < DateTime.UtcNow ? "expired"
                                   : "user-mismatch",
                                   oldRefreshToken?.UserId ?? principalUserId);

            if (oldRefreshToken is { IsRevoked: true })
                await _context.RefreshTokens.Where(rt => rt.Token == oldRefreshToken.Token).ExecuteDeleteAsync();
            return BadRequest(new { message = "Invalid or expired refresh token." });
        }

        // Already-used token: allow it only inside the grace window (benign lost-response
        // retry). Outside the window it is a stale/replayed token — remove it and reject.
        if (oldRefreshToken.IsUsed)
        {
            var usedRecently = oldRefreshToken.UsedAt.HasValue
                               && oldRefreshToken.UsedAt.Value >= DateTime.UtcNow - RefreshReuseGraceWindow;
            if (!usedRecently)
            {
                _logger.LogInformation("Refresh rejected: Reason=reuse, UserId={UserId}, UsedAgeSeconds={UsedAge}",
                                       oldRefreshToken.UserId,
                                       oldRefreshToken.UsedAt.HasValue
                                           ? (int)(DateTime.UtcNow - oldRefreshToken.UsedAt.Value).TotalSeconds
                                           : -1);

                await _context.RefreshTokens.Where(rt => rt.Token == oldRefreshToken.Token).ExecuteDeleteAsync();
                return BadRequest(new { message = "Invalid or expired refresh token." });
            }
        }

        var user = await _userManager.FindByIdAsync(oldRefreshToken.UserId);
        if (user == null) return BadRequest(new { message = "User not found." });

        // Mark used on first redemption only; keep the original UsedAt so retries within the
        // window don't slide it forward.
        if (!oldRefreshToken.IsUsed)
        {
            var usedAt = DateTime.UtcNow;
            var marked = await _context.RefreshTokens
                                       .Where(rt => rt.Token == oldRefreshToken.Token && !rt.IsUsed && !rt.IsRevoked)
                                       .ExecuteUpdateAsync(s => s.SetProperty(rt => rt.IsUsed, true)
                                                                 .SetProperty(rt => rt.UsedAt, usedAt));
            if (marked == 0 && await _context.RefreshTokens.AnyAsync(rt => rt.Token == oldRefreshToken.Token && rt.IsRevoked))
                return BadRequest(new { message = "Invalid or expired refresh token." });
        }

        var newTokens = await _tokenService.GenerateTokens(user);

        await _context.SaveChangesAsync();
        await _activityTracker.BumpAsync(user.Id);

        return Ok(newTokens);
    }


    [HttpPost("forgot-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest model)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        if (!await ValidateRecaptcha(model.RecaptchaResponse))
            return BadRequest(new { message = "Recaptcha verification failed." });

        var user = await _userManager.FindByEmailAsync(model.Email);
        if (user == null || !await _userManager.IsEmailConfirmedAsync(user) || user.PasswordHash == null)
        {
            return Ok(new
                      {
                          message =
                              "If your email address is registered and confirmed, you will receive a password reset link. If you created your account with google auth, you will need to connect through google."
                      });
        }

        // Throttle reset emails per account. Silently skip within the cooldown so the response is
        // identical to the success path and doesn't leak whether an account exists.
        if (user.LastPasswordResetRequestedAt is { } lastReset && DateTime.UtcNow - lastReset < EmailRequestCooldown)
        {
            return Ok(new
                      {
                          message =
                              "If your email address is registered and confirmed, you will receive a password reset link. If you created your account with google auth, you will need to connect through google."
                      });
        }

        user.LastPasswordResetRequestedAt = DateTime.UtcNow;
        await _userManager.UpdateAsync(user);

        var code = await _userManager.GeneratePasswordResetTokenAsync(user);
        code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));

        var url = "https://jiten.moe";
        var callbackUrl = $"{url}/reset-password?email={_urlEncoder.Encode(user.Email!)}&code={code}";

        await _emailSender.SendEmailAsync(model.Email, "Jiten - Reset Your Password",
                                          $"Please reset your password on Jiten.moe by <a href='{HtmlEncoder.Default.Encode(callbackUrl)}'>clicking here</a>.<br/>Do not share this link with anyone.<br/>If you did not request a password reset, please ignore this email.");

        return Ok(new
                  {
                      message =
                          "If your email address is registered and confirmed, you will receive a password reset link. If you created your account with google auth, you will need to connect through google."
                  });
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest model)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var user = await _userManager.FindByEmailAsync(model.Email);
        if (user == null)
        {
            // Don't reveal that the user does not exist
            return BadRequest(new { message = "Password reset failed. Please try again or request a new link." });
        }

        string decodedToken;
        try
        {
            decodedToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(model.Token));
        }
        catch (FormatException)
        {
            return BadRequest(new { message = "Invalid token format. Password reset failed." });
        }

        var result = await _userManager.ResetPasswordAsync(user, decodedToken, model.NewPassword);
        if (result.Succeeded)
        {
            await _userManager.ResetAccessFailedCountAsync(user);
            await _userManager.SetLockoutEndDateAsync(user, null);

            var userRefreshTokens = await _context.RefreshTokens
                                                  .Where(rt => rt.UserId == user.Id && !rt.IsRevoked)
                                                  .ToListAsync();
            foreach (var rt in userRefreshTokens) rt.IsRevoked = true;
            _context.RefreshTokens.UpdateRange(userRefreshTokens);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Password reset successful: UserId={UserId}", user.Id);
            return Ok(new { message = "Password has been reset successfully." });
        }

        _logger.LogWarning("Password reset failed: UserId={UserId}", user.Id);
        return BadRequest(new { message = "Password reset failed.", errors = result.Errors.Select(e => e.Description) });
    }

    [HttpPost("revoke-token")]
    [Authorize]
    public async Task<IActionResult> RevokeToken([FromBody] RevokeTokenRequest? model = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var query = _context.RefreshTokens
                            .Where(rt => rt.UserId == userId && !rt.IsRevoked);

        if (model?.KeepCurrent == true)
        {
            var currentJti = User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti);
            if (!string.IsNullOrEmpty(currentJti))
                query = query.Where(rt => rt.JwtId != currentJti);
        }

        var userRefreshTokens = await query.ToListAsync();

        if (!userRefreshTokens.Any())
        {
            return Ok(new { message = "No active refresh tokens to revoke." });
        }

        foreach (var token in userRefreshTokens)
        {
            token.IsRevoked = true;
        }

        _context.RefreshTokens.UpdateRange(userRefreshTokens);
        await _context.SaveChangesAsync();

        return Ok(new { message = "Refresh tokens revoked." });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> GetCurrentUser()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var user = await _userManager.FindByIdAsync(userId);
        if (user == null) return NotFound("User not found.");

        var roles = await _userManager.GetRolesAsync(user);
        var avatar = await _context.UserProfiles.AsNoTracking()
                                   .Where(p => p.UserId == userId)
                                   .Select(p => new { p.AvatarKanji, p.AvatarColour, p.AvatarStyle })
                                   .FirstOrDefaultAsync();

        return Ok(new
                  {
                      user.Id, user.UserName, user.DisplayName, user.Email, user.EmailConfirmed, Roles = roles,
                      AvatarKanji = avatar?.AvatarKanji, AvatarColour = avatar?.AvatarColour,
                      AvatarStyle = UserProfile.ResolveAvatarStyle(avatar?.AvatarStyle)
                  });
    }

    [HttpPost("signin-google")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<TokenResponse>> GoogleSignIn([FromBody] GoogleLoginRequest loginRequest)
    {
        if (string.IsNullOrWhiteSpace(_configuration["Google:ClientId"]))
        {
            return NotFound(new { message = "Google Sign-In is not configured" });
        }

        if (string.IsNullOrWhiteSpace(loginRequest.IdToken))
        {
            return BadRequest(new { message = "Missing idToken" });
        }

        GoogleJsonWebSignature.Payload payload;
        try
        {
            payload = await GoogleJsonWebSignature.ValidateAsync(loginRequest.IdToken,
                                                                 new GoogleJsonWebSignature.ValidationSettings
                                                                 {
                                                                     Audience = [_configuration["Google:ClientId"]]
                                                                 });
        }
        catch (InvalidJwtException ex)
        {
            return Unauthorized(new { message = "Invalid Google ID token", detail = ex.Message });
        }

        if (!payload.EmailVerified)
        {
            return Unauthorized(new { message = "Google email not verified" });
        }

        var email = payload.Email;
        var user = await _userManager.Users.FirstOrDefaultAsync(u => u.Email == email);

        if (user != null)
        {
            // User already exists, proceed with normal login
            var tokens = await _tokenService.GenerateTokens(user);
            await _context.SaveChangesAsync(); // Save refresh token
            await _activityTracker.BumpAsync(user.Id);
            _logger.LogInformation("User logged in via Google: UserId={UserId}, Username={Username}", user.Id, user.UserName);
            return Ok(tokens);
        }

        // New user - generate temporary token for registration flow
        var tempToken = Guid.NewGuid().ToString();
        var registrationData = new GoogleRegistrationData
                               {
                                   Email = email, Name = payload.Name, Picture = payload.Picture, TempToken = tempToken
                               };

        // Store temp data in cache (you could also use a database table)
        _memoryCache.Set($"google_registration_{tempToken}", registrationData, TimeSpan.FromMinutes(15));

        _logger.LogInformation("New Google user registration started: Email={Email}", email);
        return Ok(new
                  {
                      requiresRegistration = true, tempToken = tempToken, email = email, name = payload.Name, picture = payload.Picture
                  });
    }

    [HttpPost("complete-google-registration")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<TokenResponse>> CompleteGoogleRegistration([FromBody] CompleteGoogleRegistrationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.TempToken))
        {
            return BadRequest(new { message = "Missing temporary token" });
        }

        if (!_memoryCache.TryGetValue($"google_registration_{request.TempToken}", out GoogleRegistrationData? registrationData) || registrationData == null)
        {
            return BadRequest(new { message = "Invalid or expired registration token" });
        }

        if (!request.TosAccepted)
        {
            return BadRequest(new { message = "Terms of service must be accepted" });
        }

        if (!request.AgeConfirmed)
            return BadRequest(new { message = AgeConfirmationRequired });

        var username = request.Username.Trim();

        var usernameError = UsernameValidator.Validate(username);
        if (usernameError != null)
        {
            return BadRequest(new { message = usernameError });
        }

        var userExists = await _userManager.FindByNameAsync(username);
        if (userExists != null) return Conflict(new { message = "Username already exists." });

        var emailExists = await _userManager.Users.AnyAsync(u => u.Email == registrationData!.Email);
        if (emailExists)
        {
            return BadRequest(new { message = "Email is already registered" });
        }

        // Create the user
        var user = new User
                   {
                       UserName = username, Email = registrationData!.Email, EmailConfirmed = true, TosAcceptedAt = DateTime.UtcNow,
                       ReceivesNewsletter = request.ReceiveNewsletter, SignupSourceJson = SignupSourceSanitizer.ToJson(request.SignupSource)
                   };

        var createResult = await _userManager.CreateAsync(user);
        if (!createResult.Succeeded)
        {
            return BadRequest(new { message = "Failed to create user", errors = createResult.Errors.Select(e => e.Description).ToArray() });
        }

        await _userManager.AddToRoleAsync(user, nameof(UserRole.User));
        await RecordRegistrationTosAcceptanceAsync(user);

        // Clear the cache
        _memoryCache.Remove($"google_registration_{request.TempToken}");

        var tokens = await _tokenService.GenerateTokens(user);
        await _context.SaveChangesAsync(); // Save refresh token
        await _activityTracker.BumpAsync(user.Id);
        _logger.LogInformation("User registered via Google: UserId={UserId}, Username={Username}", user.Id, user.UserName);
        return Ok(tokens);
    }

    /// <summary>Version-stamped acceptance evidence; a failure must not undo an already-created account.</summary>
    private async Task RecordRegistrationTosAcceptanceAsync(User user)
    {
        try
        {
            _context.UserLegalDocumentStates.Add(new UserLegalDocumentState
            {
                UserId = user.Id,
                Document = LegalDocument.Cgu,
                Version = _legalOptions.Value.CguVersion,
                NoticeShownAt = user.TosAcceptedAt,
                AcceptedAt = user.TosAcceptedAt,
                Source = LegalAcceptanceSource.Registration
            });
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // Clear the failed entity so a later save in the same request (e.g. refresh token) isn't poisoned.
            _context.ChangeTracker.Clear();
            _logger.LogError(ex, "Failed to record registration ToS acceptance for user {UserId}", user.Id);
        }
    }

    private async Task<bool> ValidateRecaptcha(string recaptchaToken)
    {
        var recaptchaSecret = _configuration["Google:RecapatchaSecret"];
        if (string.IsNullOrWhiteSpace(recaptchaToken))
        {
            return false;
        }

        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        using (var http = _httpClientFactory.CreateClient())
        {
            var form = new FormUrlEncodedContent([
                new KeyValuePair<string, string>("secret", recaptchaSecret!),
                new KeyValuePair<string, string>("response", recaptchaToken),
                new KeyValuePair<string, string>("remoteip", remoteIp ?? string.Empty)
            ]);

            var verifyResponse = await http.PostAsync("https://www.google.com/recaptcha/api/siteverify", form);
            if (!verifyResponse.IsSuccessStatusCode)
            {
                return false;
            }

            var verifyJson = await verifyResponse.Content.ReadAsStringAsync();
            try
            {
                using var doc = JsonDocument.Parse(verifyJson);
                var root = doc.RootElement;
                if (!root.TryGetProperty("success", out var successProperty) || !successProperty.GetBoolean() ||
                    root.TryGetProperty("score", out var scoreProperty) &&
                    scoreProperty.ValueKind == JsonValueKind.Number &&
                    scoreProperty.GetDouble() < 0.5)
                {
                    return false;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        return true;
    }
}