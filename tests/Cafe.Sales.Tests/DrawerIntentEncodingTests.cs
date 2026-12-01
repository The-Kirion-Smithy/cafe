using System.Text.Json;
using System.Security.Cryptography;
using Cafe.Api.Modules.Sales.Domain;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed class DrawerIntentEncodingTests
{
    private static Guid Id(int n) => Guid.Parse($"00000000-0000-0000-0000-{n:D12}");

    [Fact]
    public void PendingRawPreimageAndDigestRetainExistingProtocol()
    {
        var encoded = DrawerIntentEncoding.Pending(Id(1),Id(2),4,Id(3),Id(4),"Expense",250,"Original expense",Id(5));
        Assert.Equal("""{"id":"00000000-0000-0000-0000-000000000001","shift":"00000000-0000-0000-0000-000000000002","epoch":4,"actor":"00000000-0000-0000-0000-000000000003","terminal":"00000000-0000-0000-0000-000000000004","kind":"Expense","amount":250,"reason":"Original expense","approval":"00000000-0000-0000-0000-000000000005","state":"Pending"}""",encoded.Preimage);
        Assert.Equal("3AE00DA13AC721A13A511AB08D6761FCF26C0981439858231284513C2B859899",encoded.Digest);
    }

    [Fact]
    public void ApprovalBindsV0NotRecoveryVersionAndDoesNotSignAccounts()
    {
        var encoded = DrawerIntentEncoding.OriginalApproval(Id(2),4,11,Id(3),Id(4),Id(1),"Expense",250,"Original expense");
        Assert.Equal("""{"action":"cash-operation","id":"00000000-0000-0000-0000-000000000002","epoch":4,"version":11,"cashier":"00000000-0000-0000-0000-000000000003","terminal":"00000000-0000-0000-0000-000000000004","operation":"00000000-0000-0000-0000-000000000001","kind":"Expense","amount":250,"reason":"Original expense"}""",encoded.Preimage);
        Assert.Equal("CA206B86891E912E6905A4D98A308DF3D2ECA21A5A6253E5A60DDF293188F553",encoded.Digest);
        Assert.NotEqual(encoded.Digest,DrawerIntentEncoding.OriginalApproval(Id(2),4,12,Id(3),Id(4),Id(1),"Expense",250,"Original expense").Digest);
    }

    private sealed record LegacyDrawerOperation(Guid Id,Guid Shift,long Epoch,Guid Actor,Guid Terminal,string Kind,long Amount,string Reason,Guid Approval,string State);

    [Fact]
    public void NonAsciiAndEscapesRemainIdenticalToLegacySerialization()
    {
        var reason = "Café — \"receipt\"\noriginal";
        var old = new LegacyDrawerOperation(Id(1),Id(2),4,Id(3),Id(4),"CashIn",250,reason,Id(5),"Pending");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(old,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var actual = DrawerIntentEncoding.Pending(old.Id,old.Shift,old.Epoch,old.Actor,old.Terminal,old.Kind,old.Amount,old.Reason,old.Approval);
        Assert.Equal(System.Text.Encoding.UTF8.GetString(bytes),actual.Preimage);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)),actual.Digest);
        Assert.NotEqual(actual.Digest,DrawerIntentEncoding.Pending(old.Id,old.Shift,old.Epoch,old.Actor,old.Terminal,old.Kind,old.Amount,reason+" ",old.Approval).Digest);
    }
}
