using System.Xml;
using System.Xml.Linq;

namespace LaunchBoxMonitorPicker.Core.Frontend;

/// <summary>Reads platform names from a LaunchBox install, to offer them for per-platform overrides.</summary>
public static class LaunchBoxPlatforms
{
    /// <summary>Platform names from Data\Platforms.xml, or the file names in Data\Platforms as a fallback.</summary>
    public static IReadOnlyList<string> Read(LaunchBoxInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var platformsXml = Path.Combine(install.Directory, "Data", "Platforms.xml");
        try
        {
            if (File.Exists(platformsXml))
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var reader = XmlReader.Create(platformsXml, settings);
                foreach (var name in XDocument.Load(reader).Descendants("Platform").Elements("Name"))
                {
                    if (!string.IsNullOrWhiteSpace(name.Value))
                    {
                        names.Add(name.Value.Trim());
                    }
                }
            }

            var platformsDir = Path.Combine(install.Directory, "Data", "Platforms");
            if (Directory.Exists(platformsDir))
            {
                foreach (var file in Directory.EnumerateFiles(platformsDir, "*.xml"))
                {
                    names.Add(Path.GetFileNameWithoutExtension(file));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            // Best effort: the user can still type a platform name.
        }

        return names.ToList();
    }
}
