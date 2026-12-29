using System.Windows;

namespace OurSky.Desktop;

public partial class LiveCaptionWindow : Window
{
    public LiveCaptionWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => PassiveOverlay.Configure(this);
    }
}
