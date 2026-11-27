using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using Jiten.Core.Data.FSRS;

namespace Jiten.Core.Data.User;

public abstract class FsrsParameterBlock
{
    public string UserId { get; set; } = string.Empty;

    [NotMapped]
    public abstract CardType CardType { get; }

    public string ParametersJson { get; set; } = "[]";

    /// <summary>Parameters in force before the last FSRS model switch, so switching back restores them instead of defaults.</summary>
    public string? PreviousParametersJson { get; set; }

    public double? DesiredRetention { get; set; }

    public FsrsParametersSource ParametersSource { get; set; }

    public DateTime? ParametersFittedAtUtc { get; set; }

    /// <summary>Lifetime review total of this card type (UserReviewDaily) when the stored parameters were fitted; 0 means never fitted.</summary>
    public int ParametersFittedReviewCount { get; set; }

    public bool AutoOptimise { get; set; } = true;

    public DateTime? AutoOptimiseAttemptedAtUtc { get; set; }

    /// <summary>Lifetime review total of this card type at the last automatic attempt or manual change, so the nightly sweep waits for new reviews.</summary>
    public int AutoOptimiseAttemptedReviewCount { get; set; }

    public FsrsAutoOptimiseOutcome AutoOptimiseLastOutcome { get; set; }

    [NotMapped]
    private double[]? _cachedParameters;

    [NotMapped]
    public double[] Parameters
    {
        get => GetParametersOnce();
        set
        {
            ParametersJson = JsonSerializer.Serialize(value);
            _cachedParameters = value;
        }
    }

    public double[] GetParametersOnce()
    {
        if (_cachedParameters != null)
        {
            return _cachedParameters;
        }

        try
        {
            _cachedParameters = JsonSerializer.Deserialize<double[]>(ParametersJson) ?? Array.Empty<double>();
        }
        catch (JsonException)
        {
            _cachedParameters = Array.Empty<double>();
        }

        return _cachedParameters;
    }

    public static FsrsParameterBlock Create(string userId, CardType cardType) => cardType switch
    {
        CardType.Word => new UserFsrsSettings { UserId = userId },
        CardType.Kanji => new UserKanjiFsrsSettings { UserId = userId },
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };
}
