using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using System.Net;

namespace Feed.Worker;

public sealed class FeedTrigger(InventoryStore store)
{
    public const string Queue = "inventory-feed";
    public const string MappingMissing = "WAREHOUSE_MAPPING_MISSING";

    [Function("ReceiveInventory")]
    public async Task Process(
        [ServiceBusTrigger(Queue, Connection = "InventoryBus", AutoCompleteMessages = false)] ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions, CancellationToken cancellation)
    {
        var update = InventoryUpdate.Read(message);
        if (update is null)
        {
            await Reject(message, actions, "INVALID_UPDATE", "The update or tracking ID is invalid.", cancellation);
            return;
        }

        var outcome = store.Handle(update);
        if (outcome == UpdateOutcome.MissingMapping)
            await Reject(message, actions, MappingMissing, "Warehouse code requires a mapping.", cancellation);
        else if (outcome == UpdateOutcome.ConflictingTrackingId)
            await Reject(message, actions, "TRACKING_ID_CONFLICT", "The tracking ID has a different update.", cancellation);
        else
            await actions.CompleteMessageAsync(message, cancellation);
    }

    [Function("Health")]
    public HttpResponseData Health(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "health")] HttpRequestData request) =>
        request.CreateResponse(HttpStatusCode.OK);

    private static Task Reject(ServiceBusReceivedMessage message, ServiceBusMessageActions actions,
        string reason, string description, CancellationToken cancellation) =>
        actions.DeadLetterMessageAsync(message, propertiesToModify: null, deadLetterReason: reason,
            deadLetterErrorDescription: description, cancellationToken: cancellation);
}
