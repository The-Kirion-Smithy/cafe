namespace Cafe.Api.Modules.Sales.Domain;

// Sales-owned pure guards for D23 prospective recovery. They do not confer authorization,
// mint proof, consume an approval, or authorize any external cash effect. The persisted
// command must obtain its values under the W04 locks, with the real W02 adapter.
public static class HistoricalDrawerRecoveryRules
{
    public static long IntentVersion(long originalVersion)
    {
        if (originalVersion < 1) throw new ArgumentOutOfRangeException(nameof(originalVersion));
        return checked(originalVersion + 1);
    }

    public static long ResolutionVersion(long originalVersion, long intentVersion,
        long currentVersion, long reviewVersion, long approvalVersion)
    {
        if (intentVersion != IntentVersion(originalVersion) ||
            currentVersion < intentVersion ||
            reviewVersion != currentVersion || approvalVersion != currentVersion)
            throw new InvalidOperationException("Exact original and recovery phase versions required");
        return checked(currentVersion + 1);
    }

    public static void RequireIndependentActors(Guid original, Guid observer, Guid approver, Guid executor)
    {
        if (original == Guid.Empty || observer == Guid.Empty || approver == Guid.Empty || executor == Guid.Empty ||
            original == observer || original == approver || original == executor ||
            observer == approver || observer == executor || approver == executor)
            throw new UnauthorizedAccessException("Four distinct named recovery actors required");
    }

    // This is a precondition on a DB-derived decision instant, never a local-clock
    // substitute for the atomic conditional consume in the database.
    public static void RequireApprovalWindow(DateTimeOffset issuedAt, DateTimeOffset expiresAt,
        DateTimeOffset lockedDatabaseDecisionAt)
    {
        if (expiresAt - issuedAt != TimeSpan.FromSeconds(600) ||
            lockedDatabaseDecisionAt < issuedAt || lockedDatabaseDecisionAt >= expiresAt)
            throw new UnauthorizedAccessException("Exact unexpired dedicated recovery approval required");
    }

    public static void RequireExactDigest(string expected, string actual)
    {
        static bool Canonical(string? value) => value is { Length: 64 } &&
            value.All(c => c is (>= '0' and <= '9') or (>= 'A' and <= 'F'));
        if (!Canonical(expected) || !Canonical(actual) ||
            !string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException("Exact canonical recovery digest required");
    }

    public static short RequireAppliedDirection(string kind, long amountCentavos, string observation,
        string? observedDirection, long? observedCentavos)
    {
        short direction = kind switch
        {
            "CashIn" => 1,
            "CashOut" or "Drop" or "Expense" => -1,
            _ => throw new ArgumentException("Unsupported drawer operation", nameof(kind))
        };
        if (amountCentavos <= 0 || observation != "Applied" ||
            observedDirection != (direction == 1 ? "In" : "Out") ||
            observedCentavos != amountCentavos)
            throw new InvalidOperationException("Exact independently observed original cash effect required");
        return direction;
    }

    // Validate the ledger effect, not a new physical movement instruction.
    public static long ExpectedAfter(long currentExpectedCentavos, long amountCentavos, short direction)
    {
        if (currentExpectedCentavos < 0 || amountCentavos <= 0 || direction is not (1 or -1))
            throw new ArgumentOutOfRangeException(nameof(amountCentavos));
        var resulting = checked(currentExpectedCentavos + direction * amountCentavos);
        if (resulting < 0) throw new InvalidOperationException("Insufficient drawer cash");
        return resulting;
    }
}
