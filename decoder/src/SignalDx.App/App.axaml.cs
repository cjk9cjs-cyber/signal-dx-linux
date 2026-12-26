using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SignalDx.Services;

namespace SignalDx;

public partial class App : Application
{
    static readonly TimeSpan SplashMinimumDuration = TimeSpan.FromSeconds(5);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        SettingsBackupService.ApplyPendingRestore();
        var settings = new SettingsStore().Load();
        ThemeService.ApplySaved(settings.UiTheme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var splash = new SplashWindow();
            splash.Show();
            var shownAt = DateTime.UtcNow;
            var main = new MainWindow();
            desktop.MainWindow = main;
            main.Opened += async (_, _) =>
            {
                var remaining = SplashMinimumDuration - (DateTime.UtcNow - shownAt);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining);
                splash.Close();
                main.Activate();
            };
            main.Show();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
