using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using LaunchBoxMonitorPicker.LaunchBoxPlugin.Loader;
using Xunit.Abstractions;

namespace LaunchBoxMonitorPicker.LaunchBoxPlugin.Tests;

/// <summary>
/// The plugin runs inside LaunchBox, on whatever .NET that LaunchBox version runs on (11.x: .NET Core
/// 3.1, 12/13.1x: .NET 6, 13.2x: .NET 9, 14.x: .NET 10). These tests check the three plugin assemblies
/// against the real runtime of every LaunchBox install found on this PC: every framework type and
/// member they use must exist there. Unit tests alone cannot catch this, because they run the plugin on
/// the test runner's newer .NET. Passes trivially (and says so) where no LaunchBox is installed.
/// Set LAUNCHBOX_ROOTS (folders separated by ';') to check other installs; default: E:\eXoDOS\*.
/// </summary>
public class LaunchBoxRuntimeCompatibilityTests
{
    private readonly ITestOutputHelper _output;

    public LaunchBoxRuntimeCompatibilityTests(ITestOutputHelper output) => _output = output;

    private static readonly Assembly[] PluginAssemblies =
    [
        typeof(MonitorPickerPluginLoader).Assembly,      // LaunchBoxMonitorPicker.LaunchBoxPlugin.dll (the loader)
        typeof(MonitorPickerPlugin).Assembly,            // LaunchBoxMonitorPicker.PluginRuntime.dll
    ];

    [Fact]
    public void Plugin_uses_only_what_each_installed_LaunchBox_runtime_provides()
    {
        var installs = FindInstalls().ToList();
        if (installs.Count == 0)
        {
            _output.WriteLine("No LaunchBox installs found; runtime compatibility not checked.");
            return;
        }

        foreach (var core in installs)
        {
            var runtime = RuntimeFolder(core);
            if (runtime is null)
            {
                _output.WriteLine($"{core}: its .NET runtime is not installed on this PC; skipped.");
                continue;
            }

            var problems = Check(core, runtime);
            Assert.True(problems.Count == 0, $"{core} (runtime {runtime}):\n  " + string.Join("\n  ", problems));
            _output.WriteLine($"{core}: plugin compatible with {runtime}");
        }
    }

    private static IEnumerable<string> FindInstalls()
    {
        var roots = Environment.GetEnvironmentVariable("LAUNCHBOX_ROOTS")?.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    ?? (Directory.Exists(@"E:\eXoDOS") ? Directory.GetDirectories(@"E:\eXoDOS") : []);
        return roots.Select(r => Path.Combine(r, "Core"))
            .Where(c => File.Exists(Path.Combine(c, "Unbroken.LaunchBox.Plugins.dll")));
    }

    /// <summary>The folder with the .NET runtime this LaunchBox runs on: its own (self-contained) or the installed shared one.</summary>
    private static string? RuntimeFolder(string core)
    {
        if (File.Exists(Path.Combine(core, "System.Private.CoreLib.dll")))
        {
            return core;
        }

        var config = Directory.GetFiles(core, "*.runtimeconfig.json").FirstOrDefault();
        if (config is null)
        {
            return null;
        }

        using var json = JsonDocument.Parse(File.ReadAllText(config));
        var version = json.RootElement.GetProperty("runtimeOptions").GetProperty("framework").GetProperty("version").GetString()!;
        var majorMinor = string.Join('.', version.Split('.').Take(2)) + ".";
        var shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.NETCore.App");
        return Directory.Exists(shared)
            ? Directory.GetDirectories(shared).Where(d => Path.GetFileName(d).StartsWith(majorMinor, StringComparison.Ordinal))
                .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : new Version())
                .FirstOrDefault()
            : null;
    }

    private static List<string> Check(string core, string runtime)
    {
        var problems = new List<string>();
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(runtime, "*.dll").Concat(Directory.GetFiles(core, "*.dll")).Concat(PluginAssemblies.Select(a => a.Location)))
        {
            paths.TryAdd(Path.GetFileName(file), file);
        }

        using var context = new MetadataLoadContext(new PathAssemblyResolver(paths.Values), "System.Private.CoreLib");
        foreach (var plugin in PluginAssemblies)
        {
            var assembly = context.LoadFromAssemblyPath(plugin.Location);
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                try
                {
                    var resolved = context.LoadFromAssemblyName(reference);
                    if (resolved.GetName().Version < reference.Version)
                    {
                        problems.Add($"{plugin.GetName().Name} needs {reference.Name} {reference.Version}, runtime has {resolved.GetName().Version}");
                    }
                }
                catch (FileNotFoundException)
                {
                    problems.Add($"{plugin.GetName().Name} needs {reference.Name}, which this runtime does not have");
                }
            }

            problems.AddRange(MissingMembers(plugin.Location, context));
        }

        return problems;
    }

    /// <summary>Every framework member the assembly calls (method, constructor, field, property accessor) must exist.</summary>
    private static IEnumerable<string> MissingMembers(string path, MetadataLoadContext context)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference)
            {
                continue; // generic instantiations and module-local references
            }

            var (assemblyName, typeName) = Describe(md, (TypeReferenceHandle)member.Parent);
            if (assemblyName is null || assemblyName.StartsWith("Unbroken", StringComparison.Ordinal))
            {
                continue; // LaunchBox's own API is checked by StubCompatibilityTests
            }

            var name = md.GetString(member.Name);
            Type? type;
            try
            {
                type = context.LoadFromAssemblyName(assemblyName).GetType(typeName);
            }
            catch (FileNotFoundException)
            {
                type = null;
            }

            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            var exists = type is not null && (name == ".ctor"
                ? type.GetConstructors(all).Length > 0
                : type.GetMember(name, all).Length > 0 || ForwardedOrInherited(type, name, all));
            if (!exists)
            {
                yield return $"{Path.GetFileName(path)} uses {typeName}.{name} ({assemblyName}), which this runtime does not have";
            }
        }
    }

    private static bool ForwardedOrInherited(Type type, string name, BindingFlags flags)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.GetMember(name, flags).Length > 0)
            {
                return true;
            }
        }

        return type.GetInterfaces().Any(i => i.GetMember(name, flags).Length > 0);
    }

    private static (string? Assembly, string TypeName) Describe(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var name = md.GetString(type.Namespace) is { Length: > 0 } ns ? $"{ns}.{md.GetString(type.Name)}" : md.GetString(type.Name);
        switch (type.ResolutionScope.Kind)
        {
            case HandleKind.AssemblyReference:
                return (md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name), name);
            case HandleKind.TypeReference:
                var (assembly, outer) = Describe(md, (TypeReferenceHandle)type.ResolutionScope);
                return (assembly, $"{outer}+{md.GetString(type.Name)}");
            default:
                return (null, name);
        }
    }
}
