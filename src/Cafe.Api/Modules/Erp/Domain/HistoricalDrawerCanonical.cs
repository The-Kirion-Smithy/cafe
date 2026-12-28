using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Cafe.Api.Modules.Erp;

public enum HistoricalDrawerKind { CashIn = 1, CashOut, Drop, Expense }
public enum HistoricalMappingProofKind { ContemporaneousSnapshot = 1, AuthenticatedHistoricalRecord }
public enum HistoricalDrawerDirection { In = 1, Out }

public sealed record HistoricalMappingFields(Guid Branch, Guid MappingEvidence, Guid Operation,
    Guid OriginalApproval, string OriginalApprovalDigest, HistoricalDrawerKind Kind,
    DateOnly OriginalDate, string EffectiveRevision, Guid Debit, Guid Credit, Guid DrawerControl,
    HistoricalMappingProofKind ProofKind, string ProofReference, string ProofContentSha256,
    Guid ProvenanceActor, string AuthorityReference, Guid? VerifiedBy, DateTimeOffset VerifiedAt);

public sealed record HistoricalPlanFields(Guid Branch, Guid Resolution, Guid Operation,
    Guid OriginalApproval, string OriginalApprovalDigest, string PendingIntentDigest,
    Guid Shift, Guid Drawer, Guid Terminal, Guid OriginalActor, long CustodyEpoch,
    long ExpectedShiftVersion, Guid Review, string EvidenceDigest, Guid MappingEvidence,
    string MappingDigest, DateOnly OriginalDate, HistoricalDrawerKind Kind, string OriginalReason,
    long Amount, HistoricalDrawerDirection Direction, Guid Period, long PeriodVersion,
    Guid Debit, Guid Credit, Guid DrawerControl, Guid IntendedExecutor);

public sealed record HistoricalCommandFields(Guid Branch, Guid Resolution, Guid Operation,
    Guid Review, Guid Approval, Guid Executor, string PlanDigest);

public sealed record HistoricalAttestationFields(Guid Branch, Guid MappingEvidence, Guid Operation,
    Guid OriginalApproval, string OriginalApprovalDigest, string PendingIntentDigest,
    Guid Shift, Guid Drawer, Guid Terminal, Guid OriginalActor, Guid InitiatingSession,
    Guid OriginalApprover, Guid OriginalApproverSession, long Epoch, long V0, long V1,
    DateOnly Day, HistoricalDrawerKind Kind, long Amount, string Reason, Guid Debit, Guid Credit,
    Guid Control, DateTimeOffset AttestedAt);

// D19/D22/D23 closed v1 domains. Encoding is not authentication or authorization.
// In particular M can encode the historical-record fixture, but this grants no intake authority.
// These methods do not normalize free text or replace the existing legacy Web JSON digests.
public static class HistoricalDrawerCanonical
{
    public const int Version = 1;
    public const string IssuerCode = "cafe.central.drawer-mapping.v1";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static byte[] Mapping(HistoricalMappingFields f) => Frame("cafe.drawer.mapping.v1",
        Id(f.Branch), Id(f.MappingEvidence), Id(f.Operation), Id(f.OriginalApproval),
        Hash(f.OriginalApprovalDigest), PostingType(f.Kind), Day(f.OriginalDate),
        Required(f.EffectiveRevision), Id(f.Debit), Id(f.Credit), Id(f.DrawerControl),
        Proof(f.ProofKind), Required(f.ProofReference), Hash(f.ProofContentSha256),
        Id(f.ProvenanceActor), Required(f.AuthorityReference),
        f.VerifiedBy is Guid verifier ? Id(verifier) : null, Time(f.VerifiedAt));

    public static byte[] Plan(HistoricalPlanFields f) => Frame("cafe.drawer.plan.v1",
        Id(f.Branch), Id(f.Resolution), Id(f.Operation), Id(f.OriginalApproval),
        Hash(f.OriginalApprovalDigest), Hash(f.PendingIntentDigest), Id(f.Shift), Id(f.Drawer),
        Id(f.Terminal), Id(f.OriginalActor), Number(f.CustodyEpoch), Number(f.ExpectedShiftVersion),
        Id(f.Review), Hash(f.EvidenceDigest), Id(f.MappingEvidence), Hash(f.MappingDigest),
        Day(f.OriginalDate), Kind(f.Kind), Required(f.OriginalReason), "PHP", Number(f.Amount),
        Direction(f.Direction), Id(f.Period), Number(f.PeriodVersion), Id(f.Debit), Id(f.Credit),
        Id(f.DrawerControl), Id(f.IntendedExecutor));

