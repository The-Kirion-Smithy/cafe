using Microsoft.EntityFrameworkCore;
using Cafe.Api.Platform;
namespace Cafe.Api.Persistence;

public sealed record Branch(Guid Id);
public sealed record BranchMember(Guid BranchId, Guid ActorId, bool Enabled);
public sealed record Session(Guid Id, Guid ActorId, string TokenDigest, DateTimeOffset ExpiresAt, bool Revoked);
public sealed record BranchGrant(Guid Id, Guid ActorId, Guid BranchId, string Feature, string Action);
public sealed record BranchFeature(Guid BranchId, string Feature, bool Enabled);
public sealed record AuditEntry(Guid Id, Guid ActorId, Guid BranchId, string Feature, string Action, string Entity, string EntityId, string Reason, string Correlation, DateTimeOffset OccurredAt);
public sealed record OutboxEntry(Guid Id, Guid BranchId, long Sequence, string Type, string Payload, DateTimeOffset OccurredAt);
public sealed record MutationReceipt(Guid BranchId, string Operation, string Key, string Digest, string Result, Guid ActorId, string Resource, Guid SourceId);
public sealed class CafeDbContext(DbContextOptions<CafeDbContext> options) : DbContext(options)
{
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<BranchMember> Members => Set<BranchMember>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<BranchGrant> Grants => Set<BranchGrant>();
    public DbSet<BranchFeature> Features => Set<BranchFeature>();
    public DbSet<AuditEntry> Audits => Set<AuditEntry>();
    public DbSet<OutboxEntry> Outbox => Set<OutboxEntry>();
    public DbSet<MutationReceipt> Receipts => Set<MutationReceipt>();
    public DbSet<NamedUser> Users => Set<NamedUser>();
    public DbSet<BranchProfile> BranchProfiles => Set<BranchProfile>();
    public DbSet<BranchRole> Roles => Set<BranchRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Branch>().ToTable("branches");
        b.Entity<NamedUser>().ToTable("named_users").HasIndex(x=>x.Username).IsUnique();
        b.Entity<BranchProfile>().ToTable("branch_profiles").HasKey(x=>x.BranchId);
        b.Entity<BranchProfile>().HasOne<Branch>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BranchRole>().ToTable("branch_roles").HasKey(x=>new{x.BranchId,x.RoleId});
        b.Entity<BranchRole>().HasOne<Branch>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RolePermission>().ToTable("role_permissions").HasKey(x=>new{x.BranchId,x.RoleId,x.Feature,x.Action});
        b.Entity<RolePermission>().HasOne<BranchRole>().WithMany().HasForeignKey(x=>new{x.BranchId,x.RoleId}).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RoleAssignment>().ToTable("role_assignments").HasKey(x=>new{x.BranchId,x.ActorId});
        b.Entity<RoleAssignment>().HasOne<BranchRole>().WithMany().HasForeignKey(x=>new{x.BranchId,x.RoleId}).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RoleAssignment>().HasOne<BranchMember>().WithMany().HasForeignKey(x=>new{x.BranchId,x.ActorId}).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RoleAssignment>().HasOne<NamedUser>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BranchMember>().ToTable("branch_members").HasKey(x => new {x.BranchId,x.ActorId});
        b.Entity<BranchMember>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Session>().ToTable("sessions").HasIndex(x => x.TokenDigest).IsUnique();
        b.Entity<BranchGrant>().ToTable("branch_grants").HasIndex(x => new { x.ActorId,x.BranchId,x.Feature,x.Action }).IsUnique();
        b.Entity<BranchFeature>().ToTable("branch_features").HasKey(x => new { x.BranchId,x.Feature });
        b.Entity<AuditEntry>().ToTable("audit_entries");
        b.Entity<OutboxEntry>().ToTable("outbox").HasIndex(x => new { x.BranchId,x.Sequence }).IsUnique();
        b.Entity<MutationReceipt>().ToTable("mutation_receipts").HasKey(x => new { x.BranchId,x.Operation,x.Key });
        b.Entity<MutationReceipt>().HasIndex(x => new {x.BranchId,x.Operation,x.SourceId}).IsUnique();
        b.Entity<BranchGrant>().HasOne<BranchMember>().WithMany().HasForeignKey(x => new {x.BranchId,x.ActorId}).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BranchFeature>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<AuditEntry>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<OutboxEntry>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MutationReceipt>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
    }
}
