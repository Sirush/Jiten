using System.ComponentModel.DataAnnotations;

namespace Jiten.Api.Dtos.Requests;

public class RegisterRequest
{
    [Required, MinLength(2), MaxLength(30)]
    public required string Username { get; set; }

    [Required, EmailAddress, MaxLength(100)]
    public required string Email { get; set; }

    [Required, MinLength(8), MaxLength(100)]
    public required string Password { get; set; }

    public required string RecaptchaResponse { get; set; }
    public bool TosAccepted { get; set; }
    public bool AgeConfirmed { get; set; }
    public bool ReceiveNewsletter { get; set; }
    public SignupSourceDto? SignupSource { get; set; }
}