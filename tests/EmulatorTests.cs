using System.Net;
using System.Net.Http.Json;
using Azure.Messaging.ServiceBus;

public sealed class EmulatorTests(ITestOutputHelper output)
{
    private const string Queue = "inventory-feed";
    private const string Bus =
        "Endpoint=sb://127.0.0.1:15679;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FunctionsTriggerMovesUnmappedMessageToRealDeadLetterQueue()
    {
        var tracking = Guid.NewGuid().ToString("N");
        await using var client = new ServiceBusClient(Bus);
        await using var sender = client.CreateSender(Queue);
        await using var receiver = client.CreateReceiver(Queue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var message = new ServiceBusMessage(BinaryData.FromObjectAsJson(new
        {
            trackingId = tracking, warehouseCode = "PROBE-" + tracking[..8].ToUpperInvariant(), sku = "SKU-100", delta = 5
        })) { CorrelationId = tracking, MessageId = Guid.NewGuid().ToString("N") };
        await sender.SendMessageAsync(message, Cancellation);

        var deadline = DateTime.UtcNow.AddSeconds(35);
        while (DateTime.UtcNow < deadline)
        {
            var dead = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(2), Cancellation);
            if (dead is null) continue;
            if (dead.CorrelationId != tracking)
            {
                await receiver.AbandonMessageAsync(dead, cancellationToken: Cancellation);
                continue;
            }
            Assert.Equal("WAREHOUSE_MAPPING_MISSING", dead.DeadLetterReason);
            await receiver.CompleteMessageAsync(dead, Cancellation);
            output.WriteLine("Functions v4 worker settled the message into the emulator's dead-letter subqueue.");
            return;
        }
        Assert.Fail("The Functions trigger did not dead-letter the probe on the local emulator.");
    }

    [Fact]
    public async Task WestFeedCanBeDiagnosedReplayedAndDeduplicated()
    {
        using var http = new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:18063"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        const string warehouseCode = "WEST-02";
        const string sku = "SKU-100";
        const int delta = 5;
        using var accepted = await http.PostAsJsonAsync("/api/updates", new { warehouseCode, sku, delta }, Cancellation);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var receipt = (await accepted.Content.ReadFromJsonAsync<Receipt>(Cancellation))!;
        Assert.True(Guid.TryParseExact(receipt.TrackingId, "N", out _));
        var id = receipt.TrackingId;
        output.WriteLine($"Submission: HTTP {(int)accepted.StatusCode}, tracking ID {id}.");
        var deadPath = "/api/support/deadletters/" + id;
        var statePath = "/api/support/updates/" + id;
        var dead = await Eventually<DeadLetter>(http, deadPath, _ => true);
        Assert.Equal(id, dead.TrackingId);
        Assert.Equal(warehouseCode, dead.WarehouseCode);
        Assert.Equal("WAREHOUSE_MAPPING_MISSING", dead.Reason);
        var before = await Eventually<StockState>(http, statePath, state => state.HandledCount == 1);
        Assert.Equal(0, before.Stock);
        Assert.Equal(0, before.AppliedUpdateCount);
        output.WriteLine($"Dead letter: tracking ID {dead.TrackingId}, {dead.WarehouseCode}, {dead.Reason}; stock {before.Stock}, applied updates {before.AppliedUpdateCount}.");

        using var mapped = await http.PutAsJsonAsync("/api/support/mappings/WEST-02",
            new { destination = "DEPOT-WEST" }, Cancellation);
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        using var replay = await http.PostAsync("/api/support/replays/" + id, null, Cancellation);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var applied = await Eventually<StockState>(http, statePath, state => state.HandledCount >= 2);
        Assert.Equal(new StockState(id, "DEPOT-WEST", 5, 1, 2), applied);
        using var removed = await http.GetAsync(deadPath, Cancellation);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        output.WriteLine("Replay: stock 5, applied updates 1, original dead letter settled.");

        await using var client = new ServiceBusClient(Bus);
        await using var sender = client.CreateSender(Queue);
        await sender.SendMessageAsync(new ServiceBusMessage(BinaryData.FromObjectAsJson(new
        {
            trackingId = id, warehouseCode, sku, delta
        })) { CorrelationId = id, MessageId = Guid.NewGuid().ToString("N") }, Cancellation);
        var duplicate = await Eventually<StockState>(http, statePath, state => state.HandledCount >= 3);
        Assert.Equal(new StockState(id, "DEPOT-WEST", 5, 1, 3), duplicate);
        output.WriteLine("Duplicate: worker handled delivery 3; stock 5, applied updates 1.");
    }

    private static async Task<T> Eventually<T>(HttpClient client, string path, Func<T, bool> ready) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(35);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync(path, Cancellation);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                var record = await response.Content.ReadFromJsonAsync<T>(Cancellation);
                if (record is not null && ready(record)) return record;
            }
            await Task.Delay(400, Cancellation);
        }
        throw new TimeoutException($"The local lab did not produce the expected {typeof(T).Name}.");
    }

    private sealed record Receipt(string TrackingId);
    private sealed record DeadLetter(string TrackingId, string WarehouseCode, string Reason);
    private sealed record StockState(string TrackingId, string? Destination, long Stock, int AppliedUpdateCount, int HandledCount);
}
