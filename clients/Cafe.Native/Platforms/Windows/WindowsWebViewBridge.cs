#if WINDOWS
using Cafe.Printing;
using Microsoft.Maui.ApplicationModel;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Cafe.Native;

/// <summary>
/// Secure Windows WebView2 bridge wiring: enables WebMessage only for the approved HTTPS origin,
/// blocks unapproved main-frame and iframe navigations, validates main-frame source on WebMessageReceived,
/// supplies WebView2 cookies to HttpNativeAuthorityVerifier, and detaches cleanly on failure or close.
/// </summary>
public sealed class WindowsWebViewBridge : IDisposable
{
    private readonly WebView2 _webView2;
    private readonly NativePrintBridge _bridge;
    private readonly Func<Uri?>? _targetOriginProvider;
    private CoreWebView2? _coreWebView2;
    private bool _disposed;

    public WindowsWebViewBridge(
        WebView2 webView2,
        NativePrintBridge bridge,
        Func<Uri?>? targetOriginProvider = null)
    {
        _webView2 = webView2 ?? throw new ArgumentNullException(nameof(webView2));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _targetOriginProvider = targetOriginProvider;
    }

    public async Task InitializeAsync()
    {
        if (_disposed)
            return;

        await _webView2.EnsureCoreWebView2Async();
        if (_disposed)
            return;

        var core = _webView2.CoreWebView2;
        if (core is null || ReferenceEquals(_coreWebView2, core))
            return;

        _coreWebView2 = core;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.IsScriptEnabled = true;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif

        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.WebMessageReceived += OnWebMessageReceived;
    }

    public async Task<string?> GetCookieHeaderAsync(Uri approvedOrigin)
    {
        if (_disposed || approvedOrigin is null)
            return null;

        return await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (_disposed || _coreWebView2 is null)
                return null;

            var cookies = await _coreWebView2.CookieManager.GetCookiesAsync(approvedOrigin.AbsoluteUri);
            if (cookies is null || cookies.Count == 0)
                return null;

            return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
        });
    }

    public void Detach()
    {
        _bridge.Detach();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        var core = _coreWebView2;
        _coreWebView2 = null;
        if (core is not null)
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.FrameNavigationStarting -= OnFrameNavigationStarting;
            core.NavigationCompleted -= OnNavigationCompleted;
            core.WebMessageReceived -= OnWebMessageReceived;
        }

        _bridge.Detach();
    }

    private Uri? ExpectedOrigin => _bridge.ApprovedOrigin ?? _targetOriginProvider?.Invoke();

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!NativePrintBridgeGuard.IsApprovedOrigin(ExpectedOrigin, args.Uri))
        {
            args.Cancel = true;
            _bridge.Detach();
        }
    }

    private void OnFrameNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!NativePrintBridgeGuard.IsApprovedOrigin(ExpectedOrigin, args.Uri))
        {
            args.Cancel = true;
        }
    }

    private async void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_disposed)
            return;

        var expected = ExpectedOrigin;
        if (!args.IsSuccess || expected is null || !NativePrintBridgeGuard.IsApprovedOrigin(expected, sender.Source))
        {
            _bridge.Detach();
            return;
        }

        try
        {
            await sender.ExecuteScriptAsync("window.__cafeNativePrintHost = 'windows-webview2';");
        }
        catch
        {
            // Ignore script marker injection failure if WebView2 navigated away or closed.
        }
    }

    private async void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_disposed)
            return;

        var approvedOrigin = _bridge.ApprovedOrigin;
        var sourceUrl = args.Source;
        var topLevelUrl = sender.Source;

        var isMainFrame = Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri) &&
                          Uri.TryCreate(topLevelUrl, UriKind.Absolute, out var topUri) &&
                          Uri.Compare(sourceUri, topUri, UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

        if (!_bridge.IsAttached ||
            approvedOrigin is null ||
            !NativePrintBridgeGuard.IsApprovedOrigin(approvedOrigin, sourceUrl) ||
            !isMainFrame)
        {
            return;
        }

        string rawJson;
        try
        {
            rawJson = args.TryGetWebMessageAsString() ?? string.Empty;
        }
        catch (ArgumentException)
        {
            rawJson = args.WebMessageAsJson ?? string.Empty;
        }

        string responseJson;
        try
        {
            responseJson = await _bridge.HandleWebMessageAsync(sourceUrl, isMainFrame, rawJson);
        }
        catch
        {
            return;
        }

        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_disposed || _coreWebView2 is null)
                    return;

                var currentOrigin = _bridge.ApprovedOrigin;
                if (!_bridge.IsAttached ||
                    currentOrigin is null ||
                    currentOrigin != approvedOrigin ||
                    !NativePrintBridgeGuard.IsApprovedOrigin(currentOrigin, _coreWebView2.Source))
                {
                    return;
                }

                _coreWebView2.PostWebMessageAsString(responseJson);
            });
        }
        catch
        {
            // Ignore if WebView2 closed while async dispatch was running.
        }
    }
}
#endif
