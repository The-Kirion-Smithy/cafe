using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cafe.Api.Modules.Erp;

// ERP-owned historical accounting core. These are pure calculations, not persistence,
// authorization, or an alternate posting endpoint. The real adapter must obtain all
// input from locked authoritative rows and use the same outer transaction for the journal.
public static class HistoricalDrawerAccounting
{
    private static readonly JsonSerializerOptions LegacyJson = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Match W01 SalesTransactions.DrawerOperation exactly, not the Applied row and
    // not a v1 canonical frame. Raw preimage equality prevents alternate JSON spellings.
    public static void RequireOriginalPreimages(HistoricalAttestationFields a, string pendingPreimage, string approvalPreimage)
    {
        _ = HistoricalDrawerCanonical.Attestation(a);
        if (a.V0 < 1 || a.V0 == long.MaxValue || a.V1 != a.V0 + 1 ||
            a.Amount <= 0 || string.IsNullOrWhiteSpace(a.Reason) ||
            a.Reason.Length > 500 || a.Reason != a.Reason.Trim())
            throw new InvalidOperationException("Invalid original intent context");

        var kind = Kind(a.Kind);
        var pending = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = a.Operation, Shift = a.Shift, Epoch = a.Epoch, Actor = a.OriginalActor,
            Terminal = a.Terminal, Kind = kind, Amount = a.Amount, Reason = a.Reason,
            Approval = a.OriginalApproval, State = "Pending"
        }, LegacyJson);
        if (!pending.AsSpan().SequenceEqual(Utf8.GetBytes(pendingPreimage)) ||
            HistoricalDrawerCanonical.Digest(pending) != a.PendingIntentDigest)
            throw new InvalidOperationException("Exact original Pending preimage required");

        // Original approval authorizes the operation, not the posting account identities.
        var approval = JsonSerializer.SerializeToUtf8Bytes(new
        {
            action = "cash-operation", Id = a.Shift, Epoch = a.Epoch, Version = a.V0,
            Cashier = a.OriginalActor, Terminal = a.Terminal, operation = a.Operation,
            kind, amount = a.Amount, reason = a.Reason
        }, LegacyJson);
        if (!approval.AsSpan().SequenceEqual(Utf8.GetBytes(approvalPreimage)) ||
            HistoricalDrawerCanonical.Digest(approval) != a.OriginalApprovalDigest)
            throw new InvalidOperationException("Original approval context digest mismatch");
    }

    // Derive lines solely from verified immutable historical evidence. No current map,
    // substituted date, reversal, or original-actor impersonation. The period/account
    // checks below supplement (never replace) database row locks and typed guards.
    public static IReadOnlyList<JournalLine> BuildLines(
        HistoricalPlanFields plan, HistoricalMappingFields mapping,
        HistoricalAttestationFields attestation, string pendingPreimage, string approvalPreimage,
        Guid lockedPeriodId, long lockedPeriodVersion, DateOnly periodStart,
        DateOnly periodEnd, bool periodOpen)
    {
        RequireOriginalPreimages(attestation, pendingPreimage, approvalPreimage);
        _ = HistoricalDrawerProofRules.RequirePlanConsistency(plan, mapping, attestation);
        if (!periodOpen || lockedPeriodId != plan.Period ||
            lockedPeriodVersion != plan.PeriodVersion ||
            periodStart > periodEnd || plan.OriginalDate < periodStart || plan.OriginalDate > periodEnd)
            throw new InvalidOperationException("Exact original open accounting period required");
        return JournalRules.Validate(new[]
        {
            new JournalLine(mapping.Debit, plan.Amount, 0),
            new JournalLine(mapping.Credit, 0, plan.Amount)
        }, periodOpen);
    }

    private static string Kind(HistoricalDrawerKind kind) => kind switch
    {
        HistoricalDrawerKind.CashIn => "CashIn",
        HistoricalDrawerKind.CashOut => "CashOut",
        HistoricalDrawerKind.Drop => "Drop",
        HistoricalDrawerKind.Expense => "Expense",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
