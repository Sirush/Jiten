namespace Jiten.Core;

/// <summary>Files under Shared/resources, found next to the build output first, then from the repository root or a project folder.</summary>
public static class SharedResources
{
    public static string[] CandidatePaths(string fileName) =>
    [
        Path.Combine(AppContext.BaseDirectory, "resources", fileName),
        Path.Combine("Shared", "resources", fileName),
        Path.Combine("..", "Shared", "resources", fileName)
    ];

    public static string? Resolve(string fileName) => CandidatePaths(fileName).FirstOrDefault(File.Exists);
}
