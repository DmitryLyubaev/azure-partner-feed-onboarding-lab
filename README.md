# Azure Partner Feed Onboarding Lab

A supplier submits a synthetic inventory adjustment for `WEST-02`. An Azure Functions v4 trigger finds no warehouse mapping and dead-letters the message. Support finds it by tracking ID, maps the warehouse to `DEPOT-WEST` and replays the original payload. SQLite commits the stock increment and the unique applied-update record together.

The .NET 10 isolated worker runs with the official Service Bus emulator and Azurite. The supplier and support endpoints are anonymous on a loopback-bound port for this local demo. Support searches a bounded batch in the dead-letter queue, which is enough for this single-message example.

## Run locally

Use an x64 machine with Docker Compose v2 and the .NET 10 SDK. Docker needs to run Linux containers. Review the [Service Bus emulator terms and setup](https://learn.microsoft.com/en-us/azure/service-bus-messaging/test-locally-with-service-bus-emulator) and the linked SQL Server terms. If you accept them, create an ignored `.env` file in the checkout with `ACCEPT_EULA=Y` and `EMULATOR_SQL_PASSWORD` set to a disposable SQL Server-compatible password. This password is only used by containers on the local Compose network.

Start the stack from the checkout. Leave this terminal open while running tests, especially when Docker runs inside WSL.

```sh
docker compose up --build
```

When the Functions host lists its routes, check the emulator from a second terminal. The health response should report `healthy`.

```sh
curl -fsS http://127.0.0.1:15309/health
dotnet test --project tests/Feed.Tests.csproj --configuration Release --output Detailed --show-stdout all
```

On Windows with Docker running inside WSL, run `wsl.exe docker compose up --build` from PowerShell and use `curl.exe` for the health check. The `dotnet test` command can run from a second PowerShell terminal with the Windows SDK.

The tests start with an empty warehouse map and stock. Before repeating the full demo, stop the foreground stack and run `docker compose down --volumes` from this checkout to clear the lab's synthetic state. Use the `wsl.exe` prefix for this command when Docker runs in WSL.

[Two-minute walkthrough](docs/walkthrough.md) · [Test results and CV bullet](docs/results.md)
