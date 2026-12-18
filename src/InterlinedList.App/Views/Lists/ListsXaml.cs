using System.Globalization;
using InterlinedList.App.Services;
using InterlinedList.Core.Lists;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace InterlinedList.App.Views.Lists;

/// <summary>Small functions for x:Bind in the Lists pages.</summary>
public static class ListsXaml
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleIf(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleIfAny(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static bool Not(bool value) => !value;

    public static string Count(long count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";

    public static string TypeLabel(string type) => FieldTypes.Label(type);

    /// <summary>"Powered" or "AI" for built-in templates.</summary>
    public static string TemplateBadge(bool? powered, bool? builtin) => powered == true ? "Powered" : builtin == true ? "AI" : "";

    public static Visibility TemplateBadgeVisibility(bool? powered, bool? builtin) => VisibleIf(TemplateBadge(powered, builtin));

    public static string Role(string? role) => role switch
    {
        null => "Watching",
        "owner" => "Owner",
        _ => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(role),
    };

    public static string VisibilityLabel(string visibility) => visibility switch
    {
        "public" => "Public",
        "link" => "Anyone with the link",
        "org" => "Organization",
        _ => "Private",
    };

    /// <summary>A brush from "#RRGGBB" (option colours), or the default accent.</summary>
    public static Brush Color(string? hex)
    {
        if (hex is { Length: 7 } h && h[0] == '#' &&
            byte.TryParse(h.AsSpan(1, 2), NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(h.AsSpan(3, 2), NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(h.AsSpan(5, 2), NumberStyles.HexNumber, null, out var b))
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, r, g, b));
        return new SolidColorBrush(Colors.SlateGray);
    }

    public static Brush Highlight(bool highlighted) =>
        highlighted ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(48, 255, 196, 0)) : new SolidColorBrush(Colors.Transparent);

    public static double NumberOr(double? value) => value ?? double.NaN;

    public static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    /// <summary>Shows a ContentDialog through the app's dialog service (one at a time).</summary>
    public static Task<ContentDialogResult> ShowAsync(ContentDialog dialog) =>
        ((DialogService)App.Services.GetRequiredService<IDialogService>()).ShowAsync(dialog);
}

/// <summary>Picks the cell editor/display template by field type.</summary>
public sealed partial class CellTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Text { get; set; }
    public DataTemplate? LongText { get; set; }
    public DataTemplate? Number { get; set; }
    public DataTemplate? Boolean { get; set; }
    public DataTemplate? Date { get; set; }
    public DataTemplate? Select { get; set; }
    public DataTemplate? Multi { get; set; }
    public DataTemplate? Rating { get; set; }
    public DataTemplate? Link { get; set; }
    public DataTemplate? Location { get; set; }
    public DataTemplate? Media { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is CellViewModel cell ? cell.Type switch
    {
        FieldTypes.Textarea or FieldTypes.Markdown => LongText,
        FieldTypes.Number or FieldTypes.Currency or FieldTypes.Duration => cell.Type == FieldTypes.Duration ? Text : Number,
        FieldTypes.Boolean => Boolean,
        FieldTypes.Date or FieldTypes.DateTime => Date,
        FieldTypes.Select or FieldTypes.Priority => Select,
        FieldTypes.Multiselect => Multi,
        FieldTypes.Rating => Rating,
        FieldTypes.Url or FieldTypes.Email or FieldTypes.Tel => Link,
        FieldTypes.Location => Location,
        FieldTypes.Image or FieldTypes.File => Media,
        _ => Text,
    } ?? Text : Text;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>Rule builder: a condition row or a nested group.</summary>
public sealed partial class RuleItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Condition { get; set; }
    public DataTemplate? Group { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is RuleGroupItemViewModel ? Group : Condition;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
