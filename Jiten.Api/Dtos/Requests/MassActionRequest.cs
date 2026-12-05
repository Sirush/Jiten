namespace Jiten.Api.Dtos.Requests;

public class CardFilter
{
    public int[]? StateFilter { get; set; }

    /// <summary>created, due or lastReview.</summary>
    public string? DateType { get; set; }
    public DateOnly? DateFrom { get; set; }
    public DateOnly? DateTo { get; set; }
}

public interface ILapseRangeFilter
{
    int? MinLapses { get; }
    int? MaxLapses { get; }
}

public class MassActionRequest : CardFilter
{
    public required string Action { get; set; }
    public int? TargetState { get; set; }
    public int? PushDays { get; set; }
    public int? StaggerBatchSize { get; set; }

    public int Offset { get; set; }
    public int Limit { get; set; } = 50;
}
