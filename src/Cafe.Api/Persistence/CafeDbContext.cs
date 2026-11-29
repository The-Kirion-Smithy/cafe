using Microsoft.EntityFrameworkCore;
using Cafe.Api.Platform;
namespace Cafe.Api.Persistence;

public sealed record Session(Guid Id, Guid ActorId, string TokenDigest, DateTimeOffset ExpiresAt, bool Revoked);
public sealed record BranchGrant(Guid Id, Guid ActorId, Guid BranchId, string Feature, string Action);
public sealed record BranchFeature(Guid BranchId, string Feature, bool Enabled);
public sealed record AuditEntry(Guid Id, Guid ActorId, Guid BranchId, string Feature, string Action, string Entity, string EntityId, string Reason, string Correlation, DateTimeOffset OccurredAt);
public sealed record OutboxEntry(Guid Id, Guid BranchId, long Sequence, string Type, string Payload, DateTimeOffset OccurredAt);
public sealed record MutationReceipt(Guid BranchId, string Operation, string Key, string Digest, string Result);
public sealed class CafeDbContext(DbContextOptions<CafeDbContext> options) : DbContext(options)
{
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<BranchGrant> Grants => Set<BranchGrant>();
    public DbSet<BranchFeature> Features => Set<BranchFeature>();
    public DbSet<AuditEntry> Audits => Set<AuditEntry>();
    public DbSet<OutboxEntry> Outbox => Set<OutboxEntry>();
    public DbSet<MutationReceipt> Receipts => Set<MutationReceipt>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Session>().ToTable("sessions").HasIndex(x => x.TokenDigest).IsUnique();
        b.Entity<BranchGrant>().ToTable("branch_grants").HasIndex(x => new { x.ActorId,x.BranchId,x.Feature,x.Action }).IsUnique();
        b.Entity<BranchFeature>().ToTable("branch_features").HasKey(x => new { x.BranchId,x.Feature });
        b.Entity<AuditEntry>().ToTable("audit_entries");
        b.Entity<OutboxEntry>().ToTable("outbox").HasIndex(x => new { x.BranchId,x.Sequence }).IsUnique();
        b.Entity<MutationReceipt>().ToTable("mutation_receipts").HasKey(x => new { x.BranchId,x.Operation,x.Key });
    }
}
