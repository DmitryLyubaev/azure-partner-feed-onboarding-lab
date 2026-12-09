using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Messaging.ServiceBus;

namespace Feed.Worker;

internal sealed record InventoryUpdate(string TrackingId, string WarehouseCode, string Sku, int Delta)
{
    public static bool IsTrackingId(string? value) => Guid.TryParseExact(value, "N", out _);
    public static bool IsCode(string? value) => value is not null &&
        Regex.IsMatch(value, @"\A[A-Z0-9][A-Z0-9-]{0,39}\z", RegexOptions.CultureInvariant);
    public static bool IsDelta(int value) => value is > 0 and <= 100_000;

    public static InventoryUpdate? Read(ServiceBusReceivedMessage message)
    {
        try
        {
            var update = message.Body.ToObjectFromJson<InventoryUpdate>(JsonSerializerOptions.Web);
            return update is not null && IsTrackingId(update.TrackingId) && update.TrackingId == message.CorrelationId &&
                IsCode(update.WarehouseCode) && IsCode(update.Sku) && IsDelta(update.Delta) ? update : null;
        }
        catch (JsonException) { return null; }
    }

    public static ServiceBusMessage Envelope(BinaryData body, string trackingId) => new(body)
    {
        MessageId = Guid.NewGuid().ToString("N"),
        CorrelationId = trackingId,
        ContentType = "application/json"
    };

    public ServiceBusMessage Envelope() => Envelope(BinaryData.FromObjectAsJson(this, JsonSerializerOptions.Web), TrackingId);
}
