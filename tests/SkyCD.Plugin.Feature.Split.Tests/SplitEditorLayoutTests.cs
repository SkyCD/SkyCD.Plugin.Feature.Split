using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

/// <summary>
/// Issue #1310: the split form is plugin content embedded in a host-owned window. The host sizes and closes
/// the window; the wizard lays out its settings, navigation and progress inside that window.
/// </summary>
public sealed class SplitEditorLayoutTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    [Fact]
    public void TheFormIsEmbeddableContentNotAWindow()
    {
        var root = ReadSplitEditor();

        Assert.Equal(Avalonia + "UserControl", root.Name);
        Assert.Null(root.Attribute("Width"));
        Assert.Null(root.Attribute("Height"));
    }

    [Fact]
    public void TheForm_DoesNotDeclareLiteralInsets()
    {
        var xaml = ReadSplitEditor().ToString();

        Assert.DoesNotContain("Margin=\"0,", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Margin=\"8", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Padding=\"0,", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatPicker_ShowsFormatDisplayNames()
    {
        var picker = ReadSplitEditor()
            .Descendants(Avalonia + "ComboBox")
            .Single(box => ((string?)box.Attribute("SelectedItem"))?.Contains("SelectedSplitFormat",
                StringComparison.Ordinal) == true);

        Assert.NotNull(picker.Element(Avalonia + "ComboBox.ItemTemplate"));
        Assert.Contains("DisplayName", picker.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormUsesSharedWizardPagesWithPerStepArtAndSplitAction()
    {
        var wizard = Assert.Single(ReadSplitEditor().Elements(), element => element.Name.LocalName == "WizardView");
        var pages = wizard.Elements().Where(element => !element.Name.LocalName.Contains('.')).ToArray();

        Assert.Equal(new[] { "Welcome", "Limits", "Output", "Progress", "Summary" },
            pages.Select(page => (string?)page.Attribute("Step")));
        Assert.Equal(new[] { "WizardPage", "WizardPage", "WizardPage", "WizardProgressPage", "WizardPage" },
            pages.Select(page => page.Name.LocalName));
        Assert.All(pages, page => Assert.Equal($"/Assets/Wizard/{page.Attribute("Step")?.Value}.png",
            page.Attribute("Image")?.Value));
        Assert.Contains("SplitKeys.Action", pages[2].Attribute("NextButtonText")?.Value);
    }

    [Fact]
    public void WizardShowsEntryCountWithoutSourceCatalogLabels()
    {
        var xaml = ReadSplitEditor().ToString();
        Assert.Contains("{Binding EntrySummary}", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SourceCatalog", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("{Binding SourceName}", xaml, StringComparison.Ordinal);
    }

    private static XElement ReadSplitEditor()
    {
        var root = FindRepoRoot();
        var path = new[]
            {
                Path.Combine(root, "src", "SkyCD.Plugin.Feature.Split", "Views", "SplitEditor.axaml"),
                Path.Combine(root, "Plugins", "SkyCD.Plugin.Feature.Split", "Views", "SplitEditor.axaml")
            }
            .First(File.Exists);
        return XElement.Load(path);
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "SkyCD.Plugin.Feature.Split",
                    "SkyCD.Plugin.Feature.Split.csproj")) ||
                File.Exists(Path.Combine(current.FullName, "Plugins", "SkyCD.Plugin.Feature.Split",
                    "SkyCD.Plugin.Feature.Split.csproj")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Repository root with the Split plugin sources was not found.");
    }
}
