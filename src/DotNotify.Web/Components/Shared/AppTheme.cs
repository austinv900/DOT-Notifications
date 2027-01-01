using MudBlazor;

namespace DotNotify.Web.Components.Shared;

/// <summary>Matches the colours in app.css.</summary>
public static class AppTheme
{
    static readonly string[] Font = ["system-ui", "-apple-system", "Segoe UI", "Roboto", "Helvetica Neue", "sans-serif"];

    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight { Primary = "#0B6B4F", Surface = "#FFFFFF", Background = "#F4F6F5", TextPrimary = "#17211D", TextSecondary = "#55635D", LinesInputs = "#8C9A94" },
        PaletteDark = new PaletteDark { Primary = "#4CC79B", PrimaryContrastText = "#06281D", Surface = "#1A2320", Background = "#111816", TextPrimary = "#E7EEEA", TextSecondary = "#9DADA6", LinesInputs = "#64746D" },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "8px" },
        Typography = new Typography { Default = new DefaultTypography { FontFamily = Font }, Button = new ButtonTypography { FontFamily = Font, TextTransform = "none", FontWeight = "600" } },
    };
}
