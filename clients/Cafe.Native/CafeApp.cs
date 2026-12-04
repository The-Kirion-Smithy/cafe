using Cafe.Printing;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;
namespace Cafe.Native;

public sealed class CafeApp : Application
{
    private const string OriginPreference = "cafe.approved-origin";
    private readonly NativePrintBridge _printBridge = new(CreatePlatformTransport());

    private static IThermalPrinterTransport? CreatePlatformTransport()
    {
#if ANDROID
        var ctx = Android.App.Application.Context;
        return ctx is null ? null : new BluetoothClassicPrinterTransport(ctx);
#elif WINDOWS
        return new WindowsRawPrinterTransport();
#else
        return null;
#endif
    }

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
        NativePrintBridgeGuard.IsApprovedOrigin(approved, target);

    /// <summary>
    /// Restricted entry point for platform WebView handlers invoking the native thermal printer bridge.
    /// Every request is validated against the approved HTTPS origin, bound branch/terminal identity,
    /// paired/configured printer binding, and strict action allowlist before touching Bluetooth SPP or
    /// Windows RAW queues.
    /// Platform WebView JS handler hookup (Android AddJavascriptInterface / WinUI WebMessageReceived)
    /// is intentionally deferred until a MAUI Android/Windows build host compiles and verifies Cafe.Native
    /// so no untested WebView script channel is exposed.
    /// </summary>
    internal Task<string> DispatchPrintBridgeAsync(Uri? approved, string? callerUrl, Guid branchId, string terminalId, string requestJson, CancellationToken ct = default) =>
        _printBridge.HandleAsync(approved, callerUrl, branchId, terminalId, requestJson, ct);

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
        // No local transaction authority, arbitrary script injection, credential storage, or TLS
        // overrides. Thermal printing is strictly bounded to approved HTTPS origin via NativePrintBridgeGuard.
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Star });
        grid.Children.Add(setup);
        Grid.SetRow(web, 1);
        grid.Children.Add(web);
        return new Window(new ContentPage { BackgroundColor = Color.FromArgb("#F5F3EF"), Content = grid }) { Title = "Cafe ERP" };
    }
}
