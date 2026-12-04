#if ANDROID
using System.Text.Json;
using Android.Webkit;
using Cafe.Printing;
using Java.Interop;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace Cafe.Native;

/// <summary>
/// Secure Android WebView bridge wiring: configures restrictive WebView settings,
/// exposes a single-method JavascriptInterface ("__cafeAndroidPrintHost.postMessage"),
/// verifies approved HTTPS origin on the main thread before and after dispatch,
/// and detaches/removes the interface on navigation failure, foreign origin, logout, or disconnect.
/// </summary>
public sealed class AndroidWebViewBridge : IDisposable
{
    private const string HostInterfaceName = "__cafeAndroidPrintHost";

    private readonly Android.Webkit.WebView _webView;
    private readonly NativePrintBridge _bridge;
    private readonly CafeAndroidPrintHost _host;
    private bool _interfaceAdded;
    private bool _disposed;

    public AndroidWebViewBridge(
        Android.Webkit.WebView webView,
        NativePrintBridge bridge,
        WebViewHandler? mauiHandler = null)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _host = new CafeAndroidPrintHost(this);

        ConfigureSettings(_webView.Settings);
        if (mauiHandler is not null)
        {
            _webView.SetWebViewClient(new CafeAndroidWebViewClient(mauiHandler, this));
        }

