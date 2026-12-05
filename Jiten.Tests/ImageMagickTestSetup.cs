using System.Runtime.CompilerServices;
using Jiten.Api.Services;

namespace Jiten.Tests;

internal static class ImageMagickTestSetup
{
    /// <summary>ImageMagick takes its policy only before first use, so it is set before any test can decode an image.</summary>
    [ModuleInitializer]
    internal static void ApplyHardening() => ImageMagickHardening.Configure();
}
