using System.Threading.Channels;
using Gateway.Domain;

namespace Gateway.Usage;

public class UsageRecorder(TimeProvider time)
{
    private readonly Channel<object> channel = Channel.CreateUnbounded<object>();

    public ChannelReader<object> Reader => channel.Reader;

    public void Request(RequestLog log) => channel.Writer.TryWrite(log);

    public void Capture(CapturedRequest capture) => channel.Writer.TryWrite(capture);

    public void Event(string providerId, string? model, string kind, string detail) => channel.Writer.TryWrite(new HealthEvent
    {
        Time = time.GetUtcNow().ToUnixTimeMilliseconds(), ProviderId = providerId, Model = model, Kind = kind, Detail = detail
    });
}
