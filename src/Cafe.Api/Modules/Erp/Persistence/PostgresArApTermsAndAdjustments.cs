using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// R04-D24: Assisted AP/AR allocation, oldest-first suggestion, manual allocation, advances & unapplied reconciliation
public sealed record SuggestedAllocationLine(
    Guid DocumentId, long ExpectedVersion, DateOnly BusinessDate, DateOnly? EffectiveDueDate,
    long OutstandingCentavos, long SuggestedAmountCentavos);
public sealed record AllocationSuggestion(
    Guid PartyId, string Kind, long PaymentAmountCentavos, long SuggestedAllocatedCentavos,
    long UnappliedExcessCentavos, IReadOnlyList<SuggestedAllocationLine> Lines);

public sealed record ManualAllocationLine(Guid AllocationId, Guid DocumentId, long AmountCentavos, long ExpectedVersion);
public sealed record AllocateAssisted(
    Guid SourceId, Guid PartyId, string Kind, string Mode, long PaymentAmountCentavos, DateOnly ActualPaidDate,
    string Reference, string Reason, IReadOnlyList<ManualAllocationLine>? ManualLines = null,
    Guid? AdvanceId = null, Guid? SettlementAccountId = null, Guid? AdvanceAccountId = null);

public sealed record ApplyAdvanceToDocument(
    Guid SourceId, Guid ApplicationId, Guid AdvanceId, long ExpectedAdvanceVersion,
    Guid DocumentId, long ExpectedDocumentVersion, long AmountCentavos, DateOnly BusinessDate);

public sealed record PartyAdvanceRow(
    Guid AdvanceId, Guid PartyId, string? PartyName, string Kind, long OriginalCentavos, long RemainingCentavos,
    long Version, Guid SettlementAccountId, Guid AdvanceAccountId, Guid JournalId, DateOnly BusinessDate,
    string Reference, string Reason, DateTimeOffset CreatedAt);

// R04-D25: Customer & supplier credit terms, payment terms, grace periods, overdue standing & independent exceptions
public sealed record PublishPartyCreditTerms(
    Guid SourceId, Guid RevisionId, Guid PartyId, Guid? ExpectedRevisionId, string Role,
    long CreditLimitCentavos, int PaymentTermsDays, int GracePeriodDays, bool BlockOnOverdue, bool Enabled, string Reason);
public sealed record PartyCreditTermsRow(
    Guid RevisionId, Guid PartyId, string? PartyName, string Role, long CreditLimitCentavos,
    int PaymentTermsDays, int GracePeriodDays, bool BlockOnOverdue, bool Enabled, string Reason);

public sealed record ApproveOverdueException(
    Guid SourceId, Guid ExceptionId, Guid PartyId, Guid DocumentId, Guid RequestedBy, long MaxAmountCentavos, string Reason);

public sealed record PartyObligationRow(
    Guid PartyId, string PartyName, string Kind, long? CreditLimitCentavos, int? PaymentTermsDays,
    int? GracePeriodDays, bool BlockOnOverdue, long TotalOutstandingCentavos, long OverdueCentavos,
    long PastGraceOverdueCentavos, int OpenDocumentCount, int OverdueDocumentCount, bool BlockedForNewCredit);

// R04-D26: Controlled financial adjustments (bad-debt write-off, supplier credit note, negotiated settlement, balance correction)
public sealed record RequestBalanceAdjustment(
    Guid SourceId, Guid AdjustmentId, Guid DocumentId, string AdjustmentKind, long AmountCentavos,
    Guid OffsetAccountId, DateOnly BusinessDate, string Reason);
public sealed record DecideBalanceAdjustment(
    Guid SourceId, Guid AdjustmentId, long ExpectedDocumentVersion, bool Approve, string Reason);
public sealed record BalanceAdjustmentRow(
    Guid AdjustmentId, Guid DocumentId, Guid PartyId, string? PartyName, string DocumentKind, string AdjustmentKind,
    long AmountCentavos, Guid OffsetAccountId, DateOnly BusinessDate, string RequestReason, Guid RequestedBy,
    string State, Guid? ApprovedBy, Guid? JournalId, string? DecisionReason, DateTimeOffset CreatedAt);

