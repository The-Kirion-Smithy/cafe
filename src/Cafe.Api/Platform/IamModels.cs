namespace Cafe.Api.Persistence;
public sealed record NamedUser(Guid Id,string Username,string DisplayName,string PasswordHash,bool IsOwner);
public sealed record BranchProfile(Guid BranchId,string Name);
public sealed record BranchRole(Guid BranchId,Guid RoleId,string Name);
public sealed record RolePermission(Guid BranchId,Guid RoleId,string Feature,string Action);
public sealed record RoleAssignment(Guid BranchId,Guid ActorId,Guid RoleId);
