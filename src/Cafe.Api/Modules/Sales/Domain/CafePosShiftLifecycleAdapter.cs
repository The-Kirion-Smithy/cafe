using System.Security.Cryptography;
using System.Text.Json;
using Forge.OperationalLifecycle;

namespace Cafe.Api.Modules.Sales.Domain;

/// <summary>
/// Cafe-specific business policy layered cleanly over the reusable FORGE Operational Lifecycle Engine.
/// Keeps Cafe's zero-tolerance dual-control variance rule separate from reusable lifecycle mechanics.
/// </summary>
public sealed class CafePosShiftPolicy : IPosShiftPolicy
{
    private readonly DefaultPosShiftPolicy _inner = new()
    {
        VarianceApprovalMode = VarianceApprovalMode.SupervisorApprovalRequired,
        VarianceToleranceCentavos = 0,
        RequireEquipmentMeters = false,
        AllowEmergencyMeterDeferral = true,
        AllowSupervisorSelfApproval = false,
        OperatorRoles = ["CASHIER", "OWNER"],
        SupervisorRoles = ["SUPERVISOR", "MANAGER", "OWNER"]
    };

    public VarianceApprovalMode VarianceApprovalMode => _inner.VarianceApprovalMode;
    public long VarianceToleranceCentavos => _inner.VarianceToleranceCentavos;
    public IReadOnlyCollection<string> OperatorRoles => _inner.OperatorRoles;
    public IReadOnlyCollection<string> SupervisorRoles => _inner.SupervisorRoles;

    public string? ValidateOpenShift(OpenShiftRequest request) => _inner.ValidateOpenShift(request);
    public string? ValidatePauseShift(PauseShiftRequest request) => _inner.ValidatePauseShift(request);
    public string? ValidateInitiateClose(PosShiftRecord current, InitiateCloseRequest request) => _inner.ValidateInitiateClose(current, request);
    public string? ValidateBlindCount(PosShiftRecord current, SubmitBlindCountRequest request) => _inner.ValidateBlindCount(current, request);
    public string? ValidateSupervisorAuthorization(PosShiftRecord current, ShiftActor supervisor, AuthorizeAndFinalizeRequest request) =>
        _inner.ValidateSupervisorAuthorization(current, supervisor, request);
}

public sealed record CafeLifecycleCustodyDto(
    Guid ShiftId,
    Guid DrawerId,
    Guid TerminalId,
    Guid CashierId,
    long Epoch,
    long Version,
    string DbState,
    DateOnly BusinessDate,
    string RegisterLabel,
    long? CountVersion,
    string? VarianceNote,
    bool HasVarianceApproval,
    Guid? ApprovalId,
    string? ApprovalReason);

public sealed record CafeShiftLifecycleResponse(
    LifecycleSnapshot<PosShiftState, PosShiftAction, PosShiftProjection> Snapshot,
    CafeLifecycleCustodyDto? Custody,
    Guid? LastClosedShiftId,
    string? LastClosingReference);

/// <summary>
/// Thin adapter bridging Cafe's UUID-keyed PostgreSQL persistence with the unmodified
/// Forge.OperationalLifecycle engine (which uses positive 64-bit integer IDs).
/// </summary>
public static class CafePosShiftLifecycleAdapter
{
    public static CafePosShiftPolicy Policy { get; } = new();
    public static PosShiftLifecycleEngine Engine { get; } = new(Policy);
    public static JsonSerializerOptions WireJson { get; } = LifecycleJsonOptions.Default;

    public static long ToEngineId(Guid id)
    {
        if (id == Guid.Empty) return 0;
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(id.ToByteArray(), digest);
        var raw = BitConverter.ToInt64(digest) & long.MaxValue;
        return raw == 0 ? 1L : raw;
    }

    public static PosShiftState MapState(string? dbState) => dbState switch
    {
        null or "" or "Closed" => PosShiftState.Closed,
        "Open" => PosShiftState.Active,
        "Paused" => PosShiftState.Paused,
        "ClosingBlindCount" => PosShiftState.ClosingBlindCount,
        "Counted" => PosShiftState.ClosingReconciliation,
        "ClosingAuthorization" => PosShiftState.ClosingAuthorization,
        _ => throw new InvalidOperationException($"Unrecognized shift lifecycle state: {dbState}")
    };

