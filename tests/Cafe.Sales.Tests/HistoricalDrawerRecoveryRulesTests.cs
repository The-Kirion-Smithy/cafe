using Cafe.Api.Modules.Sales.Domain;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed class HistoricalDrawerRecoveryRulesTests
{
    [Fact]
    public void ExactPhaseVersionsNeverInferOriginalFromRecovery()
    {
        Assert.Equal(12L, HistoricalDrawerRecoveryRules.IntentVersion(11));
        Assert.Equal(19L, HistoricalDrawerRecoveryRules.ResolutionVersion(11, 12, 18, 18, 18));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.ResolutionVersion(11, 17, 18, 18, 18));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.ResolutionVersion(11, 12, 11, 11, 11));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.ResolutionVersion(11, 12, 18, 17, 18));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.ResolutionVersion(11, 12, 18, 18, 17));
        Assert.Throws<OverflowException>(() => HistoricalDrawerRecoveryRules.IntentVersion(long.MaxValue));
        Assert.Throws<OverflowException>(() => HistoricalDrawerRecoveryRules.ResolutionVersion(11, 12, long.MaxValue, long.MaxValue, long.MaxValue));
    }

    [Fact]
    public void EveryActorPairMustBeDistinctAndNamed()
    {
        var actors = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        HistoricalDrawerRecoveryRules.RequireIndependentActors(actors[0], actors[1], actors[2], actors[3]);
        for (var i = 0; i < actors.Length; i++)
        {
            var missing = (Guid[])actors.Clone();
            missing[i] = Guid.Empty;
            Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireIndependentActors(missing[0], missing[1], missing[2], missing[3]));
            for (var j = i + 1; j < actors.Length; j++)
            {
                var duplicate = (Guid[])actors.Clone();
                duplicate[j] = duplicate[i];
                Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireIndependentActors(duplicate[0], duplicate[1], duplicate[2], duplicate[3]));
            }
        }
    }

    [Fact]
    public void ApprovalWindowIsExactly600SecondsAndExclusiveAtExpiry()
    {
        var issued = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
        var expiry = issued.AddSeconds(600);
        HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry, issued);
        HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry, expiry.AddTicks(-10));
        Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry, expiry));
        Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry, expiry.AddTicks(10)));
        Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry, issued.AddTicks(-10)));
        Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry.AddSeconds(1), issued));
        Assert.Throws<UnauthorizedAccessException>(() => HistoricalDrawerRecoveryRules.RequireApprovalWindow(issued, expiry.AddSeconds(-1), issued));
    }

    [Fact]
    public void CanonicalDigestRejectsCaseChangeAndDifferentValue()
    {
        var digest = new string('A', 64);
        HistoricalDrawerRecoveryRules.RequireExactDigest(digest, digest);
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireExactDigest(digest, digest.ToLowerInvariant()));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireExactDigest(digest, new string('B', 64)));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireExactDigest(digest, new string('G', 64)));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireExactDigest(digest, digest + " "));
    }

    [Theory]
    [InlineData("CashIn", "In", 1, 10250L)]
    [InlineData("CashOut", "Out", -1, 9750L)]
    [InlineData("Drop", "Out", -1, 9750L)]
    [InlineData("Expense", "Out", -1, 9750L)]
    public void ExactAppliedObservationProducesOnlyOriginalSignedEffect(string kind, string direction, int sign, long expected)
    {
        var actual = HistoricalDrawerRecoveryRules.RequireAppliedDirection(kind, 250, "Applied", direction, 250);
        Assert.Equal((short)sign, actual);
        Assert.Equal(expected, HistoricalDrawerRecoveryRules.ExpectedAfter(10000, 250, actual));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireAppliedDirection(kind, 250, "Applied", direction == "In" ? "Out" : "In", 250));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireAppliedDirection(kind, 250, "Applied", direction, 251));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireAppliedDirection(kind, 250, "Applied", direction, null));
        foreach (var observation in new[] { "Unknown", "NoEffect", "Discrepancy" })
            Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireAppliedDirection(kind, 250, observation, direction, 250));
    }

    [Fact]
    public void RejectsInvalidOrOverflowingLedgerEffect()
    {
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.ExpectedAfter(249, 250, -1));
        Assert.Throws<OverflowException>(() => HistoricalDrawerRecoveryRules.ExpectedAfter(long.MaxValue, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => HistoricalDrawerRecoveryRules.ExpectedAfter(10000, 250, 0));
        Assert.Throws<InvalidOperationException>(() => HistoricalDrawerRecoveryRules.RequireAppliedDirection("Expense", 0, "Applied", "Out", 0));
        Assert.Throws<ArgumentException>(() => HistoricalDrawerRecoveryRules.RequireAppliedDirection("Refund", 250, "Applied", "Out", 250));
    }
}
