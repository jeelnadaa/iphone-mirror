using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace IPhoneMirror.UI.Services;

/// <summary>
/// Gives every interactive control a tooltip without requiring each XAML file
/// to declare one. A control's explicit <see cref="FrameworkElement.ToolTip"/>
/// always wins. Otherwise the tooltip is bound to, in order of preference,
/// <see cref="AutomationProperties.HelpTextProperty"/>,
/// <see cref="AutomationProperties.NameProperty"/> and the control's visible
/// text content. Those values already come from the localization dictionaries
/// through DynamicResource, so the tooltip follows language switches and
/// matches what screen readers announce.
/// </summary>
internal static class AutoToolTip
{
    private static bool _registered;

    internal static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(Control), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnControlLoaded), handledEventsToo: true);
    }

    internal static bool IsCandidate(Control control) => control is
        ButtonBase or ComboBox or Slider or TextBox or PasswordBox or ListBox;

    private static void OnControlLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Control control || !IsCandidate(control)) return;
        // Items inside a ComboBox/ListBox inherit the list's tooltip context;
        // explicit tooltips (local, style or template) are left untouched.
        if (control.ToolTip is not null) return;
        if (BindingOperations.IsDataBound(control, FrameworkElement.ToolTipProperty)) return;

        var binding = new MultiBinding { Converter = FirstTextConverter.Instance };
        binding.Bindings.Add(Self(AutomationProperties.HelpTextProperty));
        // Many settings already carry a localized explanation that is hidden
        // by default ("hide interface descriptions"). Surface it on hover so
        // the layout stays clean while every control still explains itself.
        if (FindDescription(control) is { } description)
            binding.Bindings.Add(new Binding(nameof(TextBlock.Text))
            {
                Source = description,
                Mode = BindingMode.OneWay,
            });
        binding.Bindings.Add(Self(AutomationProperties.NameProperty));
        if (control is ContentControl)
            binding.Bindings.Add(Self(ContentControl.ContentProperty));
        control.SetBinding(FrameworkElement.ToolTipProperty, binding);
        // Let users discover why a disabled action is unavailable.
        if (control.ReadLocalValue(ToolTipService.ShowOnDisabledProperty) ==
            DependencyProperty.UnsetValue)
            control.SetCurrentValue(ToolTipService.ShowOnDisabledProperty, true);
    }

    internal const string DescriptionVisibilityKey = "InterfaceDescriptionsVisibility";

    /// <summary>
    /// Finds the optional description that belongs to <paramref name="control"/>:
    /// the nearest sibling TextBlock (following first, then preceding) whose
    /// Visibility uses the shared description-visibility resource, without
    /// crossing another interactive control.
    /// </summary>
    private static TextBlock? FindDescription(Control control)
    {
        if (control.Parent is not Panel panel) return null;
        var children = panel.Children;
        var index = children.IndexOf(control);
        if (index < 0) return null;
        for (var i = index + 1; i < children.Count; ++i)
        {
            if (children[i] is Control other && IsCandidate(other)) break;
            if (IsDescription(children[i] as TextBlock)) return (TextBlock)children[i];
        }
        for (var i = index - 1; i >= 0; --i)
        {
            if (children[i] is Control other && IsCandidate(other)) break;
            if (IsDescription(children[i] as TextBlock)) return (TextBlock)children[i];
            // Section headers often nest the description with the title; a
            // nested panel holding its own controls belongs to those controls.
            if (children[i] is Panel nested)
            {
                if (nested.Children.OfType<Control>().Any(IsCandidate)) break;
                if (nested.Children.OfType<TextBlock>().FirstOrDefault(IsDescription) is { } inner)
                    return inner;
            }
        }
        return null;
    }

    private static readonly System.Reflection.PropertyInfo? ResourceKeyProperty =
        typeof(FrameworkElement).Assembly
            .GetType("System.Windows.ResourceReferenceExpression")?
            .GetProperty("ResourceKey",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);

    private static bool IsDescription(TextBlock? block)
    {
        if (block is null || ResourceKeyProperty is null) return false;
        try
        {
            var expression = block.ReadLocalValue(UIElement.VisibilityProperty);
            return expression?.GetType() == ResourceKeyProperty.DeclaringType &&
                Equals(ResourceKeyProperty.GetValue(expression), DescriptionVisibilityKey);
        }
        catch (Exception)
        {
            // Internal WPF shape changed: fall back to name/content tooltips.
            return false;
        }
    }

    private static Binding Self(DependencyProperty property) => new()
    {
        Path = new PropertyPath(property),
        RelativeSource = RelativeSource.Self,
        Mode = BindingMode.OneWay,
    };

    /// <summary>Extracts readable text, stripping access-key underscores.</summary>
    internal static string? TextOf(object? value) => value switch
    {
        string text => Clean(text),
        AccessText access => Clean(access.Text),
        TextBlock block => Clean(block.Text),
        Panel panel => panel.Children.OfType<object>().Select(TextOf)
            .FirstOrDefault(text => text is not null),
        Decorator decorator => TextOf(decorator.Child),
        ContentControl content => TextOf(content.Content),
        _ => null,
    };

    internal static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        // "_Save" → "Save", "__" → "_" (WPF access-key escaping).
        var cleaned = text.Replace("__", "\u0001", StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace('\u0001', '_')
            .Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private sealed class FirstTextConverter : IMultiValueConverter
    {
        internal static readonly FirstTextConverter Instance = new();

        public object? Convert(object[] values, Type targetType, object parameter,
            CultureInfo culture)
        {
            foreach (var value in values)
            {
                if (value == DependencyProperty.UnsetValue) continue;
                if (TextOf(value) is { } text) return text;
            }
            // Null hides the tooltip rather than showing an empty bubble.
            return null;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter,
            CultureInfo culture) => throw new NotSupportedException();
    }
}
