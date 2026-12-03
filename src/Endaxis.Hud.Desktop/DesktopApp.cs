using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Endaxis.Hud.Desktop;

public sealed class DesktopApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        var fluent = new FluentTheme();
        Styles.Add(fluent);
        var theme = new Uri("avares://Endaxis.Hud.Desktop/Theme/HudTheme.axaml");
        Styles.Add(new StyleInclude(theme)
        {
            Source = theme,
        });
        fluent.Palettes[ThemeVariant.Dark] = new ColorPaletteResources
        {
            Accent = HudTheme.Get<Color>("HudAccentColor"),
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new HudWindow(TimeProvider.System, HudDesktopPreferencesStore.CreateDefault());
            if (desktop.Args is { Length: > 0 } args)
                window.LoadPath(args[0]);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
