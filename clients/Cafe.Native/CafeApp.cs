using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
namespace Cafe.Native;
public sealed class CafeApp : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var content = new VerticalStackLayout { Padding = 24, Spacing = 18, Children =
        {
            new Label { Text = "CAFE ERP", FontSize = 14, TextColor = Color.FromArgb("#185A46") },
            new Label { Text = "Terminal workspace", FontSize = 30, FontAttributes = FontAttributes.Bold },
            new Label { Text = "Device not enrolled · No authenticated operator", FontSize = 16 },
            new Label { Text = "Sales and offline storage are disabled. Device authority, secure session and branch custody must be qualified before transactions are enabled." },
            new Label { Text = "Local queue: unavailable (no qualified store). Kitchen delivery: not verified." }
        }};
        return new Window(new ContentPage { BackgroundColor = Color.FromArgb("#F5F3EF"), Content = new ScrollView { Content = content } }) { Title = "Cafe ERP" };
    }
}
