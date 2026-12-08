using System.Text.Json;

namespace Softbreak.LicenseRadar.Cli.Services;

/// <summary>Read-only index of restored assets. Does not evaluate MSBuild or execute project code.</summary>
internal sealed class ProjectAssetsIndex
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "node_modules", "bin", "TestResults", ".local-test"
    };

    private readonly string scope;
    private readonly Lazy<Dictionary<string, List<string>>> files;

    public ProjectAssetsIndex(string scope)
    {
        this.scope = Path.GetFullPath(scope);
        files = new Lazy<Dictionary<string, List<string>>>(Build);
    }

    // Search the nearest repository/build boundary; never walk arbitrary ancestor trees.
    public static string FindScope(string directory)
    {
        var start = new DirectoryInfo(Path.GetFullPath(directory));
        for (DirectoryInfo? current = start; current is not null; current = current.Parent)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")) ||
                File.Exists(Path.Combine(current.FullName, ".git")) ||
                File.Exists(Path.Combine(current.FullName, "Directory.Build.props")) ||
                Directory.Exists(Path.Combine(current.FullName, "artifacts")) ||
                HasSolution(current))
                return current.FullName;
        }
        return start.FullName;
    }

    private static bool HasSolution(DirectoryInfo directory)
    {
        try { return directory.EnumerateFiles().Any(f => SolutionProjectReader.IsSolution(f.FullName)); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public string? Resolve(string project)
    {
        project = Path.GetFullPath(project);
        var local = Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json");
        var candidates = new HashSet<string>(PathComparer);
        if (files.Value.TryGetValue(project, out var matches))
            candidates.UnionWith(matches);

        // Solution members may live outside the index scope; retain conventional discovery.
        if (File.Exists(local) && PathComparer.Equals(ReadProjectIdentity(local), project))
            candidates.Add(local);

        return candidates.Count == 1 ? candidates.Single() : null;
    }

    private Dictionary<string, List<string>> Build()
    {
        var result = new Dictionary<string, List<string>>(PathComparer);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(scope));
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            try
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var candidate = Path.Combine(directory.FullName, "project.assets.json");
                if (File.Exists(candidate))
                {
                    var project = ReadProjectIdentity(candidate);
                    if (project is not null)
                    {
                        if (!result.TryGetValue(project, out var matches))
                            result.Add(project, matches = new List<string>());
                        matches.Add(candidate);
                    }
                }
                foreach (var child in directory.EnumerateDirectories())
                    if (!SkippedDirectories.Contains(child.Name) &&
                        (child.Attributes & FileAttributes.ReparsePoint) == 0)
                        pending.Push(child);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }

    private static string? ReadProjectIdentity(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (!root.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("project", out var project) ||
                !project.TryGetProperty("restore", out var restore) ||
                !restore.TryGetProperty("projectPath", out var identity) ||
                identity.ValueKind != JsonValueKind.String)
                return null;
            var value = identity.GetString();
            if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)) return null;
            return Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
