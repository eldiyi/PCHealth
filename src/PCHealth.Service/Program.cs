using PCHealth.Service;

// Servicio de Windows «PCHealth» (LocalSystem). También se puede ejecutar como programa de consola
// para probarlo: PCHealth.Service.exe (con PCHEALTH_PIPE y PCHEALTH_SERVICE_DB para no tocar lo real).
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = PCHealth.Core.Service.ServiceProtocol.ServiceName);
builder.Services.AddSingleton<ServiceState>();
builder.Services.AddSingleton<RequestHandler>();
builder.Services.AddHostedService<PipeWorker>();
builder.Services.AddHostedService<DailyMeasurementWorker>();
builder.Build().Run();