public sealed partial class PostgresErpTransactions
{
    private static void ArApGovernanceEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Assisted AP/AR allocation, party credit terms and balance adjustments require development/qualification profile");
#endif
    }

    private static Guid DeterministicGuid(Guid seed, string tag, Guid item)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{seed:D}:{tag}:{item:D}"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static async Task<List<(Guid DocId, long Version, DateOnly BusinessDate, DateOnly? EffectiveDueDate, long Outstanding)>> LoadOpenDocumentsOldestFirst(
        Sql s, Guid partyId, string kind, bool forUpdate)
    {
        var role = kind == "AR" ? "Customer" : "Supplier";
        var lockSql = forUpdate ? " FOR UPDATE OF d" : "";
        return await s.Read($"""
            WITH terms AS (
              SELECT payment_terms_days
              FROM erp_party_credit_terms t
              WHERE t.branch_id=@branch AND t.party_id=@party AND t.role=@role AND t.enabled
                AND NOT EXISTS(SELECT 1 FROM erp_party_credit_terms n WHERE n.branch_id=t.branch_id AND n.party_id=t.party_id AND n.role=t.role AND n.prior_revision_id=t.revision_id)
              LIMIT 1
            )
            SELECT d.document_id, d.version, d.business_date,
              COALESCE(dd.due_date, CASE WHEN (SELECT payment_terms_days FROM terms) IS NOT NULL THEN (d.business_date + ((SELECT payment_terms_days FROM terms) * interval '1 day'))::date ELSE NULL END) AS effective_due,
              d.outstanding_centavos
            FROM erp_open_document d
            LEFT JOIN erp_document_due_date dd ON dd.branch_id=d.branch_id AND dd.document_id=d.document_id
              AND NOT EXISTS(SELECT 1 FROM erp_document_due_date n WHERE n.branch_id=dd.branch_id AND n.prior_revision_id=dd.revision_id)
            WHERE d.branch_id=@branch AND d.party_id=@party AND d.kind=@kind AND d.outstanding_centavos>0
            ORDER BY COALESCE(dd.due_date, CASE WHEN (SELECT payment_terms_days FROM terms) IS NOT NULL THEN (d.business_date + ((SELECT payment_terms_days FROM terms) * interval '1 day'))::date ELSE NULL END) ASC NULLS LAST,
                     d.business_date ASC, d.created_at ASC, d.document_id ASC{lockSql}
            """,
            r => (r.GetGuid(0), r.GetInt64(1), Day(r, 2), r.IsDBNull(3) ? (DateOnly?)null : Day(r, 3), r.GetInt64(4)),
            ("party", partyId), ("kind", kind), ("role", role));
    }

    public async Task<AllocationSuggestion> SuggestOldestFirstAllocationAsync(
        PlatformWork w, Guid partyId, string kind, long paymentAmountCentavos, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "finance_read");
        Required(partyId);
        if (kind is not ("AP" or "AR")) throw new ArgumentException("AP or AR required");
        PositiveMoney(paymentAmountCentavos);

        var s = new Sql(w, ct);
        await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@party AND active", r => r.GetGuid(0), ("party", partyId));
        var docs = await LoadOpenDocumentsOldestFirst(s, partyId, kind, forUpdate: false);
        var lines = new List<SuggestedAllocationLine>();
        long remaining = paymentAmountCentavos;
        long allocated = 0;
        foreach (var d in docs)
        {
            if (remaining <= 0) break;
            long apply = Math.Min(remaining, d.Outstanding);
            lines.Add(new SuggestedAllocationLine(d.DocId, d.Version, d.BusinessDate, d.EffectiveDueDate, d.Outstanding, apply));
            remaining -= apply;
            allocated += apply;
        }
        return new AllocationSuggestion(partyId, kind, paymentAmountCentavos, allocated, remaining, lines);
    }

    public Task<ErpResult> AllocateAssistedAsync(PlatformWork w, AllocateAssisted c, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "settle_document");
        Required(c.PartyId);
        PositiveMoney(c.PaymentAmountCentavos);
        if (c.Kind is not ("AP" or "AR")) throw new ArgumentException("AP or AR required");
        if (c.Mode is not ("OldestFirst" or "Manual")) throw new ArgumentException("Mode must be OldestFirst or Manual");
        if (c.ActualPaidDate == DateOnly.MinValue || c.ActualPaidDate == DateOnly.MaxValue) throw new ArgumentException("Valid paid date required");
        c = c with { Reference = FinanceReference(c.Reference), Reason = FinanceReason(c.Reason) };

        if (c.Mode == "Manual")
        {
            var ml = c.ManualLines ?? Array.Empty<ManualAllocationLine>();
            if (ml.Any(x => x is null || x.AmountCentavos <= 0 || x.ExpectedVersion < 0))
                throw new ArgumentException("Manual allocation lines must have positive amounts and valid versions");
            if (ml.Select(x => x.DocumentId).Distinct().Count() != ml.Count || ml.Select(x => x.AllocationId).Distinct().Count() != ml.Count)
                throw new ArgumentException("Duplicate document or allocation identity in manual lines");
            foreach (var l in ml) { Required(l.AllocationId); Required(l.DocumentId); }
            long manualSum = 0;
            foreach (var l in ml) manualSum = checked(manualSum + l.AmountCentavos);
            if (manualSum > c.PaymentAmountCentavos)
                throw new ArgumentException("Manual allocation lines cannot exceed payment amount");
            c = c with { ManualLines = ml.OrderBy(x => x.DocumentId).ToArray() };
        }

        return Execute(w, "proc_allocate_assisted", c.SourceId, c, async s =>
        {
            var partyCol = c.Kind == "AR" ? "customer" : "supplier";
            await s.One($"SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@party AND {partyCol} AND active FOR SHARE",
                r => r.GetGuid(0), ("party", c.PartyId));

            var settlementKind = c.Kind == "AR" ? SettlementKind.ReceivableCollection : SettlementKind.PayablePayment;
            var toAllocate = new List<ManualAllocationLine>();
            if (c.Mode == "OldestFirst")
            {
                var docs = await LoadOpenDocumentsOldestFirst(s, c.PartyId, c.Kind, forUpdate: true);
                long rem = c.PaymentAmountCentavos;
                foreach (var d in docs)
                {
                    if (rem <= 0) break;
                    long apply = Math.Min(rem, d.Outstanding);
                    toAllocate.Add(new ManualAllocationLine(DeterministicGuid(c.SourceId, "alloc", d.DocId), d.DocId, apply, d.Version));
                    rem -= apply;
                }
            }
            else if (c.ManualLines is not null)
            {
                toAllocate.AddRange(c.ManualLines);
            }

            long allocatedTotal = 0;
            Guid? lastJournal = null;
            foreach (var line in toAllocate)
            {
                var allocRes = await AllocateAsync(w, new AllocateSettlement(
                    line.AllocationId, line.AllocationId, line.DocumentId, c.PartyId,
                    settlementKind, line.AmountCentavos, line.ExpectedVersion, c.ActualPaidDate), ct);
                allocatedTotal = checked(allocatedTotal + line.AmountCentavos);
                lastJournal = allocRes.JournalId;
            }

            long excess = checked(c.PaymentAmountCentavos - allocatedTotal);
            if (excess > 0)
            {
                if (c.AdvanceId is not Guid advId || advId == Guid.Empty)
                    throw new ArgumentException("AdvanceId is required when payment includes an advance or unapplied balance");
                if (c.AdvanceAccountId is not Guid advAcc || advAcc == Guid.Empty)
                    throw new ArgumentException("AdvanceAccountId is required to record an advance or unapplied balance");
                Guid settleAcc;
                if (c.SettlementAccountId is Guid sa && sa != Guid.Empty)
                {
                    settleAcc = sa;
                }
                else
                {
                    var map = await Mapped(s, c.Kind == "AR" ? "ar_collection" : "ap_payment");
                    settleAcc = c.Kind == "AR" ? map.Debit : map.Credit;
                }
                if (settleAcc == advAcc) throw new ArgumentException("Settlement and advance control accounts must differ");

                var advLines = c.Kind == "AR"
                    ? new[] { new JournalLine(settleAcc, excess, 0), new JournalLine(advAcc, 0, excess) }
                    : new[] { new JournalLine(advAcc, excess, 0), new JournalLine(settleAcc, 0, excess) };
                var advPosting = c.Kind == "AR" ? "customer_advance" : "supplier_advance";
                var advJournal = await Journal(s, DeterministicGuid(c.SourceId, "advj", advId), advId, advPosting, c.ActualPaidDate, advLines, reason: $"Unapplied advance ({c.Reference}): {c.Reason}");
                await s.Changed("""
                    INSERT INTO erp_party_advance(branch_id,advance_id,party_id,kind,original_centavos,remaining_centavos,version,settlement_account_id,advance_account_id,journal_id,business_date,reference,reason,actor,source_id)
                    VALUES(@branch,@id,@party,@kind,@amt,@amt,0,@settle,@adv,@j,@day,@ref,@reason,@actor,@source)
                    """,
                    ("id", advId), ("party", c.PartyId), ("kind", c.Kind), ("amt", excess),
                    ("settle", settleAcc), ("adv", advAcc), ("j", advJournal), ("day", c.ActualPaidDate),
                    ("ref", c.Reference), ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));
                lastJournal = advJournal;
            }

            return Document(lastJournal);
        }, ct);
    }

    public Task<ErpResult> ApplyAdvanceToDocumentAsync(PlatformWork w, ApplyAdvanceToDocument c, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "settle_document");
        Required(c.ApplicationId); Required(c.AdvanceId); Required(c.DocumentId);
        Version(c.ExpectedAdvanceVersion); Version(c.ExpectedDocumentVersion);
        PositiveMoney(c.AmountCentavos);
        if (c.BusinessDate == DateOnly.MinValue || c.BusinessDate == DateOnly.MaxValue) throw new ArgumentException("Valid business date required");

        return Execute(w, "proc_apply_advance", c.SourceId, c, async s =>
        {
            var adv = await s.One("""
                SELECT party_id, kind, remaining_centavos, version, advance_account_id
                FROM erp_party_advance WHERE branch_id=@branch AND advance_id=@id FOR UPDATE
                """,
                r => (Party: r.GetGuid(0), Kind: r.GetString(1), Remaining: r.GetInt64(2), Version: r.GetInt64(3), AdvanceAccount: r.GetGuid(4)),
                ("id", c.AdvanceId));
            if (adv.Version != c.ExpectedAdvanceVersion) throw new InvalidOperationException("Party advance version conflict");
            if (adv.Remaining < c.AmountCentavos) throw new InvalidOperationException("Insufficient unapplied advance balance");

            var doc = await s.One("""
                SELECT party_id, kind, outstanding_centavos, version, principal_centavos, journal_id, source_id
                FROM erp_open_document WHERE branch_id=@branch AND document_id=@id FOR UPDATE
                """,
                r => new OpenDocument(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetGuid(5), r.GetGuid(6)),
                ("id", c.DocumentId));
            if (doc.Kind != adv.Kind || doc.Party != adv.Party) throw new InvalidOperationException("Advance party or document kind mismatch");
            if (doc.Version != c.ExpectedDocumentVersion) throw new InvalidOperationException("Open document version conflict");
            var newDocRemaining = ProcurementRules.OutstandingAfterAllocation(s.Branch, s.Branch, doc.Party, adv.Party, doc.Outstanding, c.AmountCentavos);

            var origMap = await Mapped(s, doc.Kind == "AP" ? "ap_invoice" : "ar_invoice");
            var controlAcc = doc.Kind == "AP" ? origMap.Credit : origMap.Debit;
            if (controlAcc == adv.AdvanceAccount) throw new InvalidOperationException("Advance account cannot equal document control account");
            var lines = doc.Kind == "AR"
                ? new[] { new JournalLine(adv.AdvanceAccount, c.AmountCentavos, 0), new JournalLine(controlAcc, 0, c.AmountCentavos) }
                : new[] { new JournalLine(controlAcc, c.AmountCentavos, 0), new JournalLine(adv.AdvanceAccount, 0, c.AmountCentavos) };
            var journal = await Journal(s, c.SourceId, c.ApplicationId, "advance_application", c.BusinessDate, lines, reason: $"Apply {doc.Kind} advance {c.AdvanceId:D} to document {c.DocumentId:D}");

            await s.Changed("""
                INSERT INTO erp_advance_application(branch_id,application_id,advance_id,document_id,party_id,kind,amount_centavos,journal_id,business_date,actor,source_id)
                VALUES(@branch,@app,@adv,@doc,@party,@kind,@amt,@j,@day,@actor,@source)
                """,
                ("app", c.ApplicationId), ("adv", c.AdvanceId), ("doc", c.DocumentId), ("party", doc.Party),
                ("kind", doc.Kind), ("amt", c.AmountCentavos), ("j", journal), ("day", c.BusinessDate),
                ("actor", s.Actor), ("source", c.SourceId));

            await s.Changed("UPDATE erp_party_advance SET remaining_centavos=@rem, version=version+1 WHERE branch_id=@branch AND advance_id=@id AND version=@ver",
                ("rem", checked(adv.Remaining - c.AmountCentavos)), ("id", c.AdvanceId), ("ver", c.ExpectedAdvanceVersion));
            await s.Changed("UPDATE erp_open_document SET outstanding_centavos=@rem, version=version+1 WHERE branch_id=@branch AND document_id=@id AND version=@ver",
                ("rem", newDocRemaining), ("id", c.DocumentId), ("ver", c.ExpectedDocumentVersion));
            return Document(journal);
        }, ct);
    }

    public Task<List<PartyAdvanceRow>> PartyAdvancesAsync(PlatformWork w, Guid? partyId, string? kind, int limit, int offset, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "finance_read");
        if (kind is not null && kind is not ("AP" or "AR")) throw new ArgumentException("Kind must be AP or AR");
        var args = Page(limit, offset).Concat(new (string, object?)[]
        {
            ("party", partyId),
            ("kind", kind ?? "")
        }).ToArray();
        return new Sql(w, ct).Read("""
            SELECT a.advance_id, a.party_id, p.name, a.kind, a.original_centavos, a.remaining_centavos, a.version,
              a.settlement_account_id, a.advance_account_id, a.journal_id, a.business_date, a.reference, a.reason, a.created_at
            FROM erp_party_advance a
            LEFT JOIN erp_party p ON p.branch_id=a.branch_id AND p.party_id=a.party_id
            WHERE a.branch_id=@branch
              AND (@party IS NULL OR a.party_id=@party)
              AND (NULLIF(@kind,'') IS NULL OR a.kind=@kind)
            ORDER BY a.created_at DESC, a.advance_id LIMIT @limit OFFSET @offset
            """,
            r => new PartyAdvanceRow(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3),
                r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetGuid(7), r.GetGuid(8), r.GetGuid(9),
                Day(r, 10), r.GetString(11), r.GetString(12), new DateTimeOffset(r.GetDateTime(13), TimeSpan.Zero)),
            args);
    }

    // R04-D25: Party credit terms, payment terms, grace period, overdue standing & independent exception
    public Task<ErpResult> PublishPartyCreditTermsAsync(PlatformWork w, PublishPartyCreditTerms c, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "approve_finance");
        Required(c.RevisionId); Required(c.PartyId);
        if (c.SourceId != c.RevisionId) throw new ArgumentException("Source-bound credit terms revision required");
        if (c.Role is not ("Customer" or "Supplier")) throw new ArgumentException("Role must be Customer or Supplier");
        if (c.CreditLimitCentavos < 0) throw new ArgumentException("Credit limit cannot be negative");
        if (c.PaymentTermsDays is < 0 or > 365) throw new ArgumentException("Payment terms must be 0–365 days");
        if (c.GracePeriodDays is < 0 or > 90) throw new ArgumentException("Grace period must be 0–90 days");
        c = c with { Reason = Label(c.Reason) };

        return Execute(w, "proc_party_credit_terms", c.SourceId, c, async s =>
        {
            var col = c.Role == "Customer" ? "customer" : "supplier";
            await s.One($"SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@party AND {col} AND active FOR SHARE",
                r => r.GetGuid(0), ("party", c.PartyId));
            var prior = await s.Read("""
                SELECT revision_id FROM erp_party_credit_terms p
                WHERE p.branch_id=@branch AND p.party_id=@party AND p.role=@role
                  AND NOT EXISTS(SELECT 1 FROM erp_party_credit_terms n WHERE n.branch_id=p.branch_id AND n.party_id=p.party_id AND n.role=p.role AND n.prior_revision_id=p.revision_id)
                """, r => r.GetGuid(0), ("party", c.PartyId), ("role", c.Role));
            if (prior.Count > 1 || (prior.Count == 0 ? (Guid?)null : prior[0]) != c.ExpectedRevisionId)
                throw new InvalidOperationException("Party credit terms revision changed");

            await s.Changed("""
                INSERT INTO erp_party_credit_terms(branch_id,revision_id,party_id,prior_revision_id,role,credit_limit_centavos,payment_terms_days,grace_period_days,block_on_overdue,enabled,reason,source_id,actor)
                VALUES(@branch,@rev,@party,@prior,@role,@limit,@terms,@grace,@block,@enabled,@reason,@source,@actor)
                """,
                ("rev", c.RevisionId), ("party", c.PartyId), ("prior", c.ExpectedRevisionId), ("role", c.Role),
                ("limit", c.CreditLimitCentavos), ("terms", c.PaymentTermsDays), ("grace", c.GracePeriodDays),
                ("block", c.BlockOnOverdue), ("enabled", c.Enabled), ("reason", c.Reason), ("source", c.SourceId), ("actor", s.Actor));
            return Document();
        }, ct);
    }

    public Task<List<PartyCreditTermsRow>> PartyCreditTermsAsync(PlatformWork w, Guid? partyId, int limit, int offset, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "finance_read");
        var args = Page(limit, offset).Concat(new (string, object?)[] { ("party", partyId) }).ToArray();
        return new Sql(w, ct).Read("""
            SELECT t.revision_id, t.party_id, p.name, t.role, t.credit_limit_centavos, t.payment_terms_days,
              t.grace_period_days, t.block_on_overdue, t.enabled, t.reason
            FROM erp_party_credit_terms t
            LEFT JOIN erp_party p ON p.branch_id=t.branch_id AND p.party_id=t.party_id
            WHERE t.branch_id=@branch
              AND (@party IS NULL OR t.party_id=@party)
              AND NOT EXISTS(SELECT 1 FROM erp_party_credit_terms n WHERE n.branch_id=t.branch_id AND n.party_id=t.party_id AND n.role=t.role AND n.prior_revision_id=t.revision_id)
            ORDER BY p.name, t.role LIMIT @limit OFFSET @offset
            """,
            r => new PartyCreditTermsRow(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3),
                r.GetInt64(4), r.GetInt32(5), r.GetInt32(6), r.GetBoolean(7), r.GetBoolean(8), r.GetString(9)), args);
    }

    public Task<ErpResult> ApproveOverdueExceptionAsync(PlatformWork w, ApproveOverdueException c, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "approve_finance");
        Required(c.ExceptionId); Required(c.PartyId); Required(c.DocumentId); Required(c.RequestedBy);
        PositiveMoney(c.MaxAmountCentavos);
        if (c.SourceId != c.ExceptionId) throw new ArgumentException("Source-bound overdue exception approval required");
        if (c.RequestedBy == w.Scope.ActorId) throw new UnauthorizedAccessException("Independent manager approval required for overdue exception");
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_overdue_exception", c.SourceId, c, async s =>
        {
            await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@party AND customer AND active FOR SHARE",
                r => r.GetGuid(0), ("party", c.PartyId));
            await s.One("SELECT \"ActorId\" FROM branch_members WHERE \"BranchId\"=@branch AND \"ActorId\"=@req AND \"Enabled\" FOR SHARE",
                r => r.GetGuid(0), ("req", c.RequestedBy));
            await s.Changed("""
                INSERT INTO erp_overdue_exception_approval(branch_id,exception_id,party_id,document_id,requested_by,approved_by,max_amount_centavos,reason,source_id)
                VALUES(@branch,@id,@party,@doc,@req,@actor,@max,@reason,@source)
                """,
                ("id", c.ExceptionId), ("party", c.PartyId), ("doc", c.DocumentId), ("req", c.RequestedBy),
                ("actor", s.Actor), ("max", c.MaxAmountCentavos), ("reason", c.Reason), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    public Task<List<PartyObligationRow>> PartyObligationsAsync(
        PlatformWork w, string kind, DateOnly asOf, Guid? partyId, int limit, int offset, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "finance_read");
        if (kind is not ("AP" or "AR")) throw new ArgumentException("AP or AR required");
        if (asOf == DateOnly.MinValue || asOf == DateOnly.MaxValue) throw new ArgumentException("Valid as-of date required");
        var role = kind == "AR" ? "Customer" : "Supplier";
        var partyCol = kind == "AR" ? "p.customer" : "p.supplier";
        var args = Page(limit, offset).Concat(new (string, object?)[]
        {
            ("kind", kind), ("role", role), ("day", asOf), ("party", partyId)
        }).ToArray();
        return new Sql(w, ct).Read($"""
            WITH active_terms AS (
              SELECT t.party_id, t.credit_limit_centavos, t.payment_terms_days, t.grace_period_days, t.block_on_overdue
              FROM erp_party_credit_terms t
              WHERE t.branch_id=@branch AND t.role=@role AND t.enabled
                AND NOT EXISTS(SELECT 1 FROM erp_party_credit_terms n WHERE n.branch_id=t.branch_id AND n.party_id=t.party_id AND n.role=t.role AND n.prior_revision_id=t.revision_id)
            ),
            docs AS (
              SELECT d.party_id, d.outstanding_centavos,
                COALESCE(dd.due_date, CASE WHEN at.payment_terms_days IS NOT NULL THEN (d.business_date + (at.payment_terms_days * interval '1 day'))::date ELSE NULL END) AS eff_due,
                COALESCE(at.grace_period_days, 0) AS grace_days
              FROM erp_open_document d
              LEFT JOIN active_terms at ON at.party_id=d.party_id
              LEFT JOIN erp_document_due_date dd ON dd.branch_id=d.branch_id AND dd.document_id=d.document_id
                AND NOT EXISTS(SELECT 1 FROM erp_document_due_date n WHERE n.branch_id=dd.branch_id AND n.prior_revision_id=dd.revision_id)
              WHERE d.branch_id=@branch AND d.kind=@kind AND d.outstanding_centavos>0
            )
            SELECT p.party_id, p.name, @kind,
              at.credit_limit_centavos, at.payment_terms_days, at.grace_period_days, COALESCE(at.block_on_overdue, false),
              COALESCE(sum(docs.outstanding_centavos),0)::bigint AS total_out,
              COALESCE(sum(docs.outstanding_centavos) FILTER (WHERE docs.eff_due IS NOT NULL AND @day > docs.eff_due), 0)::bigint AS overdue_amt,
              COALESCE(sum(docs.outstanding_centavos) FILTER (WHERE docs.eff_due IS NOT NULL AND @day > (docs.eff_due + (docs.grace_days * interval '1 day'))::date), 0)::bigint AS past_grace_amt,
              count(docs.party_id)::int AS open_cnt,
              count(docs.party_id) FILTER (WHERE docs.eff_due IS NOT NULL AND @day > docs.eff_due)::int AS overdue_cnt
            FROM erp_party p
            LEFT JOIN active_terms at ON at.party_id=p.party_id
            LEFT JOIN docs ON docs.party_id=p.party_id
            WHERE p.branch_id=@branch AND {partyCol} AND p.active
              AND (@party IS NULL OR p.party_id=@party)
            GROUP BY p.party_id, p.name, at.credit_limit_centavos, at.payment_terms_days, at.grace_period_days, at.block_on_overdue
            ORDER BY past_grace_amt DESC, overdue_amt DESC, total_out DESC, p.name ASC
            LIMIT @limit OFFSET @offset
            """,
            r =>
            {
                bool block = r.GetBoolean(6);
                long pastGrace = r.GetInt64(9);
                return new PartyObligationRow(
                    r.GetGuid(0), r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt64(3),
                    r.IsDBNull(4) ? null : r.GetInt32(4),
                    r.IsDBNull(5) ? null : r.GetInt32(5),
                    block, r.GetInt64(7), r.GetInt64(8), pastGrace,
                    r.GetInt32(10), r.GetInt32(11),
                    kind == "AR" && block && pastGrace > 0);
            }, args);
    }

    private static async Task<Guid?> CheckCustomerTermsAndOverdue(
        Sql s, Guid customerId, Guid documentId, Guid requesterId, long amountCentavos, DateOnly businessDate)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var terms = await s.Read("""
            SELECT credit_limit_centavos, payment_terms_days, grace_period_days, block_on_overdue
            FROM erp_party_credit_terms t
            WHERE t.branch_id=@branch AND t.party_id=@party AND t.role='Customer' AND t.enabled
              AND NOT EXISTS(SELECT 1 FROM erp_party_credit_terms n WHERE n.branch_id=t.branch_id AND n.party_id=t.party_id AND n.role=t.role AND n.prior_revision_id=t.revision_id)
            FOR SHARE
            """,
            r => (Limit: r.GetInt64(0), TermsDays: r.GetInt32(1), GraceDays: r.GetInt32(2), BlockOverdue: r.GetBoolean(3)),
            ("party", customerId));
        if (terms.Count == 0) return null;
        var t = terms[0];

        var outstanding = await s.One("SELECT COALESCE(sum(outstanding_centavos),0) FROM erp_open_document WHERE branch_id=@branch AND party_id=@party AND kind='AR'",
            r => r.GetDecimal(0), ("party", customerId));
        bool exceedsCustomerLimit = t.Limit > 0 && outstanding + amountCentavos > t.Limit;

        var pastGraceCount = t.BlockOverdue
            ? await s.One("""
                SELECT count(*)
                FROM erp_open_document d
                LEFT JOIN erp_document_due_date dd ON dd.branch_id=d.branch_id AND dd.document_id=d.document_id
                  AND NOT EXISTS(SELECT 1 FROM erp_document_due_date n WHERE n.branch_id=dd.branch_id AND n.prior_revision_id=dd.revision_id)
                WHERE d.branch_id=@branch AND d.party_id=@party AND d.kind='AR' AND d.outstanding_centavos>0
                  AND @day > (COALESCE(dd.due_date, (d.business_date + (@terms * interval '1 day'))::date) + (@grace * interval '1 day'))::date
                """, r => r.GetInt64(0), ("party", customerId), ("day", businessDate), ("terms", t.TermsDays), ("grace", t.GraceDays))
            : 0L;

        if (!exceedsCustomerLimit && pastGraceCount == 0) return null;

        var exceptions = await s.Read("""
            SELECT e.exception_id, e.max_amount_centavos, e.approved_by
            FROM erp_overdue_exception_approval e
            WHERE e.branch_id=@branch AND e.party_id=@party AND e.document_id=@doc AND e.requested_by=@req AND e.approved_by<>@req
              AND NOT EXISTS(SELECT 1 FROM erp_overdue_exception_use u WHERE u.branch_id=e.branch_id AND u.exception_id=e.exception_id)
            FOR UPDATE
            """,
            r => (Id: r.GetGuid(0), MaxAmt: r.GetInt64(1), ApprovedBy: r.GetGuid(2)),
            ("party", customerId), ("doc", documentId), ("req", requesterId));

        if (exceptions.Count == 1 && exceptions[0].MaxAmt >= amountCentavos)
            return exceptions[0].Id;

        if (pastGraceCount > 0)
            throw new InvalidOperationException("Customer has overdue AR obligations past grace period; independent manager exception required");
        throw new InvalidOperationException("Customer-specific credit limit exceeded; independent manager exception required");
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    // R04-D26: Controlled financial adjustments
    public Task<ErpResult> RequestBalanceAdjustmentAsync(PlatformWork w, RequestBalanceAdjustment c, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "settle_document");
        Required(c.AdjustmentId); Required(c.DocumentId); Required(c.OffsetAccountId);
        PositiveMoney(c.AmountCentavos);
        if (c.AdjustmentKind is not ("BadDebtWriteOff" or "SupplierCreditNote" or "NegotiatedSettlement" or "BalanceCorrection"))
            throw new ArgumentException("Valid adjustment kind required");
        if (c.BusinessDate == DateOnly.MinValue || c.BusinessDate == DateOnly.MaxValue) throw new ArgumentException("Valid business date required");
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_balance_adj_request", c.SourceId, c, async s =>
        {
            var doc = await s.One("SELECT party_id, kind, outstanding_centavos FROM erp_open_document WHERE branch_id=@branch AND document_id=@id FOR SHARE",
                r => (Party: r.GetGuid(0), Kind: r.GetString(1), Outstanding: r.GetInt64(2)), ("id", c.DocumentId));
            if (c.AdjustmentKind == "BadDebtWriteOff" && doc.Kind != "AR")
                throw new ArgumentException("Bad-debt write-off applies only to AR documents");
            if (c.AdjustmentKind == "SupplierCreditNote" && doc.Kind != "AP")
                throw new ArgumentException("Supplier credit note applies only to AP documents");
            if (c.AmountCentavos > doc.Outstanding)
                throw new InvalidOperationException("Adjustment amount exceeds document outstanding balance");

            var offset = await s.One("SELECT classification, control_mapping FROM erp_account WHERE branch_id=@branch AND account_id=@acc AND active FOR SHARE",
                r => (Classification: r.GetString(0), Control: r.IsDBNull(1) ? "" : r.GetString(1)), ("acc", c.OffsetAccountId));
            var map = await Mapped(s, doc.Kind == "AP" ? "ap_invoice" : "ar_invoice");
            var controlAcc = doc.Kind == "AP" ? map.Credit : map.Debit;
            if (c.OffsetAccountId == controlAcc)
                throw new ArgumentException("Adjustment offset account cannot equal document control account");
            if (offset.Control is "cash_drawer" or "treasury_cash" or "bank_settlement" or "merchant_clearing" or "accounts_receivable" or "accounts_payable")
                throw new ArgumentException($"Non-cash balance adjustment cannot use control/cash account ({offset.Control}) as offset");
            if (c.AdjustmentKind == "BadDebtWriteOff" && offset.Classification != "expense")
                throw new ArgumentException("Bad-debt write-off offset account must be an expense account");
            if (c.AdjustmentKind == "SupplierCreditNote" && offset.Classification is not ("expense" or "asset" or "income"))
                throw new ArgumentException("Supplier credit note offset account must be an expense, asset, or income account");
            if (c.AdjustmentKind == "NegotiatedSettlement" && offset.Classification is not ("expense" or "income"))
                throw new ArgumentException("Negotiated settlement offset account must be an expense or income account");
            await s.One("SELECT period_id FROM erp_period WHERE branch_id=@branch AND @day BETWEEN start_date AND end_date AND NOT locked FOR SHARE",
                r => r.GetGuid(0), ("day", c.BusinessDate));

            await s.Changed("""
                INSERT INTO erp_balance_adjustment_request(branch_id,adjustment_id,document_id,party_id,document_kind,adjustment_kind,amount_centavos,offset_account_id,business_date,reason,requested_by,source_id)
                VALUES(@branch,@id,@doc,@party,@dkind,@akind,@amt,@acc,@day,@reason,@actor,@source)
                """,
                ("id", c.AdjustmentId), ("doc", c.DocumentId), ("party", doc.Party), ("dkind", doc.Kind),
                ("akind", c.AdjustmentKind), ("amt", c.AmountCentavos), ("acc", c.OffsetAccountId),
                ("day", c.BusinessDate), ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    public Task<ErpResult> DecideBalanceAdjustmentAsync(PlatformWork w, DecideBalanceAdjustment c, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "approve_finance");
        Required(c.AdjustmentId);
        Version(c.ExpectedDocumentVersion);
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_balance_adj_decide", c.SourceId, c, async s =>
        {
            var req = await s.One("""
                SELECT document_id, party_id, document_kind, adjustment_kind, amount_centavos, offset_account_id, business_date, reason, requested_by
                FROM erp_balance_adjustment_request WHERE branch_id=@branch AND adjustment_id=@id FOR UPDATE
                """,
                r => (DocId: r.GetGuid(0), PartyId: r.GetGuid(1), DocKind: r.GetString(2), AdjKind: r.GetString(3),
                    Amount: r.GetInt64(4), OffsetAcc: r.GetGuid(5), Day: Day(r, 6), ReqReason: r.GetString(7), RequestedBy: r.GetGuid(8)),
                ("id", c.AdjustmentId));
            if (req.RequestedBy == s.Actor)
                throw new UnauthorizedAccessException("Independent approver required for balance adjustment");
            if (await s.One("SELECT EXISTS(SELECT 1 FROM erp_balance_adjustment_decision WHERE branch_id=@branch AND adjustment_id=@id)", r => r.GetBoolean(0), ("id", c.AdjustmentId)))
                throw new InvalidOperationException("Balance adjustment already decided");

            Guid? journalId = null;
            if (c.Approve)
            {
                var doc = await s.One("SELECT outstanding_centavos, version FROM erp_open_document WHERE branch_id=@branch AND document_id=@id FOR UPDATE",
                    r => (Outstanding: r.GetInt64(0), Version: r.GetInt64(1)), ("id", req.DocId));
                if (doc.Version != c.ExpectedDocumentVersion)
                    throw new InvalidOperationException("Open document version conflict");
                if (req.Amount > doc.Outstanding)
                    throw new InvalidOperationException("Document outstanding balance is now less than requested adjustment");

                var origMap = await Mapped(s, req.DocKind == "AP" ? "ap_invoice" : "ar_invoice");
                var controlAcc = req.DocKind == "AP" ? origMap.Credit : origMap.Debit;
                var lines = req.DocKind == "AR"
                    ? new[] { new JournalLine(req.OffsetAcc, req.Amount, 0), new JournalLine(controlAcc, 0, req.Amount) }
                    : new[] { new JournalLine(controlAcc, req.Amount, 0), new JournalLine(req.OffsetAcc, 0, req.Amount) };
                var postingType = req.AdjKind switch
                {
                    "BadDebtWriteOff" => "ar_bad_debt_writeoff",
                    "SupplierCreditNote" => "ap_supplier_credit_note",
                    "NegotiatedSettlement" => req.DocKind == "AR" ? "ar_negotiated_settlement" : "ap_negotiated_settlement",
                    _ => req.DocKind == "AR" ? "ar_balance_correction" : "ap_balance_correction"
                };
                // Dual custody is enforced by erp_balance_adjustment_decision trigger (approved_by <> requested_by).
                journalId = await Journal(s, c.SourceId, c.AdjustmentId, postingType, req.Day, lines, reason: $"{req.AdjKind}: {req.ReqReason} | Approval: {c.Reason}");

                await s.Changed("UPDATE erp_open_document SET outstanding_centavos=@rem, version=version+1 WHERE branch_id=@branch AND document_id=@id AND version=@ver",
                    ("rem", checked(doc.Outstanding - req.Amount)), ("id", req.DocId), ("ver", c.ExpectedDocumentVersion));
            }

            await s.Changed("""
                INSERT INTO erp_balance_adjustment_decision(branch_id,adjustment_id,approved,journal_id,reason,approved_by,source_id)
                VALUES(@branch,@id,@approved,@j,@reason,@actor,@source)
                """,
                ("id", c.AdjustmentId), ("approved", c.Approve), ("j", journalId), ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));
            return Document(journalId);
        }, ct);
    }

    public Task<List<BalanceAdjustmentRow>> BalanceAdjustmentsAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        ArApGovernanceEnabled();
        Scope(w, "finance_read");
        return new Sql(w, ct).Read("""
            SELECT r.adjustment_id, r.document_id, r.party_id, p.name, r.document_kind, r.adjustment_kind,
              r.amount_centavos, r.offset_account_id, r.business_date, r.reason, r.requested_by,
              CASE WHEN d.adjustment_id IS NULL THEN 'Pending' WHEN d.approved THEN 'Approved' ELSE 'Rejected' END,
              d.approved_by, d.journal_id, d.reason, r.created_at
            FROM erp_balance_adjustment_request r
            LEFT JOIN erp_party p ON p.branch_id=r.branch_id AND p.party_id=r.party_id
            LEFT JOIN erp_balance_adjustment_decision d ON d.branch_id=r.branch_id AND d.adjustment_id=r.adjustment_id
            WHERE r.branch_id=@branch
            ORDER BY r.created_at DESC, r.adjustment_id LIMIT @limit OFFSET @offset
            """,
            r => new BalanceAdjustmentRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetGuid(7), Day(r, 8), r.GetString(9), r.GetGuid(10),
                r.GetString(11), NullableGuid(r, 12), NullableGuid(r, 13), r.IsDBNull(14) ? null : r.GetString(14),
                new DateTimeOffset(r.GetDateTime(15), TimeSpan.Zero)),
            Page(limit, offset));
    }
}
