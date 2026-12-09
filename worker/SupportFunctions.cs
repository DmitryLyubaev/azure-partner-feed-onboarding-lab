using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace Feed.Worker;

public sealed class SupportFunctions(ServiceBusClient bus, InventoryStore store)
{
    [Function("SubmitInventory")]
    public async Task<IActionResult> Submit(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "updates")] HttpRequest request,
        CancellationToken cancellation)
    {
        var input = await Read<Submission>(request, cancellation);
        if (input is null || !InventoryUpdate.IsCode(input.WarehouseCode) || !InventoryUpdate.IsCode(input.Sku) ||
            !InventoryUpdate.IsDelta(input.Delta))
            return new BadRequestObjectResult(new { error = "INVALID_UPDATE" });

        var id = Guid.NewGuid().ToString("N");
        var update = new InventoryUpdate(id, input.WarehouseCode!, input.Sku!, input.Delta);
        await using var sender = bus.CreateSender(FeedTrigger.Queue);
        await sender.SendMessageAsync(update.Envelope(), cancellation);
        return new AcceptedResult($"/api/support/updates/{id}", new { trackingId = id });
    }

    [Function("FindDeadLetter")]
    public async Task<IActionResult> DeadLetter(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "support/deadletters/{id}")] HttpRequest request,
        string id, CancellationToken cancellation)
    {
        if (!InventoryUpdate.IsTrackingId(id)) return new BadRequestResult();
        await using var receiver = DeadLetters();
        var messages = await receiver.PeekMessagesAsync(50, cancellationToken: cancellation);
        var found = messages.FirstOrDefault(message => message.CorrelationId == id);
        if (found is null) return new NotFoundResult();
        return new OkObjectResult(new
        {
            trackingId = id,
            warehouseCode = InventoryUpdate.Read(found)?.WarehouseCode,
            reason = found.DeadLetterReason,
            description = found.DeadLetterErrorDescription
        });
    }

    [Function("SaveWarehouseMap")]
    public async Task<IActionResult> Map(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "support/mappings/{code}")] HttpRequest request,
        string code, CancellationToken cancellation)
    {
        var input = await Read<Mapping>(request, cancellation);
        if (!InventoryUpdate.IsCode(code) || !InventoryUpdate.IsCode(input?.Destination))
            return new BadRequestResult();
        store.Map(code, input!.Destination!);
        return new OkObjectResult(new { warehouseCode = code, input.Destination });
    }

    [Function("ReplayDeadLetter")]
    public async Task<IActionResult> Replay(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "support/replays/{id}")] HttpRequest request,
        string id, CancellationToken cancellation)
    {
        if (!InventoryUpdate.IsTrackingId(id)) return new BadRequestResult();
        await using var receiver = DeadLetters();
        var messages = await receiver.ReceiveMessagesAsync(20, TimeSpan.FromSeconds(2), cancellation);
        var found = messages.FirstOrDefault(message => message.CorrelationId == id);
        foreach (var message in messages)
            if (message != found) await receiver.AbandonMessageAsync(message, cancellationToken: cancellation);
        if (found is null) return new NotFoundResult();

        if (found.DeadLetterReason != FeedTrigger.MappingMissing || InventoryUpdate.Read(found) is null)
        {
            await receiver.AbandonMessageAsync(found, cancellationToken: cancellation);
            return new ConflictObjectResult(new { error = "NOT_A_MAPPING_DEAD_LETTER" });
        }

        // If sending fails, the original remains in the DLQ. If completion fails after sending,
        // a subsequent replay uses the same tracking ID and the SQLite uniqueness check.
        await using var sender = bus.CreateSender(FeedTrigger.Queue);
        await sender.SendMessageAsync(InventoryUpdate.Envelope(found.Body, id), cancellation);
        await receiver.CompleteMessageAsync(found, cancellation);
        return new AcceptedResult($"/api/support/updates/{id}", new { trackingId = id });
    }

    [Function("GetInventoryStatus")]
    public IActionResult Status(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "support/updates/{id}")] HttpRequest request,
        string id)
    {
        if (!InventoryUpdate.IsTrackingId(id)) return new BadRequestResult();
        var state = store.Status(id);
        return state is null ? new NotFoundResult() : new OkObjectResult(state);
    }

    private ServiceBusReceiver DeadLetters() => bus.CreateReceiver(FeedTrigger.Queue,
        new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });

    private static async Task<T?> Read<T>(HttpRequest request, CancellationToken cancellation)
    {
        if (!request.HasJsonContentType()) return default;
        try { return await request.ReadFromJsonAsync<T>(cancellation); }
        catch (JsonException) { return default; }
    }

    private sealed record Submission(string? WarehouseCode, string? Sku, int Delta);
    private sealed record Mapping(string? Destination);
}
