using System.Text.Json;
using Softbreak.LicenseRadar.Cli.Services;
using Xunit;

namespace Softbreak.LicenseRadar.Tests;

public sealed class CentralizedAssetsDiscoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "radar-assets-" + Guid.NewGuid().ToString("N"));
    public CentralizedAssetsDiscoveryTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private string Project(string relative)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "<Project />");
        return path;
    }

    private string Assets(string relative, string project)
    {
        var path = Path.Combine(root, relative, "project.assets.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            targets = new Dictionary<string, object>(),
            project = new { restore = new { projectPath = project, outputPath = Path.GetDirectoryName(path) } }
        }));
        return path;
    }

    [Fact]
    public void MixedSolutionUsesCentralAndLocalAssets()
    {
        var app = Project("src/App/App.csproj");
        var test = Project("tests/Test/Test.csproj");
        var central = Assets("artifacts/obj/App", app);
        var local = Assets("tests/Test/obj", test);
        var solution = Path.Combine(root, "App.slnx");
        File.WriteAllText(solution, "<Solution><Project Path=\"src/App/App.csproj\"/><Project Path=\"tests/Test/Test.csproj\"/></Solution>");
        var locator = new ProjectDependencyLocator();
        foreach (var target in new[] { solution, root })
        {
            var result = locator.Discover(target);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(2, result.Projects.Count);
            Assert.Contains(result.Projects, p => p.ProjectPath == app && p.DependencyFilePath == central);
            Assert.Contains(result.Projects, p => p.ProjectPath == test && p.DependencyFilePath == local);
        }
        Assert.True(locator.Discover(root, recursive: true).IsSuccess);
        Assert.Equal(central, Assert.Single(locator.Discover(app).Projects).DependencyFilePath);
    }

    [Fact]
    public void CustomOutputInsideScopeMatchesFullProjectIdentity()
    {
        var first = Project("src/One/App.csproj");
        var second = Project("src/Two/App.csproj");
        var a = Assets("custom/first", first);
        var b = Assets("custom/second", second);
        var result = new ProjectDependencyLocator().Discover(root, recursive: true);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Contains(result.Projects, p => p.ProjectPath == first && p.DependencyFilePath == a);
        Assert.Contains(result.Projects, p => p.ProjectPath == second && p.DependencyFilePath == b);
    }

    [Fact]
    public void AmbiguousAssetsFailClosed()
    {
        var app = Project("App/App.csproj");
        Assets("App/obj", app);
        Assets("artifacts/obj/App", app);
        Assert.False(new ProjectDependencyLocator().Discover(root).IsSuccess);
    }

    [Fact]
    public void MismatchedLocalAssetsDoNotCountAsRestored()
    {
        var app = Project("App/App.csproj");
        Assets("App/obj", Path.Combine(root, "Other.csproj"));
        Assert.False(new ProjectDependencyLocator().Discover(app).IsSuccess);
    }

    [Fact]
    public void LockFileRetainsPrecedence()
    {
        var app = Project("App/App.csproj");
        Assets("App/obj", app);
        Assets("artifacts/obj/App", app);
        var lockPath = Path.Combine(Path.GetDirectoryName(app)!, "packages.lock.json");
        File.WriteAllText(lockPath, "{}");
        var result = new ProjectDependencyLocator().Discover(app);
        Assert.Equal(lockPath, Assert.Single(result.Projects).DependencyFilePath);
    }
}
