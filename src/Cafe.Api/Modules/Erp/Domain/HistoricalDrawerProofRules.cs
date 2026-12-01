using System;

namespace Cafe.Api.Modules.Erp;

// Pure checks for rows already loaded from authoritative persisted sources.
// Never use caller-supplied DTOs or these checks alone as admission or attestation authority.
// Live authorization, current review, transaction lineage, locks, period/account eligibility,
// approval consumption and actual journal persistence belong to the database-backed adapter.
public static class HistoricalDrawerProofRules
{
    public static string RequireProspectiveMapping(HistoricalMappingFields mapping, HistoricalAttestationFields attestation)
    {
        var proofDigest = HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Attestation(attestation));
        Require(mapping.ProofKind == HistoricalMappingProofKind.ContemporaneousSnapshot,
            "Historical intake is disabled");
        Require(mapping.Branch == attestation.Branch && mapping.MappingEvidence == attestation.MappingEvidence &&
            mapping.Operation == attestation.Operation && mapping.OriginalApproval == attestation.OriginalApproval &&
            mapping.OriginalApprovalDigest == attestation.OriginalApprovalDigest && mapping.Kind == attestation.Kind &&
            mapping.OriginalDate == attestation.Day && mapping.Debit == attestation.Debit &&
            mapping.Credit == attestation.Credit && mapping.DrawerControl == attestation.Control,
            "Mapping and attestation mismatch");
        Require(mapping.EffectiveRevision == attestation.MappingEvidence.ToString("D") &&
            mapping.ProofReference == "intent:" + attestation.Operation.ToString("D") &&
            mapping.ProofContentSha256 == proofDigest && mapping.ProvenanceActor == attestation.OriginalActor &&
            mapping.AuthorityReference == HistoricalDrawerCanonical.IssuerCode &&
            mapping.VerifiedBy is null && mapping.VerifiedAt == attestation.AttestedAt,
            "Prospective attestation metadata mismatch");
        Require(attestation.OriginalActor != attestation.OriginalApprover &&
            attestation.InitiatingSession != attestation.OriginalApproverSession,
            "Original approval separation required");
        Require(attestation.Epoch >= 0 && attestation.V0 >= 0 &&
            attestation.V0 < long.MaxValue && attestation.V1 == attestation.V0 + 1,
            "Original phase version mismatch");
        Require(attestation.Amount > 0, "Amount must be positive");
        Require(mapping.Debit != mapping.Credit &&
            (mapping.Kind == HistoricalDrawerKind.CashIn
                ? mapping.DrawerControl == mapping.Debit : mapping.DrawerControl == mapping.Credit),
            "Historical drawer control side mismatch");
        return HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Mapping(mapping));
    }

    public static string RequirePlanConsistency(HistoricalPlanFields plan, HistoricalMappingFields mapping,
        HistoricalAttestationFields attestation)
    {
        var mappingDigest = RequireProspectiveMapping(mapping, attestation);
        Require(plan.Branch == mapping.Branch && plan.Operation == mapping.Operation &&
            plan.OriginalApproval == mapping.OriginalApproval &&
            plan.OriginalApprovalDigest == mapping.OriginalApprovalDigest &&
            plan.PendingIntentDigest == attestation.PendingIntentDigest &&
            plan.Shift == attestation.Shift && plan.Drawer == attestation.Drawer &&
            plan.Terminal == attestation.Terminal && plan.OriginalActor == attestation.OriginalActor &&
            plan.CustodyEpoch == attestation.Epoch && plan.ExpectedShiftVersion >= attestation.V1 &&
            plan.ExpectedShiftVersion < long.MaxValue && plan.MappingEvidence == mapping.MappingEvidence &&
            plan.MappingDigest == mappingDigest && plan.OriginalDate == mapping.OriginalDate &&
            plan.Kind == mapping.Kind && plan.OriginalReason == attestation.Reason &&
            plan.Amount == attestation.Amount && plan.Debit == mapping.Debit &&
            plan.Credit == mapping.Credit && plan.DrawerControl == mapping.DrawerControl &&
            plan.PeriodVersion >= 0 && plan.IntendedExecutor != attestation.OriginalActor,
            "Historical plan and original proof mismatch");
        Require(plan.Direction == (plan.Kind == HistoricalDrawerKind.CashIn
            ? HistoricalDrawerDirection.In : HistoricalDrawerDirection.Out), "Historical direction mismatch");
        return HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Plan(plan));
    }

    public static string RequireCommandConsistency(HistoricalCommandFields command, HistoricalPlanFields plan,
        string persistedPlanDigest)
    {
        var planDigest = HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Plan(plan));
        Require(planDigest == persistedPlanDigest && command.PlanDigest == planDigest &&
            command.Branch == plan.Branch && command.Resolution == plan.Resolution &&
            command.Operation == plan.Operation && command.Review == plan.Review &&
            command.Executor == plan.IntendedExecutor && command.Approval != plan.OriginalApproval,
            "Historical command and plan mismatch");
        return HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(command));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
