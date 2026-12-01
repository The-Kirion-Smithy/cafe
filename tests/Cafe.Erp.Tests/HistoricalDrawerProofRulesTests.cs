using System.Globalization;
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed class HistoricalDrawerProofRulesTests
{
    private static Guid U(int n) => Guid.Parse("00000000-0000-4000-8000-" + n.ToString("D12", CultureInfo.InvariantCulture));
    private static string H(char c) => new(c,64);

    private static (HistoricalMappingFields Mapping, HistoricalAttestationFields Attestation, HistoricalPlanFields Plan)
        Fixture(HistoricalDrawerKind kind)
    {
        var day = new DateOnly(2026,11,30);
        var time = new DateTimeOffset(2026,11,30,8,0,0,TimeSpan.Zero).AddTicks(1234560);
        var control = kind == HistoricalDrawerKind.CashIn ? U(5) : U(6);
        var direction = kind == HistoricalDrawerKind.CashIn ? HistoricalDrawerDirection.In : HistoricalDrawerDirection.Out;
        var s = new HistoricalAttestationFields(U(1),U(2),U(3),U(4),H('A'),H('C'),U(10),U(11),U(12),
            U(13),U(18),U(8),U(19),7,11,12,day,kind,250,"Coffee é",U(5),U(6),control,time);
        var m = new HistoricalMappingFields(U(1),U(2),U(3),U(4),H('A'),kind,day,U(2).ToString("D"),
            U(5),U(6),control,HistoricalMappingProofKind.ContemporaneousSnapshot,"intent:"+U(3).ToString("D"),
            HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Attestation(s)),U(13),
            HistoricalDrawerCanonical.IssuerCode,null,time);
        var p = new HistoricalPlanFields(U(1),U(9),U(3),U(4),H('A'),H('C'),U(10),U(11),U(12),U(13),7,14,
            U(14),H('D'),U(2),HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Mapping(m)),
            day,kind,"Coffee é",250,direction,U(15),4,U(5),U(6),control,U(16));
        return (m,s,p);
    }

    [Theory]
    [InlineData(HistoricalDrawerKind.CashIn)]
    [InlineData(HistoricalDrawerKind.CashOut)]
    [InlineData(HistoricalDrawerKind.Drop)]
    [InlineData(HistoricalDrawerKind.Expense)]
    public void ConsistencyOfAllFourHistoricalKinds(HistoricalDrawerKind kind)
    {
        var (m,s,p) = Fixture(kind);
        Assert.Equal(p.MappingDigest, HistoricalDrawerProofRules.RequireProspectiveMapping(m,s));
        var digest = HistoricalDrawerProofRules.RequirePlanConsistency(p,m,s);
        var command = new HistoricalCommandFields(p.Branch,p.Resolution,p.Operation,p.Review,U(17),p.IntendedExecutor,digest);
        Assert.Equal(HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(command)),
            HistoricalDrawerProofRules.RequireCommandConsistency(command,p,digest));
    }

    [Fact]
    public void RejectsHistoricalRecordForgedMetadataAndInvalidOriginalPhase()
    {
        var (m,s,_) = Fixture(HistoricalDrawerKind.Expense);
        var legacy = m with { ProofKind = HistoricalMappingProofKind.AuthenticatedHistoricalRecord };
        Assert.NotEmpty(HistoricalDrawerCanonical.Mapping(legacy));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(legacy,s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(m with { AuthorityReference = "other" },s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(m with { VerifiedBy = U(8) },s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(m with { ProofContentSha256 = H('B') },s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(m,s with { V1 = 13 }));
        var zero = s with { V0 = 0, V1 = 1 };
        var zeroMap = m with { ProofContentSha256 = HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Attestation(zero)) };
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(zeroMap,zero));
        // Even a rehashed internally consistent packet cannot select the wrong control side.
        var wrong = s with { Control = U(5) };
        var wrongMap = m with { DrawerControl = U(5), ProofContentSha256 = HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Attestation(wrong)) };
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireProspectiveMapping(wrongMap,wrong));
    }

    [Fact]
    public void RejectsChangedPlanAndOriginalApprovalReuse()
    {
        var (m,s,p) = Fixture(HistoricalDrawerKind.Expense);
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequirePlanConsistency(p with { ExpectedShiftVersion = 11 },m,s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequirePlanConsistency(p with { Amount = 251 },m,s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequirePlanConsistency(p with { Debit = U(30) },m,s));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequirePlanConsistency(p with { Direction = HistoricalDrawerDirection.In },m,s));
        var digest = HistoricalDrawerProofRules.RequirePlanConsistency(p,m,s);
        var c = new HistoricalCommandFields(p.Branch,p.Resolution,p.Operation,p.Review,p.OriginalApproval,p.IntendedExecutor,digest);
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireCommandConsistency(c,p,digest));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerProofRules.RequireCommandConsistency(c with { Approval = U(17), Executor = U(31) },p,digest));
    }
}
