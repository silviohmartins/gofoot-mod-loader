using System.Reflection;
using Xunit;

namespace GoFootLoader.Tests;

internal static class TestEnvironment
{
    public static string RepoRoot { get; } =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    public static string DistDir => Path.Combine(RepoRoot, "dist");

    public static string GameDataDir { get; } =
        typeof(TestEnvironment).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "GameDataDir")?.Value ?? string.Empty;

    public static bool HasDist =>
        File.Exists(Path.Combine(DistDir, "GoFootLoader.Bootstrap.dll"))
        && File.Exists(Path.Combine(DistDir, "GoFootLoader.Core.dll"));

    public static bool HasGame =>
        !string.IsNullOrEmpty(GameDataDir) && File.Exists(Path.Combine(GameDataDir, "BrasfootRevival.dll"));
}

/// <summary>Teste que depende de dist/ compilado (dotnet build da solução). Aparece como "Ignorado" se ausente.</summary>
public sealed class RequiresDistFactAttribute : FactAttribute
{
    public RequiresDistFactAttribute()
    {
        if (!TestEnvironment.HasDist)
        {
            Skip = $"dist/ não compilado em {TestEnvironment.DistDir}.";
        }
    }
}

/// <summary>Teste que depende de dist/ e da instalação do jogo (GameDataDir de Directory.Build.props).</summary>
public sealed class RequiresGameFactAttribute : FactAttribute
{
    public RequiresGameFactAttribute()
    {
        if (!TestEnvironment.HasDist)
        {
            Skip = $"dist/ não compilado em {TestEnvironment.DistDir}.";
        }
        else if (!TestEnvironment.HasGame)
        {
            Skip = $"Jogo não encontrado em '{TestEnvironment.GameDataDir}' (defina GOFOOT_GAME_DIR).";
        }
    }
}
