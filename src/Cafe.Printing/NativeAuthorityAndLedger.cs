using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cafe.Printing;

public sealed class ThermalPermissionDeniedException(string message) : Exception(message);

public sealed record NativeAuthorityResult(
    bool Allowed,
    string Code,
    string Message,
    Guid? VerifiedBranchId = null,
    string? VerifiedTerminalId = null,
    bool JobVerified = false,
    string? ServerJobStatus = null);

public interface INativeAuthorityVerifier
{
    Task<NativeAuthorityResult> VerifyAsync(Uri approvedOrigin, NativePrintBridgeRequest request, CancellationToken ct = default);
}

public sealed class HttpNativeAuthorityVerifier : INativeAuthorityVerifier
{
    private readonly Func<Uri, Task<string?>> _cookieHeaderProvider;
    private readonly HttpClient _http;

    public HttpNativeAuthorityVerifier(Func<Uri, Task<string?>> cookieHeaderProvider, HttpMessageHandler? handler = null)
    {
        _cookieHeaderProvider = cookieHeaderProvider ?? throw new ArgumentNullException(nameof(cookieHeaderProvider));
        var effectiveHandler = handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
        _http = new HttpClient(effectiveHandler, disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public async Task<NativeAuthorityResult> VerifyAsync(Uri approvedOrigin, NativePrintBridgeRequest request, CancellationToken ct = default)
    {
        if (approvedOrigin is null || !approvedOrigin.IsAbsoluteUri || approvedOrigin.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(approvedOrigin.UserInfo))
            return new(false, "ORIGIN_DENIED", "Approved HTTPS origin is required.");
        if (request is null || request.BranchId == Guid.Empty || string.IsNullOrWhiteSpace(request.TerminalId))
            return new(false, "AUTHORITY_DENIED", "Valid branchId and terminalId are required.");

        var cookieHeader = await _cookieHeaderProvider(approvedOrigin);
        if (string.IsNullOrWhiteSpace(cookieHeader))
            return new(false, "SESSION_UNVERIFIED", "Authenticated session cookie unavailable.");

        var baseUri = new Uri(approvedOrigin.GetLeftPart(UriPartial.Authority) + "/");
        var normalizedTerminal = request.TerminalId.Trim();

        try
        {
            using var sessionResp = await GetAsync(new Uri(baseUri, "api/v1/auth/session"), cookieHeader, ct);
            if (!sessionResp.IsSuccessStatusCode)
                return new(false, "SESSION_UNVERIFIED", "Authenticated session could not be verified.");

            using var deviceResp = await GetAsync(new Uri(baseUri, $"api/v1/platform/branches/{request.BranchId:D}/devices/current"), cookieHeader, ct);
            if (deviceResp.StatusCode == HttpStatusCode.Unauthorized)
                return new(false, "SESSION_UNVERIFIED", "Session is no longer authenticated.");

            if (deviceResp.IsSuccessStatusCode)
            {
                var body = await deviceResp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var boundTerminal = ReadStringProperty(doc.RootElement, "terminalId");
                if (string.IsNullOrWhiteSpace(boundTerminal) || !TerminalsMatch(boundTerminal, normalizedTerminal))
                    return new(false, "TERMINAL_MISMATCH", "Paired terminal identity does not match the bridge request terminal.");
            }
            else if (deviceResp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                using var permResp = await GetAsync(new Uri(baseUri, $"api/v1/platform/branches/{request.BranchId:D}/permissions"), cookieHeader, ct);
                if (permResp.StatusCode == HttpStatusCode.Unauthorized)
                    return new(false, "SESSION_UNVERIFIED", "Session is no longer authenticated.");
                if (!permResp.IsSuccessStatusCode)
                    return new(false, "AUTHORITY_DENIED", "Branch permissions could not be verified.");

                var permBody = await permResp.Content.ReadAsStringAsync(ct);
                using var permDoc = JsonDocument.Parse(permBody);
                if (!HasSupervisorPrintAuthority(permDoc.RootElement))
                    return new(false, "AUTHORITY_DENIED", "Terminal custody or supervisor sales print permission is required.");
            }
            else
            {
                return new(false, "AUTHORITY_DENIED", "Terminal device custody could not be verified.");
            }

            if (string.Equals(request.Action, "print-job", StringComparison.Ordinal) && request.JobId is Guid jobId)
            {
                var primaryProfile = string.Equals(request.ApiProfile?.Trim(), "business", StringComparison.OrdinalIgnoreCase)
                    ? "business"
                    : "qualification";

                var queryPath = $"branches/{request.BranchId:D}/erp/thermal-print-jobs?terminalId={Uri.EscapeDataString(normalizedTerminal)}&limit=50&offset=0";
                var jobsResp = await GetAsync(new Uri(baseUri, $"api/v1/{primaryProfile}/{queryPath}"), cookieHeader, ct);
                if (jobsResp.StatusCode == HttpStatusCode.NotFound && string.IsNullOrWhiteSpace(request.ApiProfile))
                {
                    jobsResp.Dispose();
                    var fallbackProfile = primaryProfile == "qualification" ? "business" : "qualification";
                    jobsResp = await GetAsync(new Uri(baseUri, $"api/v1/{fallbackProfile}/{queryPath}"), cookieHeader, ct);
                }

                using (jobsResp)
                {
                    if (jobsResp.StatusCode == HttpStatusCode.Unauthorized)
                        return new(false, "SESSION_UNVERIFIED", "Session is no longer authenticated.");
                    if (!jobsResp.IsSuccessStatusCode)
                        return new(false, "JOB_UNVERIFIED", "Server thermal print job status could not be verified.");

                    var jobsBody = await jobsResp.Content.ReadAsStringAsync(ct);
                    using var jobsDoc = JsonDocument.Parse(jobsBody);
                    if (jobsDoc.RootElement.ValueKind != JsonValueKind.Array)
                        return new(false, "JOB_UNVERIFIED", "Unexpected server thermal print job response.");

                    JsonElement? matchedRow = null;
                    foreach (var row in jobsDoc.RootElement.EnumerateArray())
                    {
                        var rowJobId = ReadStringProperty(row, "jobId");
                        if (Guid.TryParse(rowJobId, out var parsedJobId) && parsedJobId == jobId)
                        {
                            matchedRow = row;
                            break;
                        }
                    }

                    if (matchedRow is null)
                        return new(false, "JOB_UNVERIFIED", "Thermal print job was not found for this branch and terminal.");

                    var status = ReadStringProperty(matchedRow.Value, "status")?.Trim();
                    if (string.Equals(status, "Delivered", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase))
                    {
                        return new(false, "DUPLICATE_JOB", $"Server print job is already {status}; blind reprint is blocked.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                    }

                    if (string.Equals(status, "Uncertain", StringComparison.OrdinalIgnoreCase))
                    {
                        return new(false, "JOB_UNCERTAIN", "Server print job is marked Uncertain; verify physical paper before resolving or reprinting.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                    }

                    return new(true, "OK", "Authority and print job verified.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }
            }

            return new(true, "OK", "Authority verified.", request.BranchId, normalizedTerminal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            return new(false, "AUTHORITY_DENIED", "Server authority response could not be parsed.");
        }
        catch (HttpRequestException ex)
        {
            return new(false, "SESSION_UNVERIFIED", $"Unable to verify server authority: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return new(false, "SESSION_UNVERIFIED", "Timed out verifying server authority.");
        }
    }

    private Task<HttpResponseMessage> GetAsync(Uri uri, string cookieHeader, CancellationToken ct)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, uri);
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        msg.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        return _http.SendAsync(msg, ct);
    }

    private static bool TerminalsMatch(string serverTerminal, string requestTerminal)
    {
        if (Guid.TryParse(serverTerminal, out var g1) && Guid.TryParse(requestTerminal, out var g2))
            return g1 == g2;
        return string.Equals(serverTerminal.Trim(), requestTerminal.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasSupervisorPrintAuthority(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return false;

        var salesEnabledAndAvailable = false;
        if (TryGetPropertyIgnoreCase(root, "features", out var featuresEl) && featuresEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in featuresEl.EnumerateArray())
            {
                var name = ReadStringProperty(f, "feature");
                if (string.Equals(name, "sales", StringComparison.OrdinalIgnoreCase) &&
                    ReadBoolProperty(f, "enabled") &&
                    ReadBoolProperty(f, "available"))
                {
                    salesEnabledAndAvailable = true;
                    break;
                }
            }
        }

        if (!salesEnabledAndAvailable)
            return false;

        if (TryGetPropertyIgnoreCase(root, "permissions", out var permsEl) && permsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in permsEl.EnumerateArray())
            {
                var feature = ReadStringProperty(p, "feature");
                var action = ReadStringProperty(p, "action");
                if (string.Equals(feature, "sales", StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(action, "register.manage", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(action, "approve-close", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
                return true;
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? ReadStringProperty(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el))
            return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => el.ToString(),
            _ => null
        };
    }

    private static bool ReadBoolProperty(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var el) && el.ValueKind == JsonValueKind.True;
}

public enum LocalPrintJobState
{
    InFlight,
    Delivered,
    Uncertain,
    Failed
}

public sealed record LocalPrintJobRecord(
    Guid BranchId,
    string TerminalId,
    Guid JobId,
    LocalPrintJobState State,
    int Attempts,
    DateTimeOffset UpdatedAtUtc,
    string? LastError);

public sealed class ThermalPrintJobLedger
{
    private const string RestartRecoveryError = "App restarted while print transmission was in progress; verify physical paper before retrying.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly string? _storagePath;
    private readonly Dictionary<(Guid BranchId, string TerminalKey, Guid JobId), LocalPrintJobRecord> _records = new();

    public ThermalPrintJobLedger(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath) ? null : storagePath;
        LoadAndRecover();
    }

    public bool TryBeginJob(Guid branchId, string terminalId, Guid jobId, out string? blockCode, out string? blockMessage)
    {
        var normalizedTerminal = (terminalId ?? string.Empty).Trim();
        var key = MakeKey(branchId, normalizedTerminal, jobId);

        lock (_gate)
        {
            if (_records.TryGetValue(key, out var existing))
            {
                if (existing.State == LocalPrintJobState.Delivered)
                {
                    blockCode = "DUPLICATE_JOB";
                    blockMessage = "Print job was already delivered on this device; request an audited reprint with a new jobId.";
                    return false;
                }

                if (existing.State is LocalPrintJobState.Uncertain or LocalPrintJobState.InFlight)
                {
                    blockCode = "JOB_UNCERTAIN";
                    blockMessage = existing.LastError ?? "Print job outcome is uncertain; verify physical paper before retrying or resolving.";
                    return false;
                }
            }

            var attempts = (existing?.Attempts ?? 0) + 1;
            _records[key] = new LocalPrintJobRecord(
                branchId,
                normalizedTerminal,
                jobId,
                LocalPrintJobState.InFlight,
                attempts,
                DateTimeOffset.UtcNow,
                null);
            SaveLocked();
            blockCode = null;
            blockMessage = null;
            return true;
        }
    }

    public void CompleteJob(Guid branchId, string terminalId, Guid jobId, ThermalPrintOutcomeStatus outcome, string? error)
    {
        var normalizedTerminal = (terminalId ?? string.Empty).Trim();
        var key = MakeKey(branchId, normalizedTerminal, jobId);

        lock (_gate)
        {
            var attempts = _records.TryGetValue(key, out var existing) ? existing.Attempts : 1;
            var nextState = outcome switch
            {
                ThermalPrintOutcomeStatus.Delivered => LocalPrintJobState.Delivered,
                ThermalPrintOutcomeStatus.Uncertain => LocalPrintJobState.Uncertain,
                _ => LocalPrintJobState.Failed
            };
            _records[key] = new LocalPrintJobRecord(
                branchId,
                normalizedTerminal,
                jobId,
                nextState,
                attempts,
                DateTimeOffset.UtcNow,
                outcome == ThermalPrintOutcomeStatus.Delivered ? null : error);
            SaveLocked();
        }
    }

    public IReadOnlyList<Guid> GetPendingUncertainJobIds(Guid branchId, string terminalId)
    {
        var terminalKey = NormalizeKey(terminalId);
        lock (_gate)
        {
            return _records
                .Where(kv => kv.Key.BranchId == branchId &&
                             string.Equals(kv.Key.TerminalKey, terminalKey, StringComparison.Ordinal) &&
                             kv.Value.State is LocalPrintJobState.Uncertain or LocalPrintJobState.InFlight)
                .Select(kv => kv.Key.JobId)
                .ToArray();
        }
    }

    private void LoadAndRecover()
    {
        if (_storagePath is null || !File.Exists(_storagePath))
            return;

        lock (_gate)
        {
            var raw = File.ReadAllText(_storagePath);
            if (string.IsNullOrWhiteSpace(raw))
                return;

            var items = JsonSerializer.Deserialize<List<LocalPrintJobRecord>>(raw, Json);
            if (items is null || items.Count == 0)
                return;

            var recoveredAny = false;
            var now = DateTimeOffset.UtcNow;
            foreach (var item in items)
            {
                var record = item;
                if (record.State == LocalPrintJobState.InFlight)
                {
                    record = record with
                    {
                        State = LocalPrintJobState.Uncertain,
                        UpdatedAtUtc = now,
                        LastError = RestartRecoveryError
                    };
                    recoveredAny = true;
                }

                _records[MakeKey(record.BranchId, record.TerminalId, record.JobId)] = record;
            }

            if (recoveredAny)
                SaveLocked();
        }
    }

    private void SaveLocked()
    {
        if (_storagePath is null)
            return;

        var dir = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var payload = JsonSerializer.Serialize(_records.Values.OrderBy(r => r.UpdatedAtUtc).ToArray(), Json);
        var tmp = _storagePath + ".tmp";
        File.WriteAllText(tmp, payload);
        File.Move(tmp, _storagePath, overwrite: true);
    }

    private static (Guid BranchId, string TerminalKey, Guid JobId) MakeKey(Guid branchId, string terminalId, Guid jobId) =>
        (branchId, NormalizeKey(terminalId), jobId);

    private static string NormalizeKey(string? terminalId) =>
        (terminalId ?? string.Empty).Trim().ToUpperInvariant();
}
