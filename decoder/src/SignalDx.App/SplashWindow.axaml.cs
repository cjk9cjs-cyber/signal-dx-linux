using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace SignalDx;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = "v3.4.3-linux";
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "SignalDx.png");
            if (File.Exists(path))
                LogoImage.Source = new Bitmap(path);
        }
        catch
        {
            // Splash still shows without the logo.
        }
    }
}
