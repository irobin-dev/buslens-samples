var builder = DistributedApplication.CreateBuilder(args);

// Sdk | MassTransitV9 | MassTransitV8 | RabbitMq  (see README.md, "Tracks")
var track = builder.Configuration["Messaging:Track"] ?? "MassTransitV8"; // the recommended track (docs/FINDINGS.md)

// Persistent lifetime keeps the emulator + SQL containers alive between AppHost runs.
// Tests set Messaging:EmulatorLifetime=Session for a fresh emulator per run.
var lifetime = builder.Configuration["Messaging:EmulatorLifetime"] == "Session"
    ? ContainerLifetime.Session
    : ContainerLifetime.Persistent;

var api = builder.AddProject<Projects.BusLensSample_Api>("api")
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", _ => new() { Url = "/swagger", DisplayText = "Swagger" })
    .WithEnvironment("Messaging__Track", track);
var worker = builder.AddProject<Projects.BusLensSample_Worker>("worker")
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", _ => new() { Url = "/swagger", DisplayText = "Swagger" })
    .WithEnvironment("Messaging__Track", track);

if (track.Equals("RabbitMq", StringComparison.OrdinalIgnoreCase))
{
    // Track C: local fallback. MassTransit creates all topology itself.
    var rabbit = builder.AddRabbitMQ("rabbit")
        .WithManagementPlugin()
        .WithLifetime(lifetime);

    api.WithReference(rabbit).WaitFor(rabbit);
    worker.WithReference(rabbit).WaitFor(rabbit);
}
else
{
    EndpointReference? adminEndpoint = null;

    var sb = builder.AddAzureServiceBus("sb")
        .RunAsEmulator(e =>
        {
            e.WithLifetime(lifetime);
            // Container port 5300 = management (ServiceBusAdministrationClient) + /health.
            adminEndpoint = e.GetEndpoint("emulatorhealth");
        });

    // Entities declared up front. Names match BusLensSample.Contracts.Entities and the MassTransit entity names.
    sb.AddServiceBusQueue("submit-order");
    sb.AddServiceBusQueue("faulty-order");
    var orderAccepted = sb.AddServiceBusTopic("order-accepted");
    orderAccepted.AddServiceBusSubscription("notification-sub");
    // Nobody reads audit-sub. The topic copies every event into it, so each OrderAccepted (including the successful
    // ones, which vanish from notification-sub once consumed) stays browsable in BusLens until the emulator's
    // 1-hour time-to-live expires it.
    orderAccepted.AddServiceBusSubscription("audit-sub");

    // Aspire 17.0.1 has no admin connection string (aspire#14041), so build one for port 5300.
    var sbAdmin = builder.AddConnectionString("sb-admin", ReferenceExpression.Create(
        $"Endpoint=sb://{adminEndpoint!.Property(EndpointProperty.Host)}:{adminEndpoint.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"));

    api.WithReference(sb).WithReference(sbAdmin).WaitFor(sb);
    worker.WithReference(sb).WithReference(sbAdmin).WaitFor(sb);

    // BusLens (https://github.com/irobin-dev/buslens): a local-only browser for the emulator (queues, topics,
    // subscriptions, DLQs, MassTransit _error queues), run from its public image. Fixed port 5180 so links can be
    // bookmarked; BusLens:Port=0 picks a random port. The BusLens.Hosting NuGet package does the same wiring in one
    // line (builder.AddBusLens("buslens", sb)); this spells it out so the sample needs only the image.
    var busLensPort = int.TryParse(builder.Configuration["BusLens:Port"], out var p) ? p : 5180;
    var messaging = new EndpointReference(sb.Resource, "emulator");
    var management = new EndpointReference(sb.Resource, "emulatorhealth");
    builder.AddContainer("buslens", "irobin-dev/buslens", "1.0.0")
        .WithImageRegistry("ghcr.io")
        .WithHttpEndpoint(port: busLensPort == 0 ? null : busLensPort, targetPort: 8080, name: "http")
        .WithEnvironment("ConnectionStrings__messaging", EmulatorConnectionString(messaging))
        .WithEnvironment("ConnectionStrings__management", EmulatorConnectionString(management))
        .WaitFor(sb)
        .WithHttpHealthCheck("/health")
        .WithUrlForEndpoint("http", u => u.DisplayText = "BusLens");
}

builder.Build().Run();

// The emulator's fixed key; BusLens refuses any connection string without UseDevelopmentEmulator=true.
static ReferenceExpression EmulatorConnectionString(EndpointReference endpoint) => ReferenceExpression.Create(
    $"Endpoint=sb://{endpoint.Property(EndpointProperty.Host)}:{endpoint.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;");
