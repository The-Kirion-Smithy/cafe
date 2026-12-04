using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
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
    string? ServerJobStatus = null,
    byte[]? AuthoritativeEscPosBytes = null,
    bool ServerResolvedRetry = false,
    DateTimeOffset? ServerUpdatedAtUtc = null,
    string? VerifiedBranchName = null);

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

    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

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
        string? verifiedBranchName = null;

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
                verifiedBranchName = ReadStringProperty(doc.RootElement, "branchName");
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
                if (!HasSupervisorPrintAuthority(permDoc.RootElement, request.Action))
                    return new(false, "AUTHORITY_DENIED", "Terminal custody or supervisor sales print permission is required.");
                verifiedBranchName = ReadStringProperty(permDoc.RootElement, "branchName");
            }
            else
            {
                return new(false, "AUTHORITY_DENIED", "Terminal device custody could not be verified.");
            }

            if (string.Equals(request.Action, "test-print", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(verifiedBranchName))
            {
                verifiedBranchName = await TryResolveBranchNameAsync(baseUri, request.BranchId, cookieHeader, ct);
            }

            if (string.Equals(request.Action, "print-job", StringComparison.Ordinal))
            {
                var profilesToProbe = ResolveProfiles(request.ApiProfile);
                if (profilesToProbe is null)
                    return new(false, "AUTHORITY_DENIED", "Thermal print jobs are disabled under this API profile.");

                if (!Guid.TryParse(normalizedTerminal, out _))
                    return new(false, "TERMINAL_MISMATCH", "Valid terminal GUID is required for thermal print jobs.");

                if (request.JobId is not Guid jobId || jobId == Guid.Empty)
                    return new(false, "JOB_UNVERIFIED", "Valid thermal print job ID is required.");

                var matchedRowResult = await FetchJobRowAsync(baseUri, request.BranchId, normalizedTerminal, jobId, profilesToProbe, cookieHeader, ct);
                if (matchedRowResult.ErrorResult is not null)
                    return matchedRowResult.ErrorResult;

                using var rowDoc = matchedRowResult.RowDocument!;
                var row = rowDoc.RootElement;
                var status = ReadStringProperty(row, "status")?.Trim();

                if (string.Equals(status, "Delivered", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    return new(false, "DUPLICATE_JOB", $"Server print job is already {status}; blind reprint is blocked.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                if (string.Equals(status, "Uncertain", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(status, "Submitted", StringComparison.OrdinalIgnoreCase))
                {
                    return new(false, "JOB_UNCERTAIN", $"Server print job is marked {status}; verify physical paper before resolving or reprinting.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                if (string.Equals(status, "Failed", StringComparison.OrdinalIgnoreCase))
                {
                    return new(false, "JOB_NOT_PENDING", "Server print job is marked Failed; explicit server retry is required before printing.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                if (!string.Equals(status, "Pending", StringComparison.Ordinal))
                {
                    return new(false, "JOB_UNVERIFIED", "Server print job has an unrecognized or non-pending status.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                var payloadJson = ReadStringProperty(row, "payloadJson");
                var payloadSha256 = ReadStringProperty(row, "payloadSha256")?.Trim();
                if (string.IsNullOrWhiteSpace(payloadJson) || string.IsNullOrWhiteSpace(payloadSha256))
                {
                    return new(false, "JOB_UNVERIFIED", "Server print job payload or checksum is missing.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                var actualSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)));
                if (!string.Equals(actualSha256, payloadSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new(false, "JOB_UNVERIFIED", "Server print job payload checksum mismatch.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                var documentKind = ReadStringProperty(row, "documentKind")?.Trim();
                var isReprint = ReadBoolProperty(row, "isReprint");
                var copyNumber = ReadIntProperty(row, "copyNumber") ?? 0;
                var reason = ReadStringProperty(row, "reason");
                var resolvedBy = ReadStringProperty(row, "resolvedBy");
                DateTimeOffset? serverUpdatedAt = DateTimeOffset.TryParse(
                    ReadStringProperty(row, "updatedAt"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsedUpdatedAt)
                    ? parsedUpdatedAt.ToUniversalTime()
                    : null;

                var width = request.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : ThermalPaperWidth.Width80mm;
                if (!TryRenderAuthoritativeBytes(documentKind, payloadJson, width, normalizedTerminal, request, isReprint, copyNumber, reason, out var escPosBytes, out var payloadBranchName))
                {
                    return new(false, "JOB_UNVERIFIED", "Server print job payload could not be rendered authoritatively.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                if (escPosBytes is null || escPosBytes.Length == 0 || escPosBytes.Length > ThermalPrintCoordinator.MaxPayloadBytes)
                {
                    return new(false, "JOB_UNVERIFIED", "Rendered server print job payload exceeds bounds.", request.BranchId, normalizedTerminal, JobVerified: true, ServerJobStatus: status);
                }

                return new(
                    true,
                    "OK",
                    "Authority and print job verified.",
                    request.BranchId,
                    normalizedTerminal,
                    JobVerified: true,
                    ServerJobStatus: status,
                    AuthoritativeEscPosBytes: escPosBytes,
                    ServerResolvedRetry: !string.IsNullOrWhiteSpace(resolvedBy) && string.Equals(status, "Pending", StringComparison.Ordinal),
                    ServerUpdatedAtUtc: serverUpdatedAt,
                    VerifiedBranchName: verifiedBranchName ?? payloadBranchName);
            }

            return new(true, "OK", "Authority verified.", request.BranchId, normalizedTerminal, VerifiedBranchName: verifiedBranchName);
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

    private static string[]? ResolveProfiles(string? apiProfile)
    {
        var normalized = apiProfile?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
            return ["business", "qualification"];
        if (normalized is "operational" or "business")
            return ["business"];
        if (normalized == "qualification")
            return ["qualification"];
        return null;
    }

    private async Task<string?> TryResolveBranchNameAsync(Uri baseUri, Guid branchId, string cookieHeader, CancellationToken ct)
    {
        try
        {
            using var resp = await GetAsync(new Uri(baseUri, "api/v1/platform/branches"), cookieHeader, ct);
            if (!resp.IsSuccessStatusCode)
                return null;
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var idStr = ReadStringProperty(item, "branchId");
                if (Guid.TryParse(idStr, out var id) && id == branchId)
                {
                    var name = ReadStringProperty(item, "name");
                    if (!string.IsNullOrWhiteSpace(name))
                        return name.Trim();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Best-effort branch name lookup; fallback is handled by dispatcher.
        }
        return null;
    }

    private async Task<(JsonDocument? RowDocument, NativeAuthorityResult? ErrorResult)> FetchJobRowAsync(
        Uri baseUri,
        Guid branchId,
        string normalizedTerminal,
        Guid jobId,
        string[] profilesToProbe,
        string cookieHeader,
        CancellationToken ct)
    {
        const int pageSize = 100;
        const int maxPages = 10;
        string? activeProfile = null;

        for (var page = 0; page < maxPages; page++)
        {
            var offset = page * pageSize;
            var queryPath = $"branches/{branchId:D}/erp/thermal-print-jobs?terminalId={Uri.EscapeDataString(normalizedTerminal)}&limit={pageSize}&offset={offset}";

            HttpResponseMessage? jobsResp = null;
            if (activeProfile is not null)
            {
                jobsResp = await GetAsync(new Uri(baseUri, $"api/v1/{activeProfile}/{queryPath}"), cookieHeader, ct);
            }
            else
            {
                for (var i = 0; i < profilesToProbe.Length; i++)
                {
                    var candidate = profilesToProbe[i];
                    var resp = await GetAsync(new Uri(baseUri, $"api/v1/{candidate}/{queryPath}"), cookieHeader, ct);
                    if (resp.StatusCode == HttpStatusCode.NotFound && i < profilesToProbe.Length - 1)
                    {
                        resp.Dispose();
                        continue;
                    }
                    activeProfile = candidate;
                    jobsResp = resp;
                    break;
                }
            }

            if (jobsResp is null)
                return (null, new(false, "JOB_UNVERIFIED", "Server thermal print job status could not be verified."));

            using (jobsResp)
            {
                if (jobsResp.StatusCode == HttpStatusCode.Unauthorized)
                    return (null, new(false, "SESSION_UNVERIFIED", "Session is no longer authenticated."));
                if (!jobsResp.IsSuccessStatusCode)
                    return (null, new(false, "JOB_UNVERIFIED", "Server thermal print job status could not be verified."));

                var jobsBody = await jobsResp.Content.ReadAsStringAsync(ct);
                using var jobsDoc = JsonDocument.Parse(jobsBody);
                if (jobsDoc.RootElement.ValueKind != JsonValueKind.Array)
                    return (null, new(false, "JOB_UNVERIFIED", "Unexpected server thermal print job response."));

                var count = 0;
                foreach (var row in jobsDoc.RootElement.EnumerateArray())
                {
                    count++;
                    var rowJobId = ReadStringProperty(row, "jobId");
                    if (Guid.TryParse(rowJobId, out var parsedJobId) && parsedJobId == jobId)
                    {
                        return (JsonDocument.Parse(row.GetRawText()), null);
                    }
                }

                if (count < pageSize)
                    break;
            }
        }

        return (null, new(false, "JOB_UNVERIFIED", "Thermal print job was not found for this branch and terminal."));
    }

    private static bool TryRenderAuthoritativeBytes(
        string? documentKind,
        string payloadJson,
        ThermalPaperWidth width,
        string normalizedTerminal,
        NativePrintBridgeRequest request,
        bool isReprint,
        int copyNumber,
        string? reason,
        out byte[]? escPosBytes,
        out string? branchName)
    {
        escPosBytes = null;
        branchName = null;

        try
        {
            if (string.Equals(documentKind, "ShiftClose", StringComparison.Ordinal))
            {
                var doc = JsonSerializer.Deserialize<ShiftClosePayloadDto>(payloadJson, PayloadJsonOptions);
                if (doc is null || string.IsNullOrWhiteSpace(doc.BranchName) || !doc.OpenedAt.HasValue || !doc.ClosedAt.HasValue)
                    return false;

                branchName = doc.BranchName;
                var tenderSource = doc.TenderBreakdown ?? doc.Tenders ?? Array.Empty<ShiftCloseTenderDto>();
                var tenders = tenderSource
                    .Select(t => new TenderSummaryLine(
                        !string.IsNullOrWhiteSpace(t.Channel) ? t.Channel! : (!string.IsNullOrWhiteSpace(t.Method) ? t.Method! : "UNKNOWN"),
                        t.NetCentavos ?? t.AmountCentavos ?? t.ConfirmedCentavos ?? 0L,
                        t.TenderCount ?? t.Count ?? 0))
                    .ToArray();

                var businessDate = doc.OpeningBusinessDate
                    ?? doc.BusinessDate
                    ?? DateOnly.FromDateTime(doc.OpenedAt.Value.Date);

                var payload = new ShiftCloseSummaryPrintPayload(
                    BranchName: doc.BranchName,
                    TerminalCode: !string.IsNullOrWhiteSpace(doc.TerminalCode)
                        ? doc.TerminalCode!
                        : (!string.IsNullOrWhiteSpace(doc.RegisterLabel) ? doc.RegisterLabel! : normalizedTerminal),
                    CashierName: string.IsNullOrWhiteSpace(doc.CashierName) ? "Cashier" : doc.CashierName!,
                    BusinessDate: businessDate,
                    OpenedAt: doc.OpenedAt.Value,
                    ClosedAt: doc.ClosedAt.Value,
                    ClosingSequence: doc.ClosingSequence ?? 0L,
                    GrossSalesCentavos: doc.GrossSalesCentavos ?? 0L,
                    DiscountsCentavos: doc.DiscountsCentavos ?? 0L,
                    RefundsCentavos: doc.RefundsCentavos ?? 0L,
                    VoidsCentavos: doc.VoidsCentavos ?? 0L,
                    NetSalesCentavos: doc.NetSalesCentavos ?? 0L,
                    Tenders: tenders,
                    OpeningFloatCentavos: doc.OpeningFloatCentavos ?? 0L,
                    CashSalesCentavos: doc.TotalCashTendersCentavos ?? doc.CashSalesCentavos ?? 0L,
                    CashRefundsCentavos: doc.CashRefundsCentavos ?? 0L,
                    CashExpensesCentavos: doc.CashExpensesCentavos ?? 0L,
                    CashDropsCentavos: doc.CashDropCentavos ?? doc.CashDropsCentavos ?? 0L,
                    ExpectedCashCentavos: doc.ExpectedClosingCashCentavos ?? doc.ExpectedCashCentavos,
                    BlindCountedCashCentavos: doc.ActualCountedCashCentavos ?? doc.BlindCountedCashCentavos,
                    VarianceCentavos: doc.SignedVarianceCentavos ?? doc.VarianceCentavos,
                    OrderCount: doc.PaidOrderCount ?? doc.OrderCount ?? 0,
                    RefundCount: doc.RefundCount ?? 0,
                    VoidCount: doc.VoidedPaidOrderCount ?? doc.VoidCount ?? 0,
                    IsReprint: isReprint || doc.IsReprint,
                    CopyNumber: copyNumber > 0 ? copyNumber : doc.CopyNumber,
                    ReprintReason: !string.IsNullOrWhiteSpace(reason) ? reason : doc.ReprintReason,
                    ReprintActor: doc.ApprovingSupervisorName ?? doc.ReprintActor);

                escPosBytes = ThermalReceiptFormatter.FormatShiftClose(payload, width);
                return true;
            }

            if (string.Equals(documentKind, "TestPrint", StringComparison.Ordinal))
            {
                var doc = JsonSerializer.Deserialize<TestPrintPayloadDto>(payloadJson, PayloadJsonOptions);
                if (doc is null)
                    return false;

                branchName = string.IsNullOrWhiteSpace(doc.BranchName) ? "Cafe ERP Branch" : doc.BranchName!;
                var terminalCode = !string.IsNullOrWhiteSpace(doc.TerminalCode)
                    ? doc.TerminalCode!
                    : (!string.IsNullOrWhiteSpace(doc.TerminalId) ? doc.TerminalId! : normalizedTerminal);
                var printerName = !string.IsNullOrWhiteSpace(request.PrinterName)
                    ? request.PrinterName.Trim()
                    : (string.IsNullOrWhiteSpace(request.PrinterAddress) ? "Thermal Printer" : request.PrinterAddress.Trim());
                var effectiveWidth = doc.PaperWidthMm == 58 ? ThermalPaperWidth.Width58mm : width;
                var printedAt = doc.TestedAt ?? DateTimeOffset.UtcNow;

                escPosBytes = ThermalReceiptFormatter.FormatTestPrint(
                    new ThermalTestPrintPayload(branchName, terminalCode, printerName, effectiveWidth, ThermalCodePage.Cp437, printedAt));
                return true;
            }

            if (string.Equals(documentKind, "CustomerReceipt", StringComparison.Ordinal))
            {
                var doc = JsonSerializer.Deserialize<CustomerReceiptPrintPayload>(payloadJson, PayloadJsonOptions);
                if (doc is null || string.IsNullOrWhiteSpace(doc.BranchName) || string.IsNullOrWhiteSpace(doc.OrderReference) || doc.Lines is null || doc.Tenders is null)
                    return false;

                branchName = doc.BranchName;
                var effective = isReprint
                    ? doc with { IsReprint = true, CopyNumber = Math.Max(1, copyNumber) }
                    : doc;
                escPosBytes = ThermalReceiptFormatter.FormatCustomerReceipt(effective, width);
                return true;
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record ShiftCloseTenderDto(
        string? Channel,
        string? Method,
        long? ConfirmedCentavos,
        long? NetCentavos,
        long? AmountCentavos,
        int? TenderCount,
        int? Count);

    private sealed record ShiftClosePayloadDto(
        string? BranchName,
        string? TerminalCode,
        string? RegisterLabel,
        string? CashierName,
        DateOnly? OpeningBusinessDate,
        DateOnly? BusinessDate,
        DateTimeOffset? OpenedAt,
        DateTimeOffset? ClosedAt,
        long? ClosingSequence,
        long? GrossSalesCentavos,
        long? DiscountsCentavos,
        long? RefundsCentavos,
        long? VoidsCentavos,
        long? NetSalesCentavos,
        IReadOnlyList<ShiftCloseTenderDto>? TenderBreakdown,
        IReadOnlyList<ShiftCloseTenderDto>? Tenders,
        long? OpeningFloatCentavos,
        long? TotalCashTendersCentavos,
        long? CashSalesCentavos,
        long? CashRefundsCentavos,
        long? CashExpensesCentavos,
        long? CashDropCentavos,
        long? CashDropsCentavos,
        long? ExpectedClosingCashCentavos,
        long? ExpectedCashCentavos,
        long? ActualCountedCashCentavos,
        long? BlindCountedCashCentavos,
        long? SignedVarianceCentavos,
        long? VarianceCentavos,
        int? PaidOrderCount,
        int? OrderCount,
        int? RefundCount,
        int? VoidedPaidOrderCount,
        int? VoidCount,
        bool IsReprint,
        int CopyNumber,
        string? ReprintReason,
        string? ApprovingSupervisorName,
        string? ReprintActor);

    private sealed record TestPrintPayloadDto(
        string? BranchName,
        string? TerminalCode,
        string? TerminalId,
        int? PaperWidthMm,
        DateTimeOffset? TestedAt);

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

    private static bool HasSupervisorPrintAuthority(JsonElement root, string action)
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
                var permAction = ReadStringProperty(p, "action")?.Trim().ToLowerInvariant();
                if (!string.Equals(feature, "sales", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(permAction))
                    continue;

                var allowed = action switch
                {
                    "configure" or "test-print" => permAction == "register.manage",
                    "print-job" => permAction is "register.manage" or "approve-close",
                    "status" or "discover" => permAction is "register.manage" or "approve-close" or "close" or "shift.read" or "report.read",
                    _ => false
                };
                if (allowed)
                    return true;
            }
        }

        return false;
    }

    private static int? ReadIntProperty(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el))
            return null;
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val) ? val : null;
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
    string? LastError,
    DateTimeOffset? BaselineServerUpdatedAtUtc = null);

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

    public bool WasCorrupted { get; private set; }

    public ThermalPrintJobLedger(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath) ? null : storagePath;
        LoadLocked();
    }

    public bool TryBeginJob(
        Guid branchId,
        string terminalId,
        Guid jobId,
        out string? blockCode,
        out string? blockMessage,
        bool serverResolvedRetry = false,
        DateTimeOffset? serverUpdatedAtUtc = null)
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

                if (existing.State == LocalPrintJobState.InFlight)
                {
                    blockCode = "JOB_UNCERTAIN";
                    blockMessage = existing.LastError ?? "Print job outcome is uncertain; verify physical paper before retrying or resolving.";
                    return false;
                }

                if (existing.State == LocalPrintJobState.Uncertain)
                {
                    var canRetryResolved = serverResolvedRetry &&
                                           serverUpdatedAtUtc.HasValue &&
                                           existing.BaselineServerUpdatedAtUtc.HasValue &&
                                           serverUpdatedAtUtc.Value > existing.BaselineServerUpdatedAtUtc.Value;
                    if (!canRetryResolved)
                    {
                        blockCode = "JOB_UNCERTAIN";
                        blockMessage = existing.LastError ?? "Print job outcome is uncertain; verify physical paper before retrying or resolving.";
                        return false;
                    }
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
                null,
                serverUpdatedAtUtc ?? existing?.BaselineServerUpdatedAtUtc);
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
            var hasExisting = _records.TryGetValue(key, out var existing);
            var attempts = hasExisting ? existing!.Attempts : 1;
            var baselineServerUpdatedAtUtc = hasExisting ? existing!.BaselineServerUpdatedAtUtc : null;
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
                outcome == ThermalPrintOutcomeStatus.Delivered ? null : error,
                baselineServerUpdatedAtUtc);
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

    private void LoadLocked()
    {
        if (_storagePath is null || !File.Exists(_storagePath))
            return;

        lock (_gate)
        {
            try
            {
                var raw = File.ReadAllText(_storagePath);
                if (string.IsNullOrWhiteSpace(raw))
                    return;

                var items = JsonSerializer.Deserialize<List<LocalPrintJobRecord>>(raw, Json);
                if (items is null)
                    throw new JsonException("Ledger JSON deserialized to null.");

                if (items.Count == 0)
                    return;

                var recoveredAny = false;
                var now = DateTimeOffset.UtcNow;
                foreach (var item in items)
                {
                    if (item is null)
                        throw new JsonException("Ledger JSON contained a null record.");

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
            catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                _records.Clear();
                WasCorrupted = true;
                try
                {
                    var quarantinePath = _storagePath + ".corrupt-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    File.Move(_storagePath, quarantinePath, overwrite: true);
                }
                catch
                {
                    // Best-effort quarantine so corrupted file never crashes startup.
                }
            }
        }
    }

    private void SaveLocked()
    {
        if (_storagePath is null)
            return;

        var cutoff = DateTimeOffset.UtcNow.AddDays(-14);
        var active = _records.Values
            .Where(r => r.State is LocalPrintJobState.Uncertain or LocalPrintJobState.InFlight);
        var completed = _records.Values
            .Where(r => r.State is LocalPrintJobState.Delivered or LocalPrintJobState.Failed && r.UpdatedAtUtc >= cutoff)
            .OrderByDescending(r => r.UpdatedAtUtc)
            .Take(500);

        var retained = active.Concat(completed).OrderBy(r => r.UpdatedAtUtc).ToArray();
        _records.Clear();
        foreach (var record in retained)
            _records[MakeKey(record.BranchId, record.TerminalId, record.JobId)] = record;

        var dir = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = _storagePath + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, retained, Json);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, _storagePath, overwrite: true);
    }

    private static (Guid BranchId, string TerminalKey, Guid JobId) MakeKey(Guid branchId, string terminalId, Guid jobId) =>
        (branchId, NormalizeKey(terminalId), jobId);

    private static string NormalizeKey(string? terminalId) =>
        (terminalId ?? string.Empty).Trim().ToUpperInvariant();
}
