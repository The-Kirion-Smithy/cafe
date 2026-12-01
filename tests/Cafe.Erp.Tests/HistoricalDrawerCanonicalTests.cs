using System.Globalization;
using System.Text;
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class HistoricalDrawerCanonicalTests
{
    private static Guid U(int n) => Guid.Parse("00000000-0000-4000-8000-" + n.ToString("D12", CultureInfo.InvariantCulture));
    private static string A(char c) => new(c, 64);
    private static readonly DateOnly Day = new(2026, 11, 30);
    private static readonly DateTimeOffset T = DateTimeOffset.ParseExact("2026-11-30T08:00:00.123456Z",
        "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static HistoricalMappingFields Historical => new(U(1), U(2), U(3), U(4), A('A'),
        HistoricalDrawerKind.Expense, Day, "rev-7", U(5), U(6), U(6),
        HistoricalMappingProofKind.AuthenticatedHistoricalRecord, "proof:é|\"\n", A('B'),
        U(7), "authority:v1", U(8), T);

    private static HistoricalAttestationFields Attestation => new(U(1), U(2), U(3), U(4), A('A'), A('C'),
        U(10), U(11), U(12), U(13), U(18), U(8), U(19), 7, 11, 12, Day,
        HistoricalDrawerKind.Expense, 250, "Coffee é", U(5), U(6), U(6), T);

    private static void Exact(byte[] actual, int length, string hash)
    {
        Assert.Equal(length, actual.Length);
        Assert.Equal(hash, HistoricalDrawerCanonical.Digest(actual));
    }

    [Fact]
    public void D19MappingPlanAndCommandVectors()
    {
        var m = HistoricalDrawerCanonical.Mapping(Historical);
        Exact(m, 634, "584C33A6BF614A87F3D01936C7ED37F3279629E1E15D3CC273A7593D456CAA5A");
        var plan = new HistoricalPlanFields(U(1), U(9), U(3), U(4), A('A'), A('C'),
            U(10), U(11), U(12), U(13), 7, 12, U(14), A('D'), U(2),
            HistoricalDrawerCanonical.Digest(m), Day, HistoricalDrawerKind.Expense, "Coffee é",
            250, HistoricalDrawerDirection.Out, U(15), 4, U(5), U(6), U(6), U(16));
        var p = HistoricalDrawerCanonical.Plan(plan);
        Exact(p, 931, "827D7815D6E147107426DB0F7F9FB1F159CDEECA078135BF2B2CF0A9D02D77E4");
        var command = new HistoricalCommandFields(U(1), U(9), U(3), U(14), U(17), U(16),
            HistoricalDrawerCanonical.Digest(p));
        Exact(HistoricalDrawerCanonical.Command(command), 324,
            "37BB0D58ED1AF8CAB8D7BE653116C88FE653E0160C2C86F5311518B9A79460B2");
        Assert.NotEqual(HistoricalDrawerCanonical.Digest(p), HistoricalDrawerCanonical.Digest(
            HistoricalDrawerCanonical.Plan(plan with { Amount = 251 })));
        Assert.NotEqual(HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(command)),
            HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(command with { Approval = U(20) })));
    }

    [Fact]
    public void D22ServiceAttestationAndSnapshotCodecVectors()
    {
        var s = HistoricalDrawerCanonical.Attestation(Attestation);
        Exact(s, 873, "5E57A0D1C94CA72888D45FF1B89CC2E4706CAE45B529D89029EB07F10FA77E75");
        var ms = Historical with
        {
            EffectiveRevision = U(2).ToString("D"),
            ProofKind = HistoricalMappingProofKind.ContemporaneousSnapshot,
            ProofReference = "intent:" + U(3).ToString("D"),
            ProofContentSha256 = HistoricalDrawerCanonical.Digest(s),
            ProvenanceActor = U(13),
            AuthorityReference = HistoricalDrawerCanonical.IssuerCode,
            VerifiedBy = null
        };
        Exact(HistoricalDrawerCanonical.Mapping(ms), 674,
            "48F56B7EB2DEC6E8F13A0BDED6DD8D2ED3120F29749224B8214CB8814EBBAC5A");
    }

    [Fact]
    public void D19NullUnicodeAndTimeVectors()
    {
        byte[] Encode(string? first, string? second, DateTimeOffset instant) =>
            HistoricalDrawerCanonical.DiagnosticVector(first, second, "é", "e\u0301", "a:b\n\"",
                -1, long.MaxValue, instant);
        var v1 = Encode(null, "", T);
        var v2 = Encode("", null, T);
        Exact(v1, 99, "221969B657E95E2CB779AF4DEC7EB9776830BE8B0A868E016396B590AB47B9D1");
        Exact(v2, 99, "7C9C9606394E3531B31F36ED98826E912651E29BDC34BA3B7233FE08A5D6591C");
        Assert.Equal(v1, Encode(null, "", T.ToOffset(TimeSpan.FromHours(8))));
        Assert.Throws<ArgumentException>(() => Encode(null, "", T.AddTicks(1)));
    }

    [Fact]
    public void RejectsMalformedTypedFieldsAndText()
    {
        Assert.Throws<ArgumentException>(() => HistoricalDrawerCanonical.Mapping(Historical with { OriginalApprovalDigest = A('a') }));
        Assert.Throws<ArgumentException>(() => HistoricalDrawerCanonical.Mapping(Historical with { Branch = Guid.Empty }));
        Assert.Throws<ArgumentOutOfRangeException>(() => HistoricalDrawerCanonical.Mapping(Historical with { Kind = (HistoricalDrawerKind)999 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => HistoricalDrawerCanonical.Mapping(Historical with { ProofKind = (HistoricalMappingProofKind)999 }));
        Assert.Throws<ArgumentException>(() => HistoricalDrawerCanonical.Mapping(Historical with { ProofReference = "a\0b" }));
        Assert.Throws<EncoderFallbackException>(() => HistoricalDrawerCanonical.Mapping(Historical with { ProofReference = "\ud800" }));
        Assert.Throws<ArgumentException>(() => HistoricalDrawerCanonical.Attestation(Attestation with { AttestedAt = T.AddTicks(1) }));
    }
}
