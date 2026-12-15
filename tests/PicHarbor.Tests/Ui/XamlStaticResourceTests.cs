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
    private static readonly XNamespace WpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly HashSet<string> WpfInlineElements = new(StringComparer.Ordinal)
    {
        "Run",
        "Span",
        "Bold",
        "Italic",
        "Underline",
        "Hyperlink",
        "LineBreak",
        "InlineUIContainer",
        "Figure",
        "Floater",
    };

    private static readonly HashSet<string> ValidInlineParentElements = new(StringComparer.Ordinal)
    {
        "TextBlock",
        "TextBlock.Inlines",
        "Paragraph",
        "Paragraph.Inlines",
        "Span",
        "Span.Inlines",
        "Bold",
        "Bold.Inlines",
        "Italic",
        "Italic.Inlines",
        "Underline",
        "Underline.Inlines",
        "Hyperlink",
        "Hyperlink.Inlines",
        "InlineCollection",
    };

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

    private static List<string> EnumerateGuiFiles(string guiRoot, string searchPattern) =>
        Directory
            .EnumerateFiles(guiRoot, searchPattern, SearchOption.AllDirectories)
            .Where(path =>
            {
                string rel = Path.GetRelativePath(guiRoot, path);
                return !rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

    [GeneratedRegex(@"\{StaticResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_.\-]+)\s*\}", RegexOptions.CultureInvariant)]
    private static partial Regex StaticResourceRegex();

    [GeneratedRegex(@"\bVisualTreeHelper\s*\.\s*GetParent\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex DirectVisualTreeGetParentRegex();

    [Fact]
    public void All_StaticResource_references_in_Gui_xaml_have_matching_xKey_definitions()
    {
        string guiRoot = FindGuiRoot();
        Directory.Exists(guiRoot).ShouldBeTrue($"Expected GUI directory at {guiRoot}");

        List<string> xamlFiles = EnumerateGuiFiles(guiRoot, "*.xaml");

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

    [Fact]
    public void All_Inline_elements_in_Gui_xaml_have_valid_inline_container_parents()
    {
        string guiRoot = FindGuiRoot();
        Directory.Exists(guiRoot).ShouldBeTrue($"Expected GUI directory at {guiRoot}");

        List<string> xamlFiles = EnumerateGuiFiles(guiRoot, "*.xaml");
        xamlFiles.Count.ShouldBeGreaterThan(0);

        var violations = new List<string>();
        int inspectedInlineCount = 0;

        foreach (string file in xamlFiles)
        {
            string rel = Path.GetRelativePath(guiRoot, file).Replace('\\', '/');
            XDocument doc = XDocument.Load(file, LoadOptions.SetLineInfo);

            foreach (XElement element in doc.Descendants())
            {
                if (element.Name.Namespace != WpfNs || !WpfInlineElements.Contains(element.Name.LocalName))
                {
                    continue;
                }

                inspectedInlineCount++;
                XElement? parent = element.Parent;
                bool validParent = parent is not null
                    && parent.Name.Namespace == WpfNs
                    && ValidInlineParentElements.Contains(parent.Name.LocalName);

                if (!validParent)
                {
                    int line = (element as System.Xml.IXmlLineInfo)?.LineNumber ?? 0;
                    string parentName = parent?.Name.LocalName ?? "<root>";
                    violations.Add($"{rel}:{line} <{element.Name.LocalName}> has illegal parent <{parentName}>");
                }
            }
        }

        inspectedInlineCount.ShouldBeGreaterThan(0);
        violations.ShouldBeEmpty(
            "Found WPF Inline elements (Run/Span/etc.) with illegal non-inline container parents in PicHarbor.Gui XAML:\n"
            + string.Join("\n", violations));
    }

    [Fact]
    public void Gui_code_uses_VisualTreeWalk_instead_of_raw_VisualTreeHelper_GetParent()
    {
        string guiRoot = FindGuiRoot();
        Directory.Exists(guiRoot).ShouldBeTrue($"Expected GUI directory at {guiRoot}");

        List<string> csFiles = EnumerateGuiFiles(guiRoot, "*.cs");
        csFiles.Count.ShouldBeGreaterThan(0);

        var violations = new List<string>();

        foreach (string file in csFiles)
        {
            string rel = Path.GetRelativePath(guiRoot, file).Replace('\\', '/');
            if (rel.Equals("Util/VisualTreeWalk.cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (DirectVisualTreeGetParentRegex().IsMatch(lines[i]))
                {
                    violations.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        violations.ShouldBeEmpty(
            "Direct VisualTreeHelper.GetParent() throws InvalidOperationException when called on non-Visual ContentElements like Run. "
            + "Use PicHarbor.Gui.Util.VisualTreeWalk.GetParent/FindParent instead:\n"
            + string.Join("\n", violations));
    }
}
