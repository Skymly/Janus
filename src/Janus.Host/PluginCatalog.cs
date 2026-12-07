using System.Collections.Immutable;
using Janus.Runtime;
using ScopedPath = Janus.Runtime.WorkspacePath;

namespace Janus.Host;

internal sealed record PluginScan(ImmutableArray<PluginPackage> Packages, ImmutableArray<KnowledgeDiagnostic> Diagnostics)
{
    internal ImmutableArray<PluginPackage> Active => Packages.Where(package => package.Info.Availability == PluginAvailability.Ready).ToImmutableArray();

    internal PluginDiscovery View(IEnumerable<PluginMember> standalone)
    {
        var conflicts = Packages.GroupBy(package => package.Info.Id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => new PluginConflict("Plugin", group.Key, group.Select(package => package.Info.Location).ToImmutableArray()));
        var members = Packages.SelectMany(package => package.Info.Members).Where(member => member.Kind != PluginMemberKind.Rule)
            .Select(member => (Member: member, InPlugin: true)).Concat(standalone.Select(member => (Member: member, InPlugin: false)));
        var memberConflicts = members.GroupBy(entry => (entry.Member.Kind, entry.Member.Name))
            .Where(group => group.Count() > 1 && group.Any(entry => entry.InPlugin))
            .Select(group => new PluginConflict(group.Key.Kind.ToString(), group.Key.Name,
                group.Select(entry => entry.Member.Location).Order(StringComparer.Ordinal).ToImmutableArray()));
        return new(Packages.Select(package => package.Info).ToImmutableArray(), conflicts.Concat(memberConflicts)
            .OrderBy(conflict => conflict.Kind, StringComparer.Ordinal).ThenBy(conflict => conflict.Name, StringComparer.Ordinal).ToImmutableArray(), Diagnostics);
    }
}

internal sealed class PluginCatalog(string dataDirectory)
{
    private const string StateDirectory = "customizations/plugin-state";
    private const string StagingPrefix = ".install-";
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string DirectoryFor(KnowledgeScope scope) => scope == KnowledgeScope.Global ? "customizations/plugins" : ".janus/plugins";

    internal ImmutableArray<PluginPackage> Active(string workspace) => Scan(workspace, includeDisabled: false).Active;

    internal PluginScan Scan(string workspace, bool includeDisabled = true)
    {
        var packages = new List<PluginPackage>();
        var diagnostics = new List<KnowledgeDiagnostic>();
        ReadScope(dataDirectory, KnowledgeScope.Global);
        if (!string.IsNullOrWhiteSpace(workspace)) ReadScope(workspace, KnowledgeScope.Workspace);

        var workspaceIds = packages.Where(package => package.Info.Scope == KnowledgeScope.Workspace && package.Info.Enabled)
            .Select(package => package.Info.Id).ToHashSet(StringComparer.Ordinal);
        return new(packages.Select(package => package.Info.Scope == KnowledgeScope.Global && package.Info.Enabled && workspaceIds.Contains(package.Info.Id)
            ? package with { Info = package.Info with { Availability = PluginAvailability.Overridden } } : package).ToImmutableArray(), diagnostics.ToImmutableArray());

        void ReadScope(string root, KnowledgeScope scope)
        {
            var relative = DirectoryFor(scope);
            try
            {
                var directory = ResolveLocalPath(root, relative);
                if (File.Exists(directory)) throw new InvalidDataException("Plugin directory is inaccessible.");
                if (!Directory.Exists(directory)) return;
                var folders = InstalledFolders(directory);
                if (folders.Length > CustomizationFiles.MaxEntries)
                {
                    diagnostics.Add(new(scope, relative, "Plugin directory exceeds 128 packages and was skipped."));
                    return;
                }

                foreach (var folder in folders.Order(StringComparer.Ordinal))
                {
                    var location = relative + "/" + folder;
                    try
                    {
                        var revision = ReadDecision(root, scope, location, diagnostics);
                        if (!includeDisabled && revision is null) continue;
                        var package = Load(root, scope, folder);
                        var availability = revision is null ? PluginAvailability.Disabled
                            : revision == package.Info.Revision ? PluginAvailability.Ready : PluginAvailability.Changed;
                        packages.Add(package with { Info = package.Info with { Availability = availability } });
                    }
                    catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
                    { diagnostics.Add(new(scope, location, Message(ex, "Plugin package is unreadable or outside its scope."))); }
                }
            }
            catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
            { diagnostics.Add(new(scope, relative, "Plugin directory is inaccessible or outside its scope.")); }
        }
    }