    public static byte[] Command(HistoricalCommandFields f) => Frame("cafe.drawer.command.v1",
        Id(f.Branch), Id(f.Resolution), Id(f.Operation), Id(f.Review), Id(f.Approval),
        Id(f.Executor), Hash(f.PlanDigest));

    public static byte[] Attestation(HistoricalAttestationFields f) => Frame("cafe.drawer.attestation.v1",
        Id(f.Branch), Id(f.MappingEvidence), Id(f.Operation), Id(f.OriginalApproval),
        Hash(f.OriginalApprovalDigest), Hash(f.PendingIntentDigest), Id(f.Shift), Id(f.Drawer),
        Id(f.Terminal), Id(f.OriginalActor), Id(f.InitiatingSession), Id(f.OriginalApprover),
        Id(f.OriginalApproverSession), Number(f.Epoch), Number(f.V0), Number(f.V1), Day(f.Day),
        Kind(f.Kind), Number(f.Amount), Required(f.Reason), PostingType(f.Kind),
        Id(f.Debit), Id(f.Credit), Id(f.Control), Id(f.MappingEvidence), IssuerCode, Time(f.AttestedAt));

    // Fixed diagnostic vector domain, never a business proof or persisted authority.
    public static byte[] DiagnosticVector(string? first, string? second, string third, string fourth,
        string fifth, long sixth, long seventh, DateTimeOffset eighth) =>
        Frame("cafe.drawer.vector.v1", first, second, Required(third), Required(fourth),
            Required(fifth), Number(sixth), Number(seventh), Time(eighth));

    public static string Digest(ReadOnlySpan<byte> canonical) => Convert.ToHexString(SHA256.HashData(canonical));

    public static string PostingType(HistoricalDrawerKind kind) => kind switch
    {
        HistoricalDrawerKind.CashIn => "drawer_cash_in",
        HistoricalDrawerKind.CashOut => "drawer_cash_out",
        HistoricalDrawerKind.Drop => "drawer_drop",
        HistoricalDrawerKind.Expense => "cash_expense",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Kind(HistoricalDrawerKind kind) => kind switch
    {
        HistoricalDrawerKind.CashIn => "CashIn",
        HistoricalDrawerKind.CashOut => "CashOut",
        HistoricalDrawerKind.Drop => "Drop",
        HistoricalDrawerKind.Expense => "Expense",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Proof(HistoricalMappingProofKind kind) => kind switch
    {
        HistoricalMappingProofKind.ContemporaneousSnapshot => "ContemporaneousSnapshot",
        HistoricalMappingProofKind.AuthenticatedHistoricalRecord => "AuthenticatedHistoricalRecord",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Direction(HistoricalDrawerDirection direction) => direction switch
    {
        HistoricalDrawerDirection.In => "In",
        HistoricalDrawerDirection.Out => "Out",
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    private static string Required(string value) => value ?? throw new ArgumentNullException(nameof(value));
    private static string Id(Guid value) => value == Guid.Empty
        ? throw new ArgumentException("Missing canonical identity") : value.ToString("D");
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Day(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Time(DateTimeOffset value)
    {
        if (value.UtcTicks % 10 != 0)
            throw new ArgumentException("Submicrosecond timestamp", nameof(value));
        return value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
    }

    private static string Hash(string value)
    {
        if (value is null || value.Length != 64)
            throw new ArgumentException("Expected uppercase SHA256 hex", nameof(value));
        foreach (var c in value)
            if (!(c >= '0' && c <= '9') && !(c >= 'A' && c <= 'F'))
                throw new ArgumentException("Expected uppercase SHA256 hex", nameof(value));
        return value;
    }

    private static byte[] Frame(string domain, params string?[] fields)
    {
        using var output = new MemoryStream();
        output.Write(Encoding.ASCII.GetBytes(domain + "\n"));
        foreach (var field in fields)
        {
            if (field is null)
            {
                output.Write("-1:"u8);
                continue;
            }
            if (field.Contains('\0'))
                throw new ArgumentException("Canonical text cannot contain NUL");
            var bytes = Utf8.GetBytes(field);
            output.Write(Encoding.ASCII.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + ":"));
            output.Write(bytes);
        }
        return output.ToArray();
    }
}
