using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;
namespace Cafe.Native;

public sealed class CafeApp : Application
{
    private const string OriginPreference = "cafe.approved-origin";
    internal static bool TryOrigin(string? raw, out Uri? origin)
    {
        origin = null;
        if (!Uri.TryCreate(raw?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        origin = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
        return true;
    }
    internal static bool SameOrigin(Uri? approved, string? target) =>
        approved is not null && Uri.TryCreate(target, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) &&
        string.Equals(approved.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        approved.Port == uri.Port;

    protected override Window CreateWindow(IActivationState? activationState)
    {
        Uri? approved = null;
        var status = new Label { Text = "No server connection verified.", FontSize = 13 };
        var entry = new Entry { Placeholder = "https://approved-server.example", Keyboard = Keyboard.Url,
            Text = Preferences.Default.Get(OriginPreference, string.Empty) };
        var connect = new Button { Text = "Open approved server", BackgroundColor = Color.FromArgb("#26221F"), TextColor = Colors.White };
        var setup = new VerticalStackLayout { Padding = 20, Spacing = 12, Children =
        {
            new Label { Text = "CAFE ERP", FontSize = 14, TextColor = Color.FromArgb("#6E5040") },
            new Label { Text = "Connect terminal", FontSize = 26, FontAttributes = FontAttributes.Bold },
            new Label { Text = "Use the exact HTTPS server address provided by your administrator. Named sign-in and terminal pairing take place in the server workspace." },
            entry, connect, status
        }};
        var web = new WebView { IsVisible = false, VerticalOptions = LayoutOptions.Fill };
        web.Navigating += (_, e) =>
        {
            if (!SameOrigin(approved, e.Url))
            {
                e.Cancel = true;
                status.Text = "Navigation outside the approved HTTPS origin was blocked.";
            }
        };
        web.Navigated += (_, e) =>
        {
            if (e.Result == WebNavigationResult.Success && SameOrigin(approved, e.Url))
            {
                Preferences.Default.Set(OriginPreference, approved!.AbsoluteUri);
                setup.IsVisible = false;
                web.IsVisible = true;
            }
            else
            {
                web.IsVisible = false;
                setup.IsVisible = true;
                connect.IsEnabled = true;
                entry.IsEnabled = true;
                status.Text = "Connection failed. Confirm the server and its trusted TLS certificate. Do not bypass certificate errors.";
            }
        };
        connect.Clicked += (_, _) =>
        {
            if (!TryOrigin(entry.Text, out var origin))
            {
                status.Text = "Enter an HTTPS origin only, without credentials, path, query or fragment.";
                return;
            }
            approved = origin;
            entry.IsEnabled = false;
            connect.IsEnabled = false;
            status.Text = "Opening server workspace; operational authority is not yet established.";
            web.Source = new UrlWebViewSource { Url = approved!.AbsoluteUri };
        };
        // No local transaction authority, script injection, credential storage, TLS
        // overrides or native printing bridge. Server-issued cookies remain in WebView.
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Star });
        grid.Children.Add(setup);
        Grid.SetRow(web, 1);
        grid.Children.Add(web);
        return new Window(new ContentPage { BackgroundColor = Color.FromArgb("#F5F3EF"), Content = grid }) { Title = "Cafe ERP" };
    }
}