        EnsureInterfaceAttached();
        _bridge.Detached += OnBridgeDetached;
    }

    public static Task<string?> GetCookieHeaderAsync(Uri approvedOrigin)
    {
        if (approvedOrigin is null)
            return Task.FromResult<string?>(null);

        var cookie = Android.Webkit.CookieManager.Instance?.GetCookie(approvedOrigin.AbsoluteUri);
        return Task.FromResult(string.IsNullOrWhiteSpace(cookie) ? null : cookie);
    }

    public void Detach()
    {
        _bridge.Detach();
        RemoveInterfaceOnMainThread();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _bridge.Detached -= OnBridgeDetached;
        RemoveInterfaceOnMainThread();
        _host.Dispose();
    }

    private static void ConfigureSettings(WebSettings settings)
    {
        settings.JavaScriptEnabled = true;
        settings.DomStorageEnabled = true;
        settings.AllowFileAccess = false;
        settings.AllowContentAccess = false;
        settings.SetSupportMultipleWindows(false);
    }

    private void OnBridgeDetached()
    {
        RemoveInterfaceOnMainThread();
    }

    private void EnsureInterfaceAttached()
    {
        if (_disposed || _interfaceAdded)
            return;
        _webView.AddJavascriptInterface(_host, HostInterfaceName);
        _interfaceAdded = true;
    }

    private void RemoveInterfaceOnMainThread()
    {
        void Remove()
        {
            if (!_interfaceAdded)
                return;
            try
            {
                _webView.RemoveJavascriptInterface(HostInterfaceName);
            }
            catch
            {
                // WebView may already be torn down on handler disconnect/destroy.
            }
            _interfaceAdded = false;
        }

        if (MainThread.IsMainThread)
            Remove();
        else
            MainThread.BeginInvokeOnMainThread(Remove);
    }

    private async Task HandleHostPostMessageAsync(string requestJson)
    {
        if (_disposed)
            return;

        Uri? approvedOrigin;
        string? callerUrl;
        try
        {
            (approvedOrigin, callerUrl) = await MainThread.InvokeOnMainThreadAsync(() =>
                (_bridge.ApprovedOrigin, _disposed ? null : _webView.Url));
        }
        catch
        {
            return;
        }

        if (approvedOrigin is null || !NativePrintBridgeGuard.IsApprovedOrigin(approvedOrigin, callerUrl))
            return;

        string responseJson;
        try
        {
            responseJson = await _bridge.HandleWebMessageAsync(callerUrl, isMainFrame: true, requestJson);
        }
        catch
        {
            return;
        }

        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_disposed)
                    return;

                var currentOrigin = _bridge.ApprovedOrigin;
                var currentUrl = _webView.Url;
                if (!_bridge.IsAttached ||
                    currentOrigin is null ||
                    currentOrigin != approvedOrigin ||
                    !NativePrintBridgeGuard.IsApprovedOrigin(currentOrigin, currentUrl))
                {
                    if (_interfaceAdded)
                    {
                        try { _webView.RemoveJavascriptInterface(HostInterfaceName); } catch { }
                        _interfaceAdded = false;
                    }
                    return;
                }

                var script = "window.__cafeNativePrintReceive && window.__cafeNativePrintReceive(" + JsonSerializer.Serialize(responseJson) + ")";
                _webView.EvaluateJavascript(script, null);
            });
        }
        catch
        {
            // Ignore if WebView was disposed while async dispatch completed.
        }
    }

    private void HandlePageStarted(string? url)
    {
        if (_disposed)
            return;

        var approved = _bridge.ApprovedOrigin;
        if (approved is not null && !NativePrintBridgeGuard.IsApprovedOrigin(approved, url))
        {
            _bridge.Detach();
            RemoveInterfaceOnMainThread();
        }
    }

    private void HandlePageFinished(Android.Webkit.WebView? view, string? url)
    {
        if (_disposed || view is null)
            return;

        var approved = _bridge.ApprovedOrigin;
        if (_bridge.IsAttached && approved is not null && NativePrintBridgeGuard.IsApprovedOrigin(approved, url))
        {
            EnsureInterfaceAttached();
            view.EvaluateJavascript("window.__cafeNativePrintHost = 'android-webview';", null);
        }
        else
        {
            _bridge.Detach();
            RemoveInterfaceOnMainThread();
        }
    }

    private void HandleNavigationFailure()
    {
        if (_disposed)
            return;
        _bridge.Detach();
        RemoveInterfaceOnMainThread();
    }

    private sealed class CafeAndroidPrintHost : Java.Lang.Object
    {
        private readonly AndroidWebViewBridge _owner;

        public CafeAndroidPrintHost(AndroidWebViewBridge owner) => _owner = owner;

        [JavascriptInterface]
        [Export("postMessage")]
        public void PostMessage(string requestJson)
        {
            _ = _owner.HandleHostPostMessageAsync(requestJson ?? string.Empty);
        }
    }

    private sealed class CafeAndroidWebViewClient : MauiWebViewClient
    {
        private readonly AndroidWebViewBridge _owner;

        public CafeAndroidWebViewClient(WebViewHandler handler, AndroidWebViewBridge owner) : base(handler) =>
            _owner = owner;

        public override bool ShouldOverrideUrlLoading(Android.Webkit.WebView? view, IWebResourceRequest? request)
        {
            var url = request?.Url?.ToString();
            var approved = _owner._bridge.ApprovedOrigin;
            if (request?.IsForMainFrame == true && approved is not null && !NativePrintBridgeGuard.IsApprovedOrigin(approved, url))
            {
                _owner.HandleNavigationFailure();
                return true;
            }
            return base.ShouldOverrideUrlLoading(view, request);
        }

        public override void OnPageStarted(Android.Webkit.WebView? view, string? url, Android.Graphics.Bitmap? favicon)
        {
            _owner.HandlePageStarted(url);
            base.OnPageStarted(view, url, favicon);
        }

        public override void OnPageFinished(Android.Webkit.WebView? view, string? url)
        {
            base.OnPageFinished(view, url);
            _owner.HandlePageFinished(view, url);
        }

        public override void OnReceivedError(Android.Webkit.WebView? view, IWebResourceRequest? request, WebResourceError? error)
        {
            if (request?.IsForMainFrame == true)
                _owner.HandleNavigationFailure();
            base.OnReceivedError(view, request, error);
        }

        public override void OnReceivedSslError(Android.Webkit.WebView? view, SslErrorHandler? handler, Android.Net.Http.SslError? error)
        {
            // Never bypass TLS certificate validation errors.
            handler?.Cancel();
            _owner.HandleNavigationFailure();
        }
    }
}
#endif
