using System.Security.Cryptography;

namespace LaunchBoxMonitorPicker.Win32;

/// <summary>
/// The window hook runs from a private copy, never from the app's install folder. Windows keeps the
/// hook DLL loaded in programs where it acted (the game's console window in Windows Terminal, for
/// example), and a loaded DLL cannot be overwritten, so running it from the install folder made app
/// updates fail. Each build of the hook gets its own folder, named by a hash of its files.
/// </summary>
public static class HookFileCache
{
    public static readonly IReadOnlyList<string> Files =
    [
        Path.Combine("x86", "lbmp_hook.dll"),
        Path.Combine("x86", "lbmp_hookhost.exe"),
        Path.Combine("x64", "lbmp_hook.dll"),
        Path.Combine("x64", "lbmp_hookhost.exe"),
    ];

    /// <summary>
    /// Makes sure a copy of the hook files in <paramref name="sourceDirectory"/> exists under
    /// <paramref name="cacheRoot"/> and returns its folder. Older copies that are no longer loaded
    /// anywhere are deleted; copies still in use are left for a later run.
    /// </summary>
    public static string Prepare(string sourceDirectory, string cacheRoot)
    {
        var hashes = Files.Select(f => HashFile(Path.Combine(sourceDirectory, f))).ToList();
        var name = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|", hashes))))[..16].ToLowerInvariant();
        Directory.CreateDirectory(cacheRoot);

        var target = Path.Combine(cacheRoot, name);
        if (!Matches(target, hashes))
        {
            // A folder with this name but other contents (changed by something else): use a fresh one.
            if (Directory.Exists(target))
            {
                target = Path.Combine(cacheRoot, $"{name}-{Guid.NewGuid():N}");
            }

            var staging = Path.Combine(cacheRoot, $".staging-{Guid.NewGuid():N}");
            foreach (var file in Files)
            {
                var destination = Path.Combine(staging, file);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(sourceDirectory, file), destination);
            }

            Directory.Move(staging, target);
            if (!Matches(target, hashes))
            {
                throw new IOException($"The copy of the window hook in {target} does not match the installed files");
            }
        }

        RemoveOtherCopies(cacheRoot, target);
        return target;
    }

    private static bool Matches(string directory, IReadOnlyList<string> hashes)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        for (var i = 0; i < Files.Count; i++)
        {
            var path = Path.Combine(directory, Files[i]);
            if (!File.Exists(path) || HashFile(path) != hashes[i])
            {
                return false;
            }
        }

        return true;
    }

    private static void RemoveOtherCopies(string cacheRoot, string keep)
    {
        foreach (var directory in Directory.GetDirectories(cacheRoot))
        {
            if (string.Equals(Path.GetFullPath(directory), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still loaded in some program; removed on a later run.
            }
        }
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
