using MudBlazor;

namespace ChatClient.Api.Client.Styling;

internal static class AppTheme
{
    public static MudTheme Create() => new()
    {
        PaletteLight = CreateLightPalette(),
        PaletteDark = CreateDarkPalette(),
        Typography = new Typography
        {
            Default = new DefaultTypography { FontSize = "0.85rem", LineHeight = "1.3" },
            Body1 = new Body1Typography { FontSize = "0.875rem", LineHeight = "1.35" },
            Body2 = new Body2Typography { FontSize = "0.8125rem", LineHeight = "1.3" },
            Button = new ButtonTypography { FontSize = "0.8125rem", LineHeight = "1.3" },
            Subtitle1 = new Subtitle1Typography { FontSize = "0.9375rem", LineHeight = "1.35" },
            Subtitle2 = new Subtitle2Typography { FontSize = "0.875rem", LineHeight = "1.3" },
            H6 = new H6Typography { FontSize = "1.05rem", LineHeight = "1.3" }
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "3px",
            AppbarHeight = "52px"
        }
    };

    private static PaletteLight CreateLightPalette() => new()
    {
        Black = "#110e2d",
        AppbarText = "#424242",
        AppbarBackground = "rgba(255,255,255,0.8)",
        DrawerBackground = "#ffffff",
        GrayLight = "#e8e8e8",
        GrayLighter = "#f9f9f9",
    };

    private static PaletteDark CreateDarkPalette() => new()
    {
        Primary = "#7e6fff",
        Surface = "#1e1e2d",
        Background = "#1a1a27",
        BackgroundGray = "#151521",
        AppbarText = "#92929f",
        AppbarBackground = "rgba(26,26,39,0.8)",
        DrawerBackground = "#1a1a27",
        ActionDefault = "#74718e",
        ActionDisabled = "#9999994d",
        ActionDisabledBackground = "#605f6d4d",
        TextPrimary = "#b2b0bf",
        TextSecondary = "#92929f",
        TextDisabled = "#ffffff33",
        DrawerIcon = "#92929f",
        DrawerText = "#92929f",
        GrayLight = "#2a2833",
        GrayLighter = "#1e1e2d",
        Info = "#4a86ff",
        Success = "#3dcb6c",
        Warning = "#ffb545",
        Error = "#ff3f5f",
        LinesDefault = "#33323e",
        TableLines = "#33323e",
        Divider = "#292838",
        OverlayLight = "#1e1e2d80",
    };

}
