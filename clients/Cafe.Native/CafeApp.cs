using Cafe.Printing;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;

namespace Cafe.Native;

public sealed class CafeApp : Application
{
    private const string OriginPreference = "cafe.approved-origin";
    private readonly NativePrintBridge _printBridge;

#if ANDROID
    private AndroidWebViewBridge? _androidBridge;
#elif WINDOWS
    private WindowsWebViewBridge? _windowsBridge;
    private Task? _windowsInitTask;
#endif

    public CafeApp()
    {
        var ledgerPath = Path.Combine(FileSystem.AppDataDirectory, "cafe-print-ledger.json");
        _printBridge = new NativePrintBridge(
            CreatePlatformTransport(),
            new HttpNativeAuthorityVerifier(GetPlatformCookieHeaderAsync),
            new ThermalPrintJobLedger(ledgerPath));
    }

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

    private Task<string?> GetPlatformCookieHeaderAsync(Uri approvedOrigin)
    {
#if ANDROID
        return AndroidWebViewBridge.GetCookieHeaderAsync(approvedOrigin);
#elif WINDOWS
        return _windowsBridge is null
            ? Task.FromResult<string?>(null)
            : _windowsBridge.GetCookieHeaderAsync(approvedOrigin);
#else
        return Task.FromResult<string?>(null);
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

    internal Task<string> DispatchPrintBridgeAsync(Uri? approved, string? callerUrl, Guid branchId, string terminalId, string requestJson, CancellationToken ct = default) =>
        _printBridge.HandleAsync(approved, callerUrl, branchId, terminalId, requestJson, ct);

    private void AttachPlatformBridge(WebView web, Func<Uri?> approvedOriginProvider)
    {
        DetachPlatformBridge(detachSession: false);

#if ANDROID
        if (web.Handler?.PlatformView is Android.Webkit.WebView androidWebView)
        {
            _androidBridge = new AndroidWebViewBridge(
                androidWebView,
                _printBridge,
                web.Handler as Microsoft.Maui.Handlers.WebViewHandler,
                approvedOriginProvider);
        }
#elif WINDOWS
        if (web.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 winWebView)
        {
            var bridge = new WindowsWebViewBridge(winWebView, _printBridge, approvedOriginProvider);
            _windowsBridge = bridge;
            _windowsInitTask = bridge.InitializeAsync();
        }
#endif
    }

    private void DetachPlatformBridge(bool detachSession = true)
    {
#if ANDROID
        _androidBridge?.Dispose();
        _androidBridge = null;
#elif WINDOWS
        _windowsBridge?.Dispose();
        _windowsBridge = null;
        _windowsInitTask = null;
#endif
        if (detachSession)
            _printBridge.Detach();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        Uri? approved = null;
        var status = new Label { Text = "No server connection verified.", FontSize = 13 };
        var entry = new Entry
        {
            Placeholder = "https://approved-server.example",
            Keyboard = Keyboard.Url,
            Text = Preferences.Default.Get(OriginPreference, string.Empty)
        };
        var connect = new Button
        {
            Text = "Open approved server",
            BackgroundColor = Color.FromArgb("#26221F"),
            TextColor = Colors.White
        };
        var setup = new VerticalStackLayout
        {
            Padding = 20,
            Spacing = 12,
            Children =
            {
                new Label { Text = "CAFE ERP", FontSize = 14, TextColor = Color.FromArgb("#6E5040") },
                new Label { Text = "Connect terminal", FontSize = 26, FontAttributes = FontAttributes.Bold },
                new Label { Text = "Use the exact HTTPS server address provided by your administrator. Named sign-in and terminal pairing take place in the server workspace." },
                entry,
                connect,
                status
            }
        };

        var web = new WebView { IsVisible = false, VerticalOptions = LayoutOptions.Fill };
        web.HandlerChanging += (_, _) => DetachPlatformBridge();
        web.HandlerChanged += (_, _) => AttachPlatformBridge(web, () => approved);

        web.Navigating += (_, e) =>
        {
            _printBridge.SetNavigating(true);
            if (!SameOrigin(approved, e.Url))
            {
                e.Cancel = true;
                _printBridge.Detach();
                status.Text = "Navigation outside the approved HTTPS origin was blocked.";
            }
            if (e.Cancel)
                _printBridge.SetNavigating(false);
        };

        web.Navigated += (_, e) =>
        {
            _printBridge.SetNavigating(false);
            var navigationSucceeded = e.Result == WebNavigationResult.Success && SameOrigin(approved, e.Url);
#if ANDROID
            navigationSucceeded = navigationSucceeded && !(_androidBridge?.LastLoadFailed ?? false);
#endif
            if (navigationSucceeded)
            {
                _printBridge.Attach(approved!);
                Preferences.Default.Set(OriginPreference, approved!.AbsoluteUri);
                setup.IsVisible = false;
                web.IsVisible = true;
            }
            else
            {
                _printBridge.Detach();
                web.IsVisible = false;
                setup.IsVisible = true;
                connect.IsEnabled = true;
                entry.IsEnabled = true;
                status.Text = "Connection failed. Confirm the server and its trusted TLS certificate. Do not bypass certificate errors.";
            }
        };

        connect.Clicked += async (_, _) =>
        {
            if (!TryOrigin(entry.Text, out var origin))
            {
                status.Text = "Enter an HTTPS origin only, without credentials, path, query or fragment.";
                return;
            }
            _printBridge.Detach();
            approved = origin;
            entry.IsEnabled = false;
            connect.IsEnabled = false;
            status.Text = "Opening server workspace; operational authority is not yet established.";
#if WINDOWS
            if (_windowsBridge is not null)
            {
                try
                {
                    var initTask = _windowsInitTask is { IsFaulted: false, IsCanceled: false }
                        ? _windowsInitTask
                        : (_windowsInitTask = _windowsBridge.InitializeAsync());
                    await initTask;
                }
                catch (Exception ex)
                {
                    _windowsInitTask = null;
                    _printBridge.Detach();
                    approved = null;
                    entry.IsEnabled = true;
                    connect.IsEnabled = true;
                    status.Text = $"WebView2 security initialization failed: {ex.Message}";
                    return;
                }
            }
#elif ANDROID
            _androidBridge?.PrepareOrigin(approved!);
#endif
            web.Source = new UrlWebViewSource { Url = approved!.AbsoluteUri };
        };

        // No local transaction authority, arbitrary script injection, credential storage, or TLS
        // overrides. Thermal printing is strictly bounded to approved HTTPS origin via NativePrintBridgeGuard
        // and server-side HttpNativeAuthorityVerifier.
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Star });
        grid.Children.Add(setup);
        Grid.SetRow(web, 1);
        grid.Children.Add(web);

        var window = new Window(new ContentPage { BackgroundColor = Color.FromArgb("#F5F3EF"), Content = grid })
        {
            Title = "Cafe ERP"
        };
        window.Destroying += (_, _) => DetachPlatformBridge();
        return window;
    }
}
