using Jiten.Api.Services;
using Jiten.Core.Data.FSRS;

namespace Jiten.Parser.Tests.Integration.Infrastructure;

/// <summary>Passes everything unless a test opts into the real one-second window via <see cref="Enabled"/>.</summary>
public class NoOpSrsDebounceService : ISrsDebounceService
{
    private readonly SrsDebounceService _real = new();

    public bool Enabled { get; set; }

    public bool TryAcquire(string operation, string userId, CardKey? card)
        => !Enabled || _real.TryAcquire(operation, userId, card);
}