    internal bool Install(string workspace, KnowledgeScope scope, string sourceDirectory, out string? error)
    {
        error = null;
        var root = scope == KnowledgeScope.Global ? dataDirectory : workspace;
        if (!Enum.IsDefined(scope) || string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || !Path.IsPathFullyQualified(sourceDirectory))
        {
            error = "Choose a local Plugin folder and an available installation scope.";
            return false;
        }

        var relative = DirectoryFor(scope);
        var stagingName = relative + "/" + StagingPrefix + Guid.NewGuid().ToString("N");
        string? staging = null;
        try
        {
            var files = PluginPackageFiles.Read(sourceDirectory);
            var package = PluginPackage.Parse(sourceDirectory, root, relative, scope, files);
            var parent = ResolveLocalPath(root, relative);
            Directory.CreateDirectory(parent);
            var folders = InstalledFolders(parent);
            var destination = ResolveLocalPath(root, package.Info.Location);
            if (File.Exists(destination) || folders.Contains(package.Info.Id, StringComparer.OrdinalIgnoreCase))
            {
                error = "A Plugin with this ID already exists in this scope.";
                return false;
            }
            if (folders.Length >= CustomizationFiles.MaxEntries)
            {
                error = "This scope already has 128 Plugin packages.";
                return false;
            }

            staging = ResolveLocalPath(root, stagingName);
            Directory.CreateDirectory(staging);
            foreach (var (path, file) in files)
            {
                var target = Path.Combine(staging, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(file.Contents);
                if (!OperatingSystem.IsWindows() && file.ExecuteBits != 0)
                    File.SetUnixFileMode(target, File.GetUnixFileMode(target) | file.ExecuteBits);
            }

            // A package copied over a previously removed installation starts disabled as well.
            var decision = ResolveLocalPath(dataDirectory, StateFile(package.Key));
            if (File.Exists(decision)) File.Delete(decision);
            Directory.Move(staging, destination);
            staging = null;
            return true;
        }
        catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
        {
            error = Message(ex, "Could not install the Plugin package.");
            return false;
        }
        finally
        {
            if (staging is not null)
                try
                {
                    if (string.Equals(staging, ResolveLocalPath(root, stagingName), PathComparison) && Directory.Exists(staging))
                        Directory.Delete(staging, recursive: true);
                }
                catch (Exception ex) when (CustomizationFiles.Unavailable(ex)) { }
        }
    }

    internal bool SetEnabled(string workspace, KnowledgeScope scope, string id, string revision, bool enabled,
        out PluginPackage? changed, out string? error)
    {
        changed = null;
        error = null;
        var root = scope == KnowledgeScope.Global ? dataDirectory : workspace;
        if (!Enum.IsDefined(scope) || string.IsNullOrWhiteSpace(root) || !CustomizationFiles.ValidName(id) || !PluginPackageFiles.ValidPart(id))
        {
            error = "Invalid Plugin or installation scope.";
            return false;
        }

        string? temporary = null;
        try
        {
            var package = Load(root, scope, id);
            if (package.Info.Revision != revision)
            {
                error = "Plugin package changed or is missing; reload and review it again.";
                return false;
            }

            var path = ResolveLocalPath(dataDirectory, StateFile(package.Key));
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                temporary = ResolveLocalPath(dataDirectory, StateFile(package.Key) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temporary, revision);
                File.Move(temporary, path, overwrite: true);
            }
            else if (File.Exists(path)) File.Delete(path);
            changed = package;
            return true;
        }
        catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
        {
            error = Message(ex, ex is FileNotFoundException or DirectoryNotFoundException
                ? "Plugin package changed or is missing; reload and review it again." : "Could not save the Plugin's enabled state.");
            return false;
        }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private string? ReadDecision(string root, KnowledgeScope scope, string location, List<KnowledgeDiagnostic> diagnostics)
    {
        try
        {
            var path = ResolveLocalPath(dataDirectory, StateFile(PluginPackage.StorageKey(root, location, scope)));
            if (!File.Exists(path)) return null;
            var revision = CustomizationFiles.Read(Path.GetDirectoryName(path)!, Path.GetFileName(path));
            if (revision.Length != 64 || !revision.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
            return revision;
        }
        catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
        {
            diagnostics.Add(new(scope, location, "Plugin activation is unreadable; enable the package again."));
            return null;
        }
    }

    private static PluginPackage Load(string root, KnowledgeScope scope, string folder)
    {
        if (!CustomizationFiles.ValidName(folder) || !PluginPackageFiles.ValidPart(folder))
            throw new InvalidDataException("Plugin directory name is invalid.");
        var prefix = DirectoryFor(scope);
        var path = ResolveLocalPath(root, prefix + "/" + folder);
        var package = PluginPackage.Parse(path, root, prefix, scope, PluginPackageFiles.Read(path));
        if (package.Info.Id != folder) throw new InvalidDataException("Plugin directory name must match the manifest id.");
        return package;
    }

    private static string[] InstalledFolders(string directory) => Directory.EnumerateDirectories(directory)
        .Select(Path.GetFileName).OfType<string>().Where(name => !name.StartsWith(StagingPrefix, StringComparison.Ordinal))
        .Take(CustomizationFiles.MaxEntries + 1).ToArray();

    private static string StateFile(string key) => StateDirectory + "/" + key + ".enabled";

    private static string ResolveLocalPath(string root, string relative)
    {
        var canonical = ScopedPath.CanonicalDirectory(root);
        var expected = Path.GetFullPath(Path.Combine(canonical, relative));
        var resolved = ScopedPath.Resolve(canonical, relative);
        if (!string.Equals(expected, resolved, PathComparison)) throw new InvalidOperationException("Plugin paths cannot be redirected.");
        return resolved;
    }

    private static string Message(Exception error, string fallback) => error is InvalidDataException ? error.Message : fallback;
}
