using System.Globalization;
using System.Text;
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed class HistoricalDrawerAccountingTests
{
    private static Guid U(int n) => Guid.Parse("00000000-0000-4000-8000-" + n.ToString("D12", CultureInfo.InvariantCulture));
    private static string H(char c) => new(c,64);
    private static readonly DateOnly Day = new(2026,11,30);

    // Independently authored literal Web JSON field order from the exact W01 source.
    // ASCII reason deliberately includes an escaped newline and non-ASCII code point.
    private static (HistoricalAttestationFields S, HistoricalMappingFields M, HistoricalPlanFields P, string Raw, string Approval)
        Fixture(HistoricalDrawerKind kind)
    {
        var k = kind.ToString();
        const string reason = "Coffee é\nreceipt";
        const string encodedReason = "Coffee \\u00E9\\nreceipt";
        var raw = "{\"id\":\""+U(3)+"\",\"shift\":\""+U(10)+"\",\"epoch\":7,\"actor\":\""+U(13)+
            "\",\"terminal\":\""+U(12)+"\",\"kind\":\""+k+"\",\"amount\":250,\"reason\":\""+encodedReason+
            "\",\"approval\":\""+U(4)+"\",\"state\":\"Pending\"}";
        var approval = "{\"action\":\"cash-operation\",\"id\":\""+U(10)+"\",\"epoch\":7,\"version\":11,\"cashier\":\""+U(13)+
            "\",\"terminal\":\""+U(12)+"\",\"operation\":\""+U(3)+"\",\"kind\":\""+k+
            "\",\"amount\":250,\"reason\":\""+encodedReason+"\"}";
        var time = new DateTimeOffset(2026,11,30,8,0,0,TimeSpan.Zero);
        var control = kind == HistoricalDrawerKind.CashIn ? U(5) : U(6);
        var direction = kind == HistoricalDrawerKind.CashIn ? HistoricalDrawerDirection.In : HistoricalDrawerDirection.Out;
        var s = new HistoricalAttestationFields(U(1),U(2),U(3),U(4),
            HistoricalDrawerCanonical.Digest(Encoding.UTF8.GetBytes(approval)),
            HistoricalDrawerCanonical.Digest(Encoding.UTF8.GetBytes(raw)),
            U(10),U(11),U(12),U(13),U(18),U(8),U(19),7,11,12,Day,kind,250,reason,U(5),U(6),control,time);
        var m = new HistoricalMappingFields(U(1),U(2),U(3),U(4),s.OriginalApprovalDigest,kind,Day,U(2).ToString("D"),
            U(5),U(6),control,HistoricalMappingProofKind.ContemporaneousSnapshot,"intent:"+U(3).ToString("D"),
            HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Attestation(s)),U(13),HistoricalDrawerCanonical.IssuerCode,null,time);
        var p = new HistoricalPlanFields(U(1),U(9),U(3),U(4),s.OriginalApprovalDigest,s.PendingIntentDigest,U(10),U(11),U(12),
            U(13),7,14,U(14),H('D'),U(2),HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Mapping(m)),
            Day,kind,reason,250,direction,U(15),4,U(5),U(6),control,U(16));
        return (s,m,p,raw,approval);
    }

    [Theory]
    [InlineData(HistoricalDrawerKind.CashIn)]
    [InlineData(HistoricalDrawerKind.CashOut)]
    [InlineData(HistoricalDrawerKind.Drop)]
    [InlineData(HistoricalDrawerKind.Expense)]
    public void HistoricalPairUsesOriginalControlAndExactCentavos(HistoricalDrawerKind kind)
    {
        var (s,m,p,raw,approval) = Fixture(kind);
        var lines = HistoricalDrawerAccounting.BuildLines(p,m,s,raw,approval,p.Period,4,Day.AddDays(-29),Day,true);
        Assert.Equal(new[] { new JournalLine(U(5),250,0), new JournalLine(U(6),0,250) },lines);
        Assert.DoesNotContain(lines,l=>l.AccountId == U(30) || l.AccountId == U(31));
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.BuildLines(
            p with { Debit=U(30), Credit=U(31) },m,s,raw,approval,p.Period,4,Day.AddDays(-29),Day,true));
    }

    [Fact]
    public void LegacyRawPreimageAndApprovalContextCannotBeSubstituted()
    {
        var (s,_,_,raw,approval) = Fixture(HistoricalDrawerKind.Expense);
        HistoricalDrawerAccounting.RequireOriginalPreimages(s,raw,approval);
        // Both altered strings can be hashed by a caller, but neither is original canonical Web JSON.
        foreach (var changed in new[] { raw.Replace("Pending","Applied"), raw+" ", raw.Replace("\\u00E9","é") })
            Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.RequireOriginalPreimages(
                s with { PendingIntentDigest=HistoricalDrawerCanonical.Digest(Encoding.UTF8.GetBytes(changed)) },changed,approval));
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.RequireOriginalPreimages(s with { V0=12,V1=13 },raw,approval));
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.RequireOriginalPreimages(s with { OriginalApprovalDigest=H('B') },raw,approval));
        foreach (var changed in new[] { approval+" ", approval.Replace("\\u00E9","é"),
            approval.Replace("\"version\":11", "\"version\":11,\"version\":11") })
            Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.RequireOriginalPreimages(
                s with { OriginalApprovalDigest=HistoricalDrawerCanonical.Digest(Encoding.UTF8.GetBytes(changed)) },raw,changed));
        var duplicatePending = raw.Replace("\"state\":\"Pending\"", "\"state\":\"Pending\",\"state\":\"Pending\"");
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.RequireOriginalPreimages(
            s with { PendingIntentDigest=HistoricalDrawerCanonical.Digest(Encoding.UTF8.GetBytes(duplicatePending)) },duplicatePending,approval));
    }

    [Fact]
    public void OriginalPeriodMustBeExactOpenAndContainOriginalDate()
    {
        var (s,m,p,raw,approval) = Fixture(HistoricalDrawerKind.Expense);
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.BuildLines(p,m,s,raw,approval,p.Period,4,Day,Day,false));
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.BuildLines(p,m,s,raw,approval,p.Period,5,Day,Day,true));
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.BuildLines(p,m,s,raw,approval,U(29),4,Day,Day,true));
        Assert.Throws<InvalidOperationException>(()=>HistoricalDrawerAccounting.BuildLines(p,m,s,raw,approval,p.Period,4,Day.AddDays(1),Day.AddDays(31),true));
    }
}