    public static string ToDbState(PosShiftState state) => state switch
    {
        PosShiftState.Closed => "Closed",
        PosShiftState.Active => "Open",
        PosShiftState.Paused => "Paused",
        PosShiftState.ClosingBlindCount => "ClosingBlindCount",
        PosShiftState.ClosingReconciliation => "Counted",
        PosShiftState.ClosingAuthorization => "ClosingAuthorization",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unsupported shift lifecycle state.")
    };

    public static ShiftActor BuildActor(Guid actorId, bool canOperate, bool canSupervise, bool isOwner = false)
    {
        var roles = new List<string>(3);
        if (canOperate) roles.Add("CASHIER");
        if (canSupervise) roles.Add("SUPERVISOR");
        if (isOwner && (canOperate || canSupervise)) roles.Add("OWNER");
        return new ShiftActor(ToEngineId(actorId), roles);
    }

    public static void RequireOperationalCommand(string? dbState, PosOperationalCommand command)
    {
        var probe = PosShiftRecord.InitialClosed() with { State = MapState(dbState) };
        var decision = Engine.GuardOperation(probe, command);
        if (!decision.IsAllowed)
        {
            throw new InvalidOperationException(decision.BlockedReason ?? "Counter is locked in the current shift lifecycle state.");
        }
    }

    public static PosShiftRecord BuildRecord(
        Guid? shiftId,
        string? dbState,
        string? registerLabel,
        Guid? cashierId,
        DateTimeOffset? openedAtUtc,
        long openingCentavos,
        string? pauseReason,
        DateTimeOffset? pausedAtUtc,
        string? closeReason,
        long? countedCentavos,
        long? expectedCentavos,
        string? varianceNote,
        Guid? approvedById,
        long version,
        PosShiftSummary? lastClosedSummary = null)
    {
        var state = MapState(dbState);
        if (state == PosShiftState.Closed || !shiftId.HasValue)
        {
            return PosShiftRecord.InitialClosed() with
            {
                LastClosedSummary = lastClosedSummary,
                Version = version
            };
        }

        long? variance = countedCentavos.HasValue && expectedCentavos.HasValue
            ? checked(countedCentavos.Value - expectedCentavos.Value)
            : null;

        return new PosShiftRecord(
            State: state,
            ActiveShiftId: ToEngineId(shiftId.Value),
            WorkstationName: string.IsNullOrWhiteSpace(registerLabel) ? "Counter Register" : registerLabel.Trim(),
            OpenedByUserId: cashierId.HasValue ? ToEngineId(cashierId.Value) : null,
            OpenedAtUtc: openedAtUtc,
            OpeningFloatCentavos: openingCentavos,
            PauseReason: pauseReason,
            PausedAtUtc: pausedAtUtc,
            CloseReason: closeReason,
            IsEmergencyOutage: false,
            CountedCashCentavos: countedCentavos,
            ExpectedCashCentavos: expectedCentavos,
            CashVarianceCentavos: variance,
            RetainedFloatCentavos: countedCentavos.HasValue ? 0L : null,
            RemittedCashCentavos: countedCentavos,
            MetersDeferred: false,
            VarianceNote: varianceNote,
            VarianceApprovedByUserId: approvedById.HasValue ? ToEngineId(approvedById.Value) : null,
            LastClosedSummary: lastClosedSummary,
            Version: version);
    }

    public static PosShiftRecord RequireTransitionSuccess(
        LifecycleTransitionResult<PosShiftRecord, PosShiftState, PosShiftAction, PosShiftProjection> result)
    {
        if (result.IsSuccess) return result.Record;
        var detail = string.IsNullOrWhiteSpace(result.Message)
            ? result.ErrorCode ?? "Shift lifecycle transition refused."
            : $"{result.ErrorCode}: {result.Message}";
        throw result.HttpStatusCode switch
        {
            400 => new ArgumentException(detail),
            403 => new UnauthorizedAccessException(detail),
            _ => new InvalidOperationException(detail)
        };
    }
}
