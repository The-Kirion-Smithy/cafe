using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed record SaveMerchantSettlementPolicy(
    Guid SourceId, Guid RevisionId, Guid? ExpectedRevisionId, string Channel,
    Guid ClearingAccountId, Guid SettlementAccountId, Guid FeeExpenseAccountId,
    int SettlementDelayDays, int FeeBasisPoints, long FixedFeeCentavos, string FeeRoundingMode,
    long VarianceToleranceCentavos, bool Enabled, string Reason);

public sealed record MerchantSettlementPolicyRow(
    Guid RevisionId, string Channel, Guid ClearingAccountId, Guid SettlementAccountId, Guid FeeExpenseAccountId,
    int SettlementDelayDays, int FeeBasisPoints, long FixedFeeCentavos, string FeeRoundingMode,
    long VarianceToleranceCentavos, bool Enabled, string Reason, Guid Actor, DateTimeOffset CreatedAt);

public sealed record UnsettledClearingRow(
    Guid TenderId, Guid SaleId, Guid OriginalJournalId, string Channel, string EvidenceReference,
    DateOnly BusinessDate, long GrossCentavos, Guid? PolicyRevisionId, DateOnly? ExpectedSettlementDate,
    long? ExpectedFeeCentavos, long? ExpectedNetCentavos, Guid? ActiveBatchId, string? ActiveBatchState);

public sealed record PrepareMerchantSettlement(
    Guid SourceId, Guid BatchId, string Channel, Guid ExpectedPolicyRevisionId, string StatementReference,
    DateOnly DepositDate, IReadOnlyList<Guid> TenderIds, long ActualDepositCentavos, long ActualFeeCentavos,
    string? DiscrepancyReason);

public sealed record DecideMerchantSettlement(
    Guid SourceId, Guid BatchId, bool Approve, bool AllowFeeVariance, string Reason);

public sealed record MerchantSettlementBatchRow(
    Guid BatchId, string Channel, Guid PolicyRevisionId, string StatementReference, DateOnly DepositDate,
    long GrossCentavos, long ExpectedFeeCentavos, long ExpectedNetCentavos,
    long ActualDepositCentavos, long ActualFeeCentavos, long VarianceCentavos,
    string State, string? DiscrepancyReason, Guid PreparedBy, Guid? ApprovedBy,
    Guid? JournalId, string? DecisionReason, int TenderCount, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt);

public sealed partial class PostgresErpTransactions
{
    private sealed record ActiveSettlementPolicy(
        Guid RevisionId, string Channel, Guid ClearingAccountId, Guid SettlementAccountId, Guid FeeExpenseAccountId,
        int DelayDays, int FeeBps, long FixedFee, string RoundingMode, long Tolerance, bool Enabled);

    private sealed record ClearingCandidate(
        Guid TenderId, Guid SaleId, Guid JournalId, string Channel, string EvidenceReference,
        DateOnly BusinessDate, long GrossCentavos);

    private sealed record SettlementBatchHeader(
        Guid BatchId, string Channel, Guid PolicyRevisionId, string StatementReference, DateOnly DepositDate,
        long Gross, long ExpectedFee, long ExpectedNet, long ActualDeposit, long ActualFee, long Variance,
        string State, Guid PreparedBy);

