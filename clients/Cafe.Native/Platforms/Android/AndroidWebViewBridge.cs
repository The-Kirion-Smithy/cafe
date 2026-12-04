#if ANDROID
using System.Text.Json;
using Android.Webkit;
using AndroidX.WebKit;
using Cafe.Printing;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace Cafe.Native;

/// <summary>
/// Secure Android WebView bridge wiring: configures restrictive WebView settings,
/// binds an origin-allowlisted AndroidX WebViewCompat WebMessageListener ("__cafeAndroidPrintHost"),
/// passes native sourceOrigin and isMainFrame directly to NativePrintBridge,
/// and detaches/removes the listener on navigation failure, HTTP/SSL error, foreign origin, or dispose.
/// </summary>
public sealed class AndroidWebViewBridge : IDisposable
{
    private const string HostInterfaceName = "__cafeAndroidPrintHost";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Android.Webkit.WebView _webView;
    private readonly NativePrintBridge _bridge;
    private readonly CafeWebMessageListener _listener;
    private readonly Func<Uri?>? _targetOriginProvider;
    private long _attachGeneration;
    private bool _listenerAdded;
    private string? _attachedOriginRule;
    private volatile bool _loadFailed;
    private bool _disposed;

    public AndroidWebViewBridge(
        Android.Webkit.WebView webView,
        NativePrintBridge bridge,
        WebViewHandler? mauiHandler = null,
        Func<Uri?>? targetOriginProvider = null)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _targetOriginProvider = targetOriginProvider;
        _listener = new CafeWebMessageListener(this);

        ConfigureSettings(_webView.Settings);
        if (mauiHandler is not null)
        {
            _webView.SetWebViewClient(new CafeAndroidWebViewClient(mauiHandler, this));
        }

