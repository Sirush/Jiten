using Jiten.Core.Data.FSRS;

namespace Jiten.Core.Data.User;

/// <summary>Kanji-card parameter block; study settings stay on <see cref="UserFsrsSettings"/>. A missing row means defaults.</summary>
public class UserKanjiFsrsSettings : FsrsParameterBlock
{
    public override CardType CardType => CardType.Kanji;
}
