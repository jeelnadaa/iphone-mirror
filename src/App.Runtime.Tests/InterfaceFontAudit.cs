using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace IPhoneMirror.App.Runtime.Tests;

internal static partial class Program
{
    // Intentional exceptions: code/log views and icon glyph fonts.
    private static readonly string[] NonInterfaceFontMarkers =
        ["Cascadia", "Consolas", "Icons", "MDL2", "Symbol", "Emoji", "FluentSystemIcons"];

    /// <summary>
    /// Every visible text element in <paramref name="root"/> must render with
    /// the Satoshi interface font (falling back per glyph for CJK), except
    /// monospace log views and icon glyph fonts.
    /// </summary>
    private static IReadOnlyList<string> FindNonInterfaceFonts(DependencyObject root)
    {
        var offenders = new List<string>();
        void Visit(DependencyObject node)
        {
            if (node is UIElement { IsVisible: false }) return;
            var (text, family) = node switch
            {
                TextBlock block => (block.Text, block.FontFamily),
                AccessText access => (access.Text, access.FontFamily),
                TextBox box => (box.Text, box.FontFamily),
                _ => (null, null),
            };
            if (!string.IsNullOrWhiteSpace(text) && family is not null)
            {
                var source = family.Source ?? string.Empty;
                if (!source.Contains("Satoshi", StringComparison.OrdinalIgnoreCase) &&
                    !NonInterfaceFontMarkers.Any(marker =>
                        source.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                {
                    var sample = text.Length > 24 ? text[..24] + "…" : text;
                    offenders.Add($"{node.GetType().Name} \"{sample}\" uses \"{source}\"");
                }
            }
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var index = 0; index < count; ++index)
                Visit(VisualTreeHelper.GetChild(node, index));
        }
        Visit(root);
        return offenders;
    }
}