        _bridge.Detached += OnBridgeDetached;
    }

    private Uri? ExpectedOrigin => _bridge.ApprovedOrigin ?? _targetOriginProvider?.Invoke();

    public bool LastLoadFailed => _loadFailed;

    public void PrepareOrigin(Uri approvedOrigin)
    {
        if (_disposed)
            return;
        ArgumentNullException.ThrowIfNull(approvedOrigin);
        _loadFailed = false;
        EnsureListenerAttachedOnMainThread(approvedOrigin);
    }

    public static Task<string?> GetCookieHeaderAsync(Uri approvedOrigin)
    {
        if (approvedOrigin is null)
            return Task.FromResult<string?>(null);

        var cookie = Android.Webkit.CookieManager.Instance?.GetCookie(approvedOrigin.AbsoluteUri);
        if (string.IsNullOrWhiteSpace(cookie) || ContainsControlChars(cookie))
            return Task.FromResult<string?>(null);
        return Task.FromResult<string?>(cookie);
    }

    private static bool ContainsControlChars(string value)
    {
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
        RemoveListenerOnMainThread();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _bridge.Detached -= OnBridgeDetached;

        Interlocked.Increment(ref _attachGeneration);
        if (MainThread.IsMainThread)
        {
            RemoveListenerCore();
        }
        else
        {
            try
            {
                MainThread.InvokeOnMainThreadAsync(RemoveListenerCore).GetAwaiter().GetResult();
            }
            catch
            {
                // WebView/dispatcher may already be torn down on app exit.
            }
        }

        _listener.Dispose();
    }

    private static void ConfigureSettings(WebSettings settings)
    {
        settings.JavaScriptEnabled = true;
        settings.DomStorageEnabled = true;
        settings.AllowFileAccess = false;
        settings.AllowContentAccess = false;
        settings.MixedContentMode = MixedContentHandling.NeverAllow;
        settings.SetSupportMultipleWindows(false);
    }

    private void OnBridgeDetached()
    {
        RemoveListenerOnMainThread();
    }

    private void EnsureListenerAttachedOnMainThread(Uri approvedOrigin)
    {
        if (_disposed)
            return;

        var originAuthority = approvedOrigin.GetLeftPart(UriPartial.Authority);
        var generation = Interlocked.Increment(ref _attachGeneration);

        void AttachCore()
        {
            if (_disposed || Volatile.Read(ref _attachGeneration) != generation)
                return;
            if (!WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
                return;
            if (_listenerAdded && string.Equals(_attachedOriginRule, originAuthority, StringComparison.OrdinalIgnoreCase))
                return;

            RemoveListenerCore();
            WebViewCompat.AddWebMessageListener(_webView, HostInterfaceName, new[] { originAuthority }, _listener);
            _listenerAdded = true;
            _attachedOriginRule = originAuthority;
        }

        if (MainThread.IsMainThread)
            AttachCore();
        else
            MainThread.BeginInvokeOnMainThread(AttachCore);
    }

    private void RemoveListenerOnMainThread()
    {
        var generation = Interlocked.Increment(ref _attachGeneration);

        void RemoveGuarded()
        {
            if (Volatile.Read(ref _attachGeneration) != generation)
                return;
            RemoveListenerCore();
        }

        if (MainThread.IsMainThread)
            RemoveGuarded();
        else
            MainThread.BeginInvokeOnMainThread(RemoveGuarded);
    }

    private void RemoveListenerCore()
    {
        if (!_listenerAdded)
            return;
        try
        {
            if (WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
                WebViewCompat.RemoveWebMessageListener(_webView, HostInterfaceName);
        }
        catch
        {
            // WebView may already be torn down on handler disconnect/destroy.
        }
        _listenerAdded = false;
        _attachedOriginRule = null;
    }

    private async Task HandleWebMessageAsync(
        string? sourceOrigin,
        bool isMainFrame,
        string requestJson,
        JavaScriptReplyProxy? replyProxy)
    {
        string responseJson;
        if (_disposed)
        {
            responseJson = ErrorJson("DETACHED", "Native print bridge has been disposed.");
        }
        else
        {
            try
            {
                responseJson = await _bridge.HandleWebMessageAsync(sourceOrigin, isMainFrame, requestJson);
            }
            catch (Exception ex)
            {
                responseJson = ErrorJson("BRIDGE_ERROR", ex.Message);
            }
        }

        if (replyProxy is null)
            return;

        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_disposed)
                    return;
                replyProxy.PostMessage(responseJson);
            });
        }
        catch
        {
            // Ignore only if WebView/replyProxy was destroyed mid-reply.
        }
    }

    private static string ErrorJson(string code, string message) =>
        JsonSerializer.Serialize(new
        {
            ok = false,
            requestId = Guid.NewGuid().ToString("D"),
            code,
            outcome = "Failed",
            status = "Failed",
            message,
            safeToRetry = false,
            requiresPhysicalVerification = false
        }, Json);

    private void HandlePageStarted(string? url)
    {
        if (_disposed)
            return;

        var expected = ExpectedOrigin;
        if (expected is not null && NativePrintBridgeGuard.IsApprovedOrigin(expected, url))
        {
            _loadFailed = false;
        }
        else if (expected is not null)
        {
            _loadFailed = true;
            _bridge.Detach();
            RemoveListenerOnMainThread();
        }
    }

    private void HandlePageFinished(Android.Webkit.WebView? view, string? url)
    {
        if (_disposed || view is null)
            return;

        if (_loadFailed)
        {
            _bridge.Detach();
            RemoveListenerOnMainThread();
            return;
        }

        var expected = ExpectedOrigin;
        if (_bridge.IsAttached && expected is not null && NativePrintBridgeGuard.IsApprovedOrigin(expected, url))
        {
            EnsureListenerAttachedOnMainThread(expected);
            view.EvaluateJavascript("if (window === window.top && window.location.protocol === 'https:') { window.__cafeNativePrintHost = 'android-webview'; }", null);
        }
        else
        {
            _bridge.Detach();
            RemoveListenerOnMainThread();
        }
    }

    private void HandleNavigationFailure()
    {
        if (_disposed)
            return;
        _loadFailed = true;
        _bridge.Detach();
        RemoveListenerOnMainThread();
    }

    private sealed class CafeWebMessageListener : Java.Lang.Object, WebViewCompat.IWebMessageListener
    {
        private readonly AndroidWebViewBridge _owner;

        public CafeWebMessageListener(AndroidWebViewBridge owner) => _owner = owner;

        public void OnPostMessage(
            Android.Webkit.WebView? view,
            WebMessageCompat? message,
            Android.Net.Uri? sourceOrigin,
            bool isMainFrame,
            JavaScriptReplyProxy? replyProxy)
        {
            if (replyProxy is null)
                return;
            var requestJson = message?.Data ?? string.Empty;
            var originStr = sourceOrigin?.ToString();
            _ = _owner.HandleWebMessageAsync(originStr, isMainFrame, requestJson, replyProxy);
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
            var expected = _owner.ExpectedOrigin;
            if (expected is not null && !NativePrintBridgeGuard.IsApprovedOrigin(expected, url))
            {
                if (request?.IsForMainFrame == true)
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

        public override void OnReceivedHttpError(Android.Webkit.WebView? view, IWebResourceRequest? request, WebResourceResponse? errorResponse)
        {
            if (request?.IsForMainFrame == true && (errorResponse?.StatusCode ?? 0) >= 400)
                _owner.HandleNavigationFailure();
            base.OnReceivedHttpError(view, request, errorResponse);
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
