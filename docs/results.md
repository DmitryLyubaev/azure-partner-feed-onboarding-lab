# Local verification

Tested implementation commit `0a5cab7cc6ce2a2e31f93c3ad3b03fda8fffb6ed`.

The tests ran with xUnit and the .NET 10.0.201 SDK on Windows. Docker Compose ran the Linux containers in WSL, including the Azure Functions v4 isolated worker, Service Bus emulator 2.0.0, Azurite 3.35.0 and the emulator's SQL Server dependency. The worker stored stock and delivery state in SQLite.

| Check | Result |
| --- | --- |
| Trigger probe | Passed. The Functions trigger received an unmapped message and settled it in the Service Bus emulator's dead-letter subqueue with `WAREHOUSE_MAPPING_MISSING`. |
| Supplier submission and support lookup | Passed. The HTTP endpoint returned 202 with a tracking ID. Support found the `WEST-02` dead letter with that ID. Stock was 0 and the applied-update count was 0. |
| Mapping and replay | Passed. Mapping to `DEPOT-WEST` enabled the replay. The original dead letter was settled. Stock reached 5 and the applied-update count reached 1. |
| Duplicate delivery | Passed. The worker handled a third delivery with the original tracking ID. Stock stayed at 5 and the applied-update count stayed at 1. |

Two xUnit tests passed. The [two-minute walkthrough](walkthrough.md) gives the exact commands. The test used the local emulators throughout. Hosted Azure verification is deferred.

## CV bullet

- Built a .NET 10 Azure Functions onboarding lab that verified dead-letter triage and replay for a synthetic inventory feed against the official Service Bus emulator, with SQLite tests showing a duplicate delivery left stock unchanged.
