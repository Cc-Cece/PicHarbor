using System.Text.RegularExpressions;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Ui;

/// <summary>
/// Static regression gate ensuring every <c>{StaticResource X}</c> referenced in
/// <c>src/PicHarbor.Gui/**/*.xaml</c> resolves to a defined <c>x:Key</c> in the GUI
/// resource dictionaries (preventing runtime <c>XamlParseException</c> crashes on startup).
/// </summary>
public sealed partial class XamlStaticResourceTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string FindGuiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PicHarbor.sln")))
        {
            dir = dir.Parent;
        }
        string root = dir?.FullName ?? throw new InvalidOperationException("Could not find repository root containing PicHarbor.sln");
        return Path.Combine(root, "src", "PicHarbor.Gui");
    }

    [GeneratedRegex(@"\{StaticResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_.\-]+)\s*\}", RegexOptions.CultureInvariant)]
    private static partial Regex StaticResourceRegex();

    [Fact]
    public void All_StaticResource_references_in_Gui_xaml_have_matching_xKey_definitions()
    {
        string guiRoot = FindGuiRoot();
        Directory.Exists(guiRoot).ShouldBeTrue($"Expected GUI directory at {guiRoot}");

        List<string> xamlFiles = Directory
            .EnumerateFiles(guiRoot, "*.xaml", SearchOption.AllDirectories)
            .Where(path =>
            {
                string rel = Path.GetRelativePath(guiRoot, path);
                return !rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        xamlFiles.Count.ShouldBeGreaterThan(0);

        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<(string RelativeFile, string Key)>();

        foreach (string file in xamlFiles)
        {
            string rel = Path.GetRelativePath(guiRoot, file).Replace('\\', '/');
            XDocument doc = XDocument.Load(file);

            foreach (XElement element in doc.Descendants())
            {
                if (element.Attribute(XamlNs + "Key")?.Value is { Length: > 0 } key)
                {
                    definedKeys.Add(key);
                }

                foreach (XAttribute attr in element.Attributes())
                {
                    foreach (Match match in StaticResourceRegex().Matches(attr.Value))
                    {
                        references.Add((rel, match.Groups["key"].Value));
                    }
                }
            }
        }

        references.Count.ShouldBeGreaterThan(0);

        List<string> missing = references
            .Where(r => !definedKeys.Contains(r.Key))
            .Select(r => $"{r.RelativeFile} -> {{StaticResource {r.Key}}}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        missing.ShouldBeEmpty(
            "Found unresolved {StaticResource} references in PicHarbor.Gui XAML:\n" + string.Join("\n", missing));
    }
}
