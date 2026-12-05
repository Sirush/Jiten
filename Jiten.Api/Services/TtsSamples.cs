namespace Jiten.Api.Services;

/// <summary>Sample text is fixed; it is never taken from the request.</summary>
public static class TtsSamples
{
    public static readonly IReadOnlyList<(int WordId, int ReadingIndex)> Words =
    [
        (1467640, 0),
        (1593710, 0),
        (1540170, 0),
        (1586820, 3),
        (1250690, 0),
    ];

    /// <summary>Each entry is one request and one clip; the client plays them back to back.</summary>
    public static readonly IReadOnlyList<string> Sentences =
    [
        "事典へようこそ！今日は新しい言葉を五つ覚えました。やった、全部正解だ！でも、明日には忘れているかもしれない…",
    ];
}