    private static void MerchantSettlementEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Merchant settlement requires development/qualification profile");
#endif
    }

    private static string NormalizeSettlementChannel(string channel)
    {
        var v = channel?.Trim().ToUpperInvariant();
        if (v is not ("GCASH" or "MAYA" or "CARD" or "BANK"))
            throw new ArgumentException("Supported settlement channel required (GCASH, MAYA, CARD, BANK)");
        return v;
    }

    private static string NormalizeRoundingMode(string mode)
    {
        var v = mode?.Trim().ToUpperInvariant();
        if (v is not ("HALF_UP" or "FLOOR" or "CEILING"))
            throw new ArgumentException("Supported fee rounding mode required (HALF_UP, FLOOR, CEILING)");
        return v;
    }

    public static long ComputeSettlementFee(long grossCentavos, int feeBasisPoints, long fixedFeeCentavos, string roundingMode)
    {
        if (grossCentavos <= 0 || feeBasisPoints < 0 || feeBasisPoints > 10000 || fixedFeeCentavos < 0)
            throw new ArgumentOutOfRangeException(nameof(grossCentavos));
        decimal numerator = (decimal)grossCentavos * feeBasisPoints;
        long bpsFee = roundingMode switch
        {
            "HALF_UP" => (long)Math.Floor((numerator + 5000m) / 10000m),
            "FLOOR" => (long)Math.Floor(numerator / 10000m),
            "CEILING" => (long)Math.Ceiling(numerator / 10000m),
            _ => throw new ArgumentException("Unsupported fee rounding mode")
        };
        long totalFee = checked(bpsFee + fixedFeeCentavos);
        if (totalFee >= grossCentavos)
            throw new InvalidOperationException("Settlement fee cannot equal or exceed gross tender amount");
        return totalFee;
    }

    public Task<ErpResult> SaveMerchantSettlementPolicyAsync(PlatformWork w, SaveMerchantSettlementPolicy c, CancellationToken ct)
    {
        MerchantSettlementEnabled(); Scope(w, "approve_finance");
        Required(c.RevisionId); Required(c.ClearingAccountId); Required(c.SettlementAccountId); Required(c.FeeExpenseAccountId);
        if (c.SourceId != c.RevisionId) throw new ArgumentException("Source-bound settlement policy revision required");
        if (c.SettlementDelayDays is < 0 or > 30) throw new ArgumentOutOfRangeException(nameof(c.SettlementDelayDays));
        if (c.FeeBasisPoints is < 0 or > 10000) throw new ArgumentOutOfRangeException(nameof(c.FeeBasisPoints));
        if (c.FixedFeeCentavos < 0 || c.VarianceToleranceCentavos < 0) throw new ArgumentOutOfRangeException(nameof(c.FixedFeeCentavos));
        if (c.ClearingAccountId == c.SettlementAccountId || c.ClearingAccountId == c.FeeExpenseAccountId || c.SettlementAccountId == c.FeeExpenseAccountId)
            throw new ArgumentException("Distinct clearing, settlement and fee accounts required");
        c = c with
        {
            Channel = NormalizeSettlementChannel(c.Channel),
            FeeRoundingMode = NormalizeRoundingMode(c.FeeRoundingMode),
            Reason = Label(c.Reason)
        };
        return Execute(w, "proc_merchant_settlement_policy", c.SourceId, c, async s =>
        {
            foreach (var acc in new[] { c.ClearingAccountId, c.SettlementAccountId, c.FeeExpenseAccountId }.OrderBy(x => x))
                await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@acc AND active FOR SHARE", r => r.GetGuid(0), ("acc", acc));
            var prior = await s.Read(
                "SELECT revision_id FROM erp_merchant_settlement_policy p WHERE p.branch_id=@branch AND p.channel=@ch AND NOT EXISTS(SELECT 1 FROM erp_merchant_settlement_policy n WHERE n.branch_id=p.branch_id AND n.channel=p.channel AND n.prior_revision_id=p.revision_id)",
                r => r.GetGuid(0), ("ch", c.Channel));
            if (prior.Count > 1 || (prior.Count == 0 ? null : (Guid?)prior[0]) != c.ExpectedRevisionId)
                throw new InvalidOperationException("Merchant settlement policy revision changed");
            await s.Changed("""
                INSERT INTO erp_merchant_settlement_policy(
                  branch_id,revision_id,prior_revision_id,channel,clearing_account_id,settlement_account_id,fee_expense_account_id,
                  settlement_delay_days,fee_basis_points,fixed_fee_centavos,fee_rounding_mode,variance_tolerance_centavos,enabled,reason,source_id,actor)
                VALUES(@branch,@rev,@prior,@ch,@clear,@settle,@fee,@delay,@bps,@fixed,@round,@tol,@enabled,@reason,@source,@actor)
                """,
                ("rev", c.RevisionId), ("prior", c.ExpectedRevisionId), ("ch", c.Channel),
                ("clear", c.ClearingAccountId), ("settle", c.SettlementAccountId), ("fee", c.FeeExpenseAccountId),
                ("delay", c.SettlementDelayDays), ("bps", c.FeeBasisPoints), ("fixed", c.FixedFeeCentavos),
                ("round", c.FeeRoundingMode), ("tol", c.VarianceToleranceCentavos), ("enabled", c.Enabled),
                ("reason", c.Reason), ("source", c.SourceId), ("actor", s.Actor));
            return Document();
        }, ct);
    }

    public Task<List<MerchantSettlementPolicyRow>> MerchantSettlementPoliciesAsync(PlatformWork w, CancellationToken ct)
    {
        MerchantSettlementEnabled(); Scope(w, "finance_read");
        return new Sql(w, ct).Read("""
            SELECT p.revision_id,p.channel,p.clearing_account_id,p.settlement_account_id,p.fee_expense_account_id,
              p.settlement_delay_days,p.fee_basis_points,p.fixed_fee_centavos,p.fee_rounding_mode,
              p.variance_tolerance_centavos,p.enabled,p.reason,p.actor,p.created_at
            FROM erp_merchant_settlement_policy p
            WHERE p.branch_id=@branch
              AND NOT EXISTS(SELECT 1 FROM erp_merchant_settlement_policy n WHERE n.branch_id=p.branch_id AND n.channel=p.channel AND n.prior_revision_id=p.revision_id)
            ORDER BY p.channel
            """, r => new MerchantSettlementPolicyRow(
                r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4),
                r.GetInt32(5), r.GetInt32(6), r.GetInt64(7), r.GetString(8),
                r.GetInt64(9), r.GetBoolean(10), r.GetString(11), r.GetGuid(12),
                new DateTimeOffset(r.GetDateTime(13), TimeSpan.Zero)));
    }

    public async Task<List<UnsettledClearingRow>> UnsettledClearingTendersAsync(PlatformWork w, string? channel, int limit, int offset, CancellationToken ct)
    {
        MerchantSettlementEnabled(); Scope(w, "finance_read");
        string? normalized = string.IsNullOrWhiteSpace(channel) ? null : NormalizeSettlementChannel(channel);
        var s = new Sql(w, ct);
        var policies = (await s.Read("""
            SELECT p.revision_id,p.channel,p.clearing_account_id,p.settlement_account_id,p.fee_expense_account_id,
              p.settlement_delay_days,p.fee_basis_points,p.fixed_fee_centavos,p.fee_rounding_mode,
              p.variance_tolerance_centavos,p.enabled
            FROM erp_merchant_settlement_policy p
            WHERE p.branch_id=@branch
              AND NOT EXISTS(SELECT 1 FROM erp_merchant_settlement_policy n WHERE n.branch_id=p.branch_id AND n.channel=p.channel AND n.prior_revision_id=p.revision_id)
            """, r => new ActiveSettlementPolicy(
                r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4),
                r.GetInt32(5), r.GetInt32(6), r.GetInt64(7), r.GetString(8), r.GetInt64(9), r.GetBoolean(10))))
            .ToDictionary(x => x.Channel, StringComparer.Ordinal);

        var rows = await s.Read("""
            SELECT t.tender_id,t.sale_id,j.journal_id,t.channel,coalesce(t.evidence_reference,''),j.business_date,t.applied_centavos,
              ab.batch_id,ab.state
            FROM sales_tender t
            JOIN erp_journal j ON j.branch_id=t.branch_id AND j.source_event_id=t.tender_id AND j.subject_id=t.sale_id AND j.posting_type='tender_clearing' AND j.reversal_of IS NULL
            LEFT JOIN erp_merchant_settled_tender st ON st.branch_id=t.branch_id AND st.tender_id=t.tender_id
            LEFT JOIN LATERAL (
              SELECT b.batch_id,b.state FROM erp_merchant_settlement_item i
              JOIN erp_merchant_settlement_batch b ON b.branch_id=i.branch_id AND b.batch_id=i.batch_id
              WHERE i.branch_id=t.branch_id AND i.tender_id=t.tender_id AND b.state IN ('PendingReview','DiscrepancyReview')
              LIMIT 1
            ) ab ON true
            WHERE t.branch_id=@branch AND t.kind='ManualClearing' AND t.state='Confirmed'
              AND (@ch='' OR t.channel=@ch)
              AND st.tender_id IS NULL
              AND NOT EXISTS(SELECT 1 FROM erp_journal rj WHERE rj.branch_id=j.branch_id AND rj.reversal_of=j.journal_id)
              AND NOT EXISTS(SELECT 1 FROM sales_reversal sr WHERE sr.branch_id=t.branch_id AND sr.original_tender_id=t.tender_id)
              AND NOT EXISTS(SELECT 1 FROM erp_historical_refund_allocation ha JOIN erp_historical_refund hr ON hr.branch_id=ha.branch_id AND hr.refund_id=ha.refund_id WHERE ha.branch_id=t.branch_id AND ha.tender_id=t.tender_id AND hr.state<>'Rejected')
            ORDER BY j.business_date ASC,t.tender_id ASC LIMIT @limit OFFSET @offset
            """, r => (
                TenderId: r.GetGuid(0), SaleId: r.GetGuid(1), JournalId: r.GetGuid(2),
                Channel: r.GetString(3), Evidence: r.GetString(4), Day: Day(r, 5), Gross: r.GetInt64(6),
                BatchId: NullableGuid(r, 7), BatchState: r.IsDBNull(8) ? null : r.GetString(8)),
            Page(limit, offset).Append(("ch", (object?)(normalized ?? ""))).ToArray());

        var result = new List<UnsettledClearingRow>(rows.Count);
        foreach (var row in rows)
        {
            if (policies.TryGetValue(row.Channel, out var pol) && pol.Enabled)
            {
                var fee = ComputeSettlementFee(row.Gross, pol.FeeBps, pol.FixedFee, pol.RoundingMode);
                result.Add(new(row.TenderId, row.SaleId, row.JournalId, row.Channel, row.Evidence, row.Day, row.Gross,
                    pol.RevisionId, row.Day.AddDays(pol.DelayDays), fee, checked(row.Gross - fee), row.BatchId, row.BatchState));
            }
            else
            {
                result.Add(new(row.TenderId, row.SaleId, row.JournalId, row.Channel, row.Evidence, row.Day, row.Gross,
                    null, null, null, null, row.BatchId, row.BatchState));
            }
        }
        return result;
    }

    public Task<ErpResult> PrepareMerchantSettlementAsync(PlatformWork w, PrepareMerchantSettlement c, CancellationToken ct)
    {
        MerchantSettlementEnabled(); Scope(w, "settle_document");
        Required(c.BatchId); Required(c.ExpectedPolicyRevisionId);
        if (c.SourceId != c.BatchId) throw new ArgumentException("Source-bound merchant settlement batch identity required");
        if (c.DepositDate == DateOnly.MinValue || c.DepositDate == DateOnly.MaxValue) throw new ArgumentException("Valid deposit date required");
        PositiveMoney(c.ActualDepositCentavos);
        if (c.ActualFeeCentavos < 0) throw new ArgumentOutOfRangeException(nameof(c.ActualFeeCentavos));
        if (c.TenderIds is null || c.TenderIds.Count is < 1 or > 500) throw new ArgumentException("1–500 confirmed clearing tenders required");
        var tenderIds = c.TenderIds.Select(Required).Distinct().OrderBy(x => x).ToArray();
        if (tenderIds.Length != c.TenderIds.Count) throw new ArgumentException("Duplicate tender identity in settlement batch");
        string? discrepancyReason = string.IsNullOrWhiteSpace(c.DiscrepancyReason) ? null : FinanceReason(c.DiscrepancyReason);
        c = c with
        {
            Channel = NormalizeSettlementChannel(c.Channel),
            StatementReference = FinanceReference(c.StatementReference),
            TenderIds = tenderIds,
            DiscrepancyReason = discrepancyReason
        };
        return Execute(w, "proc_merchant_settlement_prepare", c.SourceId, c, async s =>
        {
            var policy = await s.One("""
                SELECT p.revision_id,p.channel,p.clearing_account_id,p.settlement_account_id,p.fee_expense_account_id,
                  p.settlement_delay_days,p.fee_basis_points,p.fixed_fee_centavos,p.fee_rounding_mode,
                  p.variance_tolerance_centavos,p.enabled
                FROM erp_merchant_settlement_policy p
                WHERE p.branch_id=@branch AND p.channel=@ch AND p.revision_id=@rev
                  AND NOT EXISTS(SELECT 1 FROM erp_merchant_settlement_policy n WHERE n.branch_id=p.branch_id AND n.channel=p.channel AND n.prior_revision_id=p.revision_id)
                FOR SHARE
                """, r => new ActiveSettlementPolicy(
                    r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4),
                    r.GetInt32(5), r.GetInt32(6), r.GetInt64(7), r.GetString(8), r.GetInt64(9), r.GetBoolean(10)),
                ("ch", c.Channel), ("rev", c.ExpectedPolicyRevisionId));
            if (!policy.Enabled) throw new InvalidOperationException("Merchant settlement policy is disabled");
            if (await s.One("SELECT EXISTS(SELECT 1 FROM erp_merchant_settlement_batch WHERE branch_id=@branch AND channel=@ch AND statement_reference=@ref AND state<>'Rejected')",
                r => r.GetBoolean(0), ("ch", c.Channel), ("ref", c.StatementReference)))
                throw new InvalidOperationException("Statement reference already used by an active or posted batch");

            var items = new List<(ClearingCandidate Candidate, DateOnly ExpectedDate, long Fee, long Net)>(tenderIds.Length);
            long totalGross = 0, totalExpectedFee = 0, totalExpectedNet = 0;
            foreach (var tid in tenderIds)
            {
                var cand = await s.One("""
                    SELECT t.tender_id,t.sale_id,j.journal_id,t.channel,coalesce(t.evidence_reference,''),j.business_date,t.applied_centavos
                    FROM sales_tender t
                    JOIN erp_journal j ON j.branch_id=t.branch_id AND j.source_event_id=t.tender_id AND j.subject_id=t.sale_id
                      AND j.posting_type='tender_clearing' AND j.reversal_of IS NULL
                    WHERE t.branch_id=@branch AND t.tender_id=@tid AND t.kind='ManualClearing' AND t.state='Confirmed' AND t.channel=@ch
                    FOR UPDATE OF t,j
                    """, r => new ClearingCandidate(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetString(4), Day(r, 5), r.GetInt64(6)),
                    ("tid", tid), ("ch", c.Channel));
                if (c.DepositDate < cand.BusinessDate)
                    throw new ArgumentException("Deposit date cannot precede tender business date");
                if (await s.One("SELECT EXISTS(SELECT 1 FROM erp_journal WHERE branch_id=@branch AND reversal_of=@j) OR EXISTS(SELECT 1 FROM sales_reversal WHERE branch_id=@branch AND original_tender_id=@tid)",
                    r => r.GetBoolean(0), ("j", cand.JournalId), ("tid", tid)))
                    throw new InvalidOperationException("Reversed tender cannot be settled");
                if (await s.One("""
                    SELECT EXISTS(SELECT 1 FROM erp_merchant_settled_tender WHERE branch_id=@branch AND tender_id=@tid)
                      OR EXISTS(SELECT 1 FROM erp_merchant_settlement_item i JOIN erp_merchant_settlement_batch b ON b.branch_id=i.branch_id AND b.batch_id=i.batch_id
                                WHERE i.branch_id=@branch AND i.tender_id=@tid AND b.state<>'Rejected')
                    """, r => r.GetBoolean(0), ("tid", tid)))
                    throw new InvalidOperationException("Clearing tender already settled or in review");
                var journalLines = await Lines(s, cand.JournalId);
                if (!journalLines.Any(l => l.AccountId == policy.ClearingAccountId && l.DebitCentavos == cand.GrossCentavos))
                    throw new InvalidOperationException("Clearing tender posting account does not match settlement policy");
                long fee = ComputeSettlementFee(cand.GrossCentavos, policy.FeeBps, policy.FixedFee, policy.RoundingMode);
                long net = checked(cand.GrossCentavos - fee);
                totalGross = checked(totalGross + cand.GrossCentavos);
                totalExpectedFee = checked(totalExpectedFee + fee);
                totalExpectedNet = checked(totalExpectedNet + net);
                items.Add((cand, cand.BusinessDate.AddDays(policy.DelayDays), fee, net));
            }

            long variance = checked(c.ActualDepositCentavos - totalExpectedNet);
            bool unbalancedClearing = checked(c.ActualDepositCentavos + c.ActualFeeCentavos) != totalGross;
            bool exceedsTolerance = Math.Abs(variance) > policy.Tolerance;
            string state = (unbalancedClearing || exceedsTolerance) ? "DiscrepancyReview" : "PendingReview";
            if (state == "DiscrepancyReview" && c.DiscrepancyReason is null)
                throw new ArgumentException("Discrepancy reason required when deposit or fee diverges from expected settlement");

            await s.Changed("""
                INSERT INTO erp_merchant_settlement_batch(
                  branch_id,batch_id,channel,policy_revision_id,statement_reference,deposit_date,
                  gross_centavos,expected_fee_centavos,expected_net_centavos,actual_deposit_centavos,actual_fee_centavos,variance_centavos,
                  state,discrepancy_reason,prepared_by,source_id)
                VALUES(@branch,@batch,@ch,@pol,@ref,@day,@gross,@efee,@enet,@adep,@afee,@var,@state,NULLIF(@dreason,''),@actor,@source)
                """,
                ("batch", c.BatchId), ("ch", c.Channel), ("pol", policy.RevisionId), ("ref", c.StatementReference), ("day", c.DepositDate),
                ("gross", totalGross), ("efee", totalExpectedFee), ("enet", totalExpectedNet),
                ("adep", c.ActualDepositCentavos), ("afee", c.ActualFeeCentavos), ("var", variance),
                ("state", state), ("dreason", c.DiscrepancyReason ?? ""), ("actor", s.Actor), ("source", c.SourceId));

            foreach (var item in items)
            {
                await s.Changed("""
                    INSERT INTO erp_merchant_settlement_item(
                      branch_id,batch_id,tender_id,original_journal_id,tender_business_date,expected_settlement_date,
                      gross_centavos,expected_fee_centavos,expected_net_centavos)
                    VALUES(@branch,@batch,@tid,@j,@bday,@eday,@gross,@fee,@net)
                    """,
                    ("batch", c.BatchId), ("tid", item.Candidate.TenderId), ("j", item.Candidate.JournalId),
                    ("bday", item.Candidate.BusinessDate), ("eday", item.ExpectedDate),
                    ("gross", item.Candidate.GrossCentavos), ("fee", item.Fee), ("net", item.Net));
            }
            return Document();
        }, ct);
    }

    public Task<ErpResult> DecideMerchantSettlementAsync(PlatformWork w, DecideMerchantSettlement c, CancellationToken ct)
    {
        MerchantSettlementEnabled(); Scope(w, "approve_finance");
        Required(c.BatchId);
        if (c.SourceId == c.BatchId) throw new ArgumentException("Separate decision source identity required");
        c = c with { Reason = FinanceReason(c.Reason) };
        return Execute(w, "proc_merchant_settlement_decide", c.SourceId, c, async s =>
        {
            var batch = await s.One("""
                SELECT batch_id,channel,policy_revision_id,statement_reference,deposit_date,
                  gross_centavos,expected_fee_centavos,expected_net_centavos,actual_deposit_centavos,actual_fee_centavos,variance_centavos,
                  state,prepared_by
                FROM erp_merchant_settlement_batch
                WHERE branch_id=@branch AND batch_id=@batch FOR UPDATE
                """, r => new SettlementBatchHeader(
                    r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), Day(r, 4),
                    r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10),
                    r.GetString(11), r.GetGuid(12)), ("batch", c.BatchId));
            if (batch.State is not ("PendingReview" or "DiscrepancyReview"))
                throw new InvalidOperationException("Merchant settlement batch already decided");
            if (batch.PreparedBy == s.Actor)
                throw new UnauthorizedAccessException("Independent finance authorization required for merchant settlement");

            if (!c.Approve)
            {
                await s.Changed("""
                    UPDATE erp_merchant_settlement_batch
                    SET state='Rejected',approved_by=@actor,approval_source_id=@source,decision_reason=@reason,decided_at=now()
                    WHERE branch_id=@branch AND batch_id=@batch AND state IN ('PendingReview','DiscrepancyReview')
                    """, ("actor", s.Actor), ("source", c.SourceId), ("reason", c.Reason), ("batch", batch.BatchId));
                return Document();
            }

            if (checked(batch.ActualDeposit + batch.ActualFee) != batch.Gross)
                throw new InvalidOperationException("Unexplained clearing variance cannot be posted or automatically written off; reject and investigate");
            if (batch.State == "DiscrepancyReview" && !c.AllowFeeVariance)
                throw new InvalidOperationException("Explicit fee-variance authorization required to post a discrepancy review batch");

            var policy = await s.One("""
                SELECT revision_id,channel,clearing_account_id,settlement_account_id,fee_expense_account_id,
                  settlement_delay_days,fee_basis_points,fixed_fee_centavos,fee_rounding_mode,
                  variance_tolerance_centavos,enabled
                FROM erp_merchant_settlement_policy WHERE branch_id=@branch AND revision_id=@rev FOR SHARE
                """, r => new ActiveSettlementPolicy(
                    r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4),
                    r.GetInt32(5), r.GetInt32(6), r.GetInt64(7), r.GetString(8), r.GetInt64(9), r.GetBoolean(10)),
                ("rev", batch.PolicyRevisionId));

            var items = await s.Read(
                "SELECT tender_id,original_journal_id FROM erp_merchant_settlement_item WHERE branch_id=@branch AND batch_id=@batch ORDER BY tender_id FOR SHARE",
                r => (TenderId: r.GetGuid(0), JournalId: r.GetGuid(1)), ("batch", batch.BatchId));
            if (items.Count == 0) throw new InvalidOperationException("Settlement batch has no clearing items");

            foreach (var item in items)
            {
                if (await s.One("SELECT EXISTS(SELECT 1 FROM erp_journal WHERE branch_id=@branch AND reversal_of=@j) OR EXISTS(SELECT 1 FROM sales_reversal WHERE branch_id=@branch AND original_tender_id=@tid)",
                    r => r.GetBoolean(0), ("j", item.JournalId), ("tid", item.TenderId)))
                    throw new InvalidOperationException("Tender reversed while settlement was pending review");
            }

            var lines = new List<JournalLine> { new(policy.SettlementAccountId, batch.ActualDeposit, 0) };
            if (batch.ActualFee > 0) lines.Add(new(policy.FeeExpenseAccountId, batch.ActualFee, 0));
            lines.Add(new(policy.ClearingAccountId, 0, batch.Gross));

            var journalId = await Journal(s, c.SourceId, batch.BatchId, "merchant_settlement", batch.DepositDate, lines, null, null, null,
                $"Merchant settlement {batch.Channel} {batch.StatementReference}: {c.Reason}");

            await s.Changed("""
                UPDATE erp_merchant_settlement_batch
                SET state='Posted',approved_by=@actor,approval_source_id=@source,journal_id=@journal,decision_reason=@reason,decided_at=now()
                WHERE branch_id=@branch AND batch_id=@batch AND state IN ('PendingReview','DiscrepancyReview')
                """, ("actor", s.Actor), ("source", c.SourceId), ("journal", journalId), ("reason", c.Reason), ("batch", batch.BatchId));

            foreach (var item in items)
            {
                await s.Changed("INSERT INTO erp_merchant_settled_tender(branch_id,tender_id,batch_id,journal_id) VALUES(@branch,@tid,@batch,@journal)",
                    ("tid", item.TenderId), ("batch", batch.BatchId), ("journal", journalId));
            }
            return Document(journalId);
        }, ct);
    }

    public Task<List<MerchantSettlementBatchRow>> MerchantSettlementBatchesAsync(PlatformWork w, string? state, int limit, int offset, CancellationToken ct)
    {
        MerchantSettlementEnabled(); Scope(w, "finance_read");
        string filter = string.IsNullOrWhiteSpace(state) ? "" : state.Trim();
        if (filter is not ("" or "PendingReview" or "DiscrepancyReview" or "Posted" or "Rejected"))
            throw new ArgumentException("Invalid settlement batch state filter");
        return new Sql(w, ct).Read("""
            SELECT b.batch_id,b.channel,b.policy_revision_id,b.statement_reference,b.deposit_date,
              b.gross_centavos,b.expected_fee_centavos,b.expected_net_centavos,b.actual_deposit_centavos,b.actual_fee_centavos,b.variance_centavos,
              b.state,b.discrepancy_reason,b.prepared_by,b.approved_by,b.journal_id,b.decision_reason,
              (SELECT count(*)::int FROM erp_merchant_settlement_item i WHERE i.branch_id=b.branch_id AND i.batch_id=b.batch_id),
              b.created_at,b.decided_at
            FROM erp_merchant_settlement_batch b
            WHERE b.branch_id=@branch AND (@state='' OR b.state=@state)
            ORDER BY b.created_at DESC,b.batch_id DESC LIMIT @limit OFFSET @offset
            """, r => new MerchantSettlementBatchRow(
                r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), Day(r, 4),
                r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10),
                r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12), r.GetGuid(13), NullableGuid(r, 14),
                NullableGuid(r, 15), r.IsDBNull(16) ? null : r.GetString(16), r.GetInt32(17),
                new DateTimeOffset(r.GetDateTime(18), TimeSpan.Zero),
                r.IsDBNull(19) ? null : new DateTimeOffset(r.GetDateTime(19), TimeSpan.Zero)),
            Page(limit, offset).Append(("state", (object?)filter)).ToArray());
    }
}
