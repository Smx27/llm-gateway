using System.Text.Json.Nodes;
using Gateway.Data;
using Gateway.Domain;
using Gateway.Security;
using Gateway.Usage;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Intelligence;

public class PayloadCapture(UsageRecorder recorder, SecretStore secrets, IDbContextFactory<GatewayDb> factory)
{
    public void Save(RequestLog log, JsonObject body)
    {
        var copy = body.DeepClone().AsObject();
        PrivacyFilter.Apply(copy, PrivacyActions.Mask, PrivacyActions.Mask);
        log.Captured = true;
        recorder.Capture(new CapturedRequest { RequestId = log.Id, Time = log.Time, Payload = secrets.Encrypt(copy.ToJsonString(), $"capture:{log.Id}") });
    }

    public async Task<JsonObject?> LoadAsync(string requestId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var row = await db.Captures.AsNoTracking().FirstOrDefaultAsync(c => c.RequestId == requestId);
        return row is null ? null : JsonNode.Parse(secrets.Decrypt(row.Payload, $"capture:{requestId}")) as JsonObject;
    }
}
