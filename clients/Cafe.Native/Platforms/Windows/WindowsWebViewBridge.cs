#if WINDOWS
using System.Text.Json;
using Cafe.Printing;
using Microsoft.Maui.ApplicationModel;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Cafe.Native;

/// <summary>
/// Secure Windows WebView2 bridge wiring: enables WebMessage only for the approved HTTPS origin,
/// blocks unapproved main-frame, popup, and subframe navigations, cancels TLS certificate errors,
/// verifies main-frame source on WebMessageReceived, supplies secure WebView2 cookies to
/// HttpNativeAuthorityVerifier, and cleans up without prematurely detaching session state on Dispose.
/// </summary>
public sealed class WindowsWebViewBridge : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly WebView2 _webView2;
    private readonly NativePrintBridge _bridge;
    private readonly Func<Uri?>? _targetOriginProvider;
    private readonly HashSet<CoreWebView2Frame> _activeSubframes = new();
    private CoreWebView2? _coreWebView2;
    private Task? _initializeTask;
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

    public Task InitializeAsync()
    {
        if (_disposed)
            return Task.CompletedTask;
        if (_initializeTask is { IsFaulted: false, IsCanceled: false })
            return _initializeTask;
        return _initializeTask = InitializeWithResetAsync();
    }

    private async Task InitializeWithResetAsync()
    {
        try
        {
            await InitializeCoreAsync();
        }
        catch
        {
            _initializeTask = null;
            throw;
        }
    }

    private async Task InitializeCoreAsync()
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
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.IsScriptEnabled = true;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif

        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.WebMessageReceived += OnWebMessageReceived;
        core.ServerCertificateErrorDetected += OnServerCertificateErrorDetected;
        core.NewWindowRequested += OnNewWindowRequested;
        core.FrameCreated += OnFrameCreated;

        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "if (window === window.top && window.location.protocol === 'https:') { window.__cafeNativePrintHost = 'windows-webview2'; }");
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

            var pairs = cookies
                .Where(c => c.IsSecure &&
                            !string.IsNullOrEmpty(c.Name) &&
                            !ContainsControlChars(c.Name) &&
                            !ContainsControlChars(c.Value))
                .Select(c => $"{c.Name}={c.Value}")
                .ToArray();

            return pairs.Length == 0 ? null : string.Join("; ", pairs);
        });
    }

    private static bool ContainsControlChars(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\0' || ch < 0x20 || ch == 0x7F)
                return true;
        }
        return false;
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
            core.ServerCertificateErrorDetected -= OnServerCertificateErrorDetected;
            core.NewWindowRequested -= OnNewWindowRequested;
            core.FrameCreated -= OnFrameCreated;
        }

        foreach (var frame in _activeSubframes)
        {
            frame.NavigationStarting -= OnSubframeNavigationStarting;
            frame.Destroyed -= OnSubframeDestroyed;
        }
        _activeSubframes.Clear();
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

    private void OnServerCertificateErrorDetected(CoreWebView2 sender, CoreWebView2ServerCertificateErrorDetectedEventArgs args)
    {
        args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        _bridge.Detach();
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
    }

    private void OnFrameCreated(CoreWebView2 sender, CoreWebView2FrameCreatedEventArgs args)
    {
        if (_disposed || args.Frame is null)
            return;

        _activeSubframes.Add(args.Frame);
        args.Frame.NavigationStarting += OnSubframeNavigationStarting;
        args.Frame.Destroyed += OnSubframeDestroyed;
    }

    private void OnSubframeNavigationStarting(CoreWebView2Frame sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!NativePrintBridgeGuard.IsApprovedOrigin(ExpectedOrigin, args.Uri))
        {
            args.Cancel = true;
        }
    }

    private void OnSubframeDestroyed(CoreWebView2Frame sender, object args)
    {
        sender.NavigationStarting -= OnSubframeNavigationStarting;
        sender.Destroyed -= OnSubframeDestroyed;
        _activeSubframes.Remove(sender);
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_disposed)
            return;

        var expected = ExpectedOrigin;
        if (!args.IsSuccess || expected is null || !NativePrintBridgeGuard.IsApprovedOrigin(expected, sender.Source))
        {
            _bridge.Detach();
        }
    }

    private async void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            if (_disposed)
                return;

            var expectedOrigin = ExpectedOrigin;
            var sourceUrl = args.Source;
            var topLevelUrl = sender.Source;

            var isMainFrame = Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri) &&
                              Uri.TryCreate(topLevelUrl, UriKind.Absolute, out var topUri) &&
                              Uri.Compare(sourceUri, topUri, UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

            if (expectedOrigin is null ||
                !NativePrintBridgeGuard.IsApprovedOrigin(expectedOrigin, sourceUrl) ||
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
            catch (Exception ex)
            {
                responseJson = JsonSerializer.Serialize(new
                {
                    ok = false,
                    requestId = Guid.NewGuid().ToString("D"),
                    code = "BRIDGE_ERROR",
                    outcome = "Failed",
                    status = "Failed",
                    message = ex.Message,
                    safeToRetry = false,
                    requiresPhysicalVerification = false
                }, Json);
            }

            try
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (_disposed || _coreWebView2 is null)
                        return;

                    var currentExpected = ExpectedOrigin;
                    if (currentExpected is null ||
                        currentExpected != expectedOrigin ||
                        !NativePrintBridgeGuard.IsApprovedOrigin(currentExpected, _coreWebView2.Source))
                    {
                        return;
                    }

                    _coreWebView2.PostWebMessageAsString(responseJson);
                });
            }
            catch
            {
                // Ignore only if WebView2 closed while async dispatch was running.
            }
        }
        catch
        {
            /* fail closed; never crash WinUI process */
        }
    }
}
#endif
