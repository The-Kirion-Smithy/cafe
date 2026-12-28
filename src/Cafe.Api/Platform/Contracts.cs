using Microsoft.EntityFrameworkCore;
using Cafe.Api.Persistence;

namespace Cafe.Api.Platform;

public interface ICafeModule
{
    void Register(IServiceCollection services);
    void Map(RouteGroupBuilder routes);
}

public sealed record BranchScope(Guid ActorId, Guid SessionId, Guid BranchId, string Feature, string Action);
public interface IBranchAccess
{
    Task<BranchScope?> RequireAsync(Guid sessionId, Guid branchId, string feature, string action, CancellationToken ct);
}
public sealed record MutationIdentity(string Operation, string Key, Guid SourceId, string Resource, string Digest)
{
    public string? RecoveryCommandJson { get; init; }
}
public sealed class MutationConflictException() : Exception("Conflicting mutation identity.");
public sealed record MutationOutcome(string Json, bool Replayed);
public interface IPlatformTransactions
{
    Task<MutationOutcome> ExecuteMutationAsync(BranchScope scope, MutationIdentity identity, Func<PlatformWork,CancellationToken,Task<string>> operation, CancellationToken ct);
    Task<T> ExecuteAsync<T>(BranchScope scope, Func<PlatformWork, CancellationToken, Task<T>> operation, CancellationToken ct);
}
public sealed class PlatformWork(CafeDbContext db, BranchScope scope)
{
    public CafeDbContext Db { get; } = db;
    public BranchScope Scope { get; } = scope;
    internal string? RecoveryEvidenceJson { get; private set; }
    internal string? RecoveryIntentJson { get; private set; }
    public void BindRecoveryEvidence(string canonicalJson,string? originalIntentJson=null)
    {
        if(Scope.Feature!="sales" || Scope.Action is not ("delivery-custody-review" or "delivery-custody-approve" or "delivery-custody-resolve" or "drawer-recovery-review") || RecoveryEvidenceJson is not null)
            throw new InvalidOperationException("Invalid recovery evidence binding");
        using var evidence=System.Text.Json.JsonDocument.Parse(canonicalJson);
        if(originalIntentJson is not null){using var intent=System.Text.Json.JsonDocument.Parse(originalIntentJson);}
        RecoveryEvidenceJson=canonicalJson;RecoveryIntentJson=originalIntentJson;
    }
    public void AppendAudit(string entity, string entityId, string reason, string correlation)
        => Db.Audits.Add(new AuditEntry(Guid.NewGuid(), Scope.ActorId, Scope.BranchId, Scope.Feature, Scope.Action, entity, entityId, reason, correlation, DateTimeOffset.UtcNow));
    public async Task AppendEventAsync(string type, string payload, CancellationToken ct)
    {
        // Counter and outbox are in the caller's transaction; counter row serializes writers per branch.
        await Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO branch_sequences (branch_id, last_sequence) VALUES ({Scope.BranchId}, 0) ON CONFLICT DO NOTHING", ct);
        await Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE branch_sequences SET last_sequence = last_sequence + 1 WHERE branch_id = {Scope.BranchId}", ct);
        var sequence = await Db.Database.SqlQuery<long>($"SELECT last_sequence AS \"Value\" FROM branch_sequences WHERE branch_id = {Scope.BranchId}").SingleAsync(ct);
        Db.Outbox.Add(new OutboxEntry(Guid.NewGuid(), Scope.BranchId, sequence, type, payload, DateTimeOffset.UtcNow));
    }
}
