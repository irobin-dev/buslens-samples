// Shared by BusLensSample.Api and BusLensSample.Worker (linked file). Transport/host settings per track.
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using MassTransit;
using AzureServiceBusTransport = MassTransit.AzureServiceBusTransport;
using Microsoft.Extensions.Configuration;

namespace BusLensSample;

public enum SampleTrack { Sdk, MassTransitV9, MassTransitV8, RabbitMq }

public static class SampleTransport
{
    public static SampleTrack GetTrack(IConfiguration config) =>
        Enum.TryParse<SampleTrack>(config["Messaging:Track"], ignoreCase: true, out var t) ? t : SampleTrack.Sdk;

    public static bool UsesServiceBus(SampleTrack t) => t is SampleTrack.MassTransitV9 or SampleTrack.MassTransitV8;

    /// <summary>
    /// Points MassTransit at the emulator: messaging on port 5672 (connection string "sb"),
    /// management on port 5300 (connection string "sb-admin", built by the AppHost).
    /// </summary>
    public static void ConfigureServiceBusHost(IServiceBusBusFactoryConfigurator cfg, IConfiguration config)
    {
        var messaging = config.GetConnectionString("sb")
            ?? throw new InvalidOperationException("Connection string 'sb' missing.");
        var admin = config.GetConnectionString("sb-admin")
            ?? throw new InvalidOperationException("Connection string 'sb-admin' missing.");

        var props = ServiceBusConnectionStringProperties.Parse(messaging);
        var hostAddress = new Uri($"sb://{props.Endpoint.Host}/");

        cfg.Host(hostAddress, new ServiceBusClient(messaging), new ServiceBusAdministrationClient(admin));

        if (messaging.Contains("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase))
        {
            // The emulator rejects any entity whose DefaultMessageTimeToLive exceeds 1 hour (400, SubCode 40000).
            // MassTransit defaults to 366 days, so the _error queue and Fault<T> topics were never created.
            AzureServiceBusTransport.Defaults.DefaultMessageTimeToLive = TimeSpan.FromHours(1);
            AzureServiceBusTransport.Defaults.BasicMessageTimeToLive = TimeSpan.FromHours(1);
        }
    }

    public static void ConfigureRabbitHost(IRabbitMqBusFactoryConfigurator cfg, IConfiguration config)
    {
        var cs = config.GetConnectionString("rabbit")
            ?? throw new InvalidOperationException("Connection string 'rabbit' missing.");
        cfg.Host(new Uri(cs));
    }
}
