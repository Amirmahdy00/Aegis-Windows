using Aegis.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Aegis Protection Service";
});

builder.Services.AddHostedService<Worker>();

await builder.Build().RunAsync();
