namespace Jiten.Api.Dtos.Requests;

public class BatchDeckKanjiRequest
{
    public List<string> Characters { get; set; } = [];

    /// <summary>Pasted text; every kanji in it is added, in order of first appearance, after <see cref="Characters"/>.</summary>
    public string? Text { get; set; }
}
