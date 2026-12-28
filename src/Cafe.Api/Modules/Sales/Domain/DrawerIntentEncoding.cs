using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cafe.Api.Modules.Sales.Domain;

// These are the existing Sales Web-JSON preimages, not the new ERP M/S/P/C framing.
// Keep field order and values byte-identical to the persisted RF01 protocol.
// This class supplies no attestation, approval, persistence or execution authority.
public static class DrawerIntentEncoding
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public sealed record Encoded(string Preimage, string Digest);

    private static Encoded Encode<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, Json);
        return new(json, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
    }

    public static Encoded OriginalApproval(Guid id, long epoch, long version, Guid cashier, Guid terminal,
        Guid operation, string kind, long amount, string reason)
        => Encode(new { action = "cash-operation", id, epoch, version, cashier, terminal, operation, kind, amount, reason });

    public static Encoded Pending(Guid id, Guid shift, long epoch, Guid actor, Guid terminal,
        string kind, long amount, string reason, Guid approval)
        => Encode(new { id, shift, epoch, actor, terminal, kind, amount, reason, approval, state = "Pending" });
}
