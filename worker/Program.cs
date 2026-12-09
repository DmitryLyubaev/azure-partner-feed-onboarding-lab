using Azure.Messaging.ServiceBus;
using Feed.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var host = new HostBuilder()
    .ConfigureFunctionsWebApplication()
    .ConfigureServices((context, services) =>
    {
        services.AddSingleton(_ => new ServiceBusClient(context.Configuration["InventoryBus"]
            ?? throw new InvalidOperationException("Configure the local InventoryBus endpoint.")));
        services.AddSingleton(_ => new InventoryStore(context.Configuration["StockDb"]
            ?? throw new InvalidOperationException("Configure the local StockDb file.")));
    })
    .Build();
await host.RunAsync();
