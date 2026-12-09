# Two-minute walkthrough

Start the [local stack](../README.md) with fresh volumes before presenting. The xUnit test drives the same HTTP routes and broker as the demo.

```sh
dotnet test --project tests/Feed.Tests.csproj --configuration Release --output Detailed --show-stdout all --filter-method EmulatorTests.FunctionsTriggerMovesUnmappedMessageToRealDeadLetterQueue
dotnet test --project tests/Feed.Tests.csproj --configuration Release --output Detailed --show-stdout all --filter-method EmulatorTests.WestFeedCanBeDiagnosedReplayedAndDeduplicated
```

1. **0:00-0:25.** Show the trigger probe. A unique unmapped update goes through the real Functions trigger and appears in the emulator's dead-letter subqueue. The test verifies the settlement and reason.
2. **0:25-0:55.** The supplier submits five units of `SKU-100` for `WEST-02`. Compare the tracking ID printed on the HTTP 202 receipt with the ID printed on the dead-letter result. The reason is `WAREHOUSE_MAPPING_MISSING`. Stock and the applied-update count are both zero.
3. **0:55-1:30.** Support maps `WEST-02` to `DEPOT-WEST` and replays the message with the same tracking ID. The original dead letter is settled. Stock is now five and the applied-update count is one.
4. **1:30-2:00.** The test sends a duplicate through the emulator with a new broker message ID and the same tracking ID. The worker handles a third delivery. Stock stays at five and the applied-update count stays at one.

| Step | Route | Synthetic input |
| --- | --- | --- |
| Submit | `POST /api/updates` | `{"warehouseCode":"WEST-02","sku":"SKU-100","delta":5}` |
| Diagnose | `GET /api/support/deadletters/{trackingId}` | Tracking ID from the 202 response |
| Correct | `PUT /api/support/mappings/WEST-02` | `{"destination":"DEPOT-WEST"}` |
| Replay | `POST /api/support/replays/{trackingId}` | Tracking ID from the 202 response |
| Verify | `GET /api/support/updates/{trackingId}` | Read `stock`, `appliedUpdateCount` and `handledCount` |

SQLite deduplicates the inventory update by tracking ID. Replay sends before settling the original dead letter. If settlement needs a retry after the send, the same tracking ID prevents a second stock increment.
