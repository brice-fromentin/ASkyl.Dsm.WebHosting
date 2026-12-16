using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.DSM.System;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Globalization.Extensions;
using Askyl.Dsm.WebHosting.Globalization.Resources;
using Askyl.Dsm.WebHosting.Ui.Client.Contracts;
using Askyl.Dsm.WebHosting.Ui.Client.Extensions;
using Askyl.Dsm.WebHosting.Ui.Client.Interfaces;
using Askyl.Dsm.WebHosting.Ui.Client.Services;
using FluentValidation;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Serilog;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

// Must be in wwwroot/
builder.Configuration.AddJsonFile(ApplicationConstants.SettingsFileName, optional: false, reloadOnChange: true);

Log.Logger = new LoggerConfiguration().ReadFrom.Configuration(builder.Configuration).CreateLogger();
builder.Logging.AddSerilog(dispose: true);

builder.Services.AddGlobalization();

builder.Services.AddScoped<ICultureManager, CultureManager>();

// Scoped: it depends on ICultureManager
builder.Services.AddScoped<AcceptLanguageHandler>();

builder.Services.AddHttpClient(ApplicationConstants.HttpClientName, client =>
{
    // The page's /adwh/ base: the server strips that path base before routing /api/...
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress);
    client.Timeout = TimeSpan.FromSeconds(ApplicationConstants.HttpClientTimeoutSeconds);
})
.AddHttpMessageHandler<AcceptLanguageHandler>();

// The same, with a wait that outlasts a site's longest shutdown: given up after 25 s, a stop still running read as failed
builder.Services.AddHttpClient(ApplicationConstants.SiteOperationHttpClientName, client =>
{
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress);
    client.Timeout = TimeSpan.FromSeconds(ApplicationConstants.SiteOperationTimeoutSeconds);
})
.AddHttpMessageHandler<AcceptLanguageHandler>();

builder.Services.AddFluentUIComponentsWithDefaults();

builder.Services.AddValidatorsFromAssemblyContaining<SharedResource>();

// DSM's HTTPS port, passed by the host page; the login page offers the HTTPS version of itself on it
var dsmHttpsPort = Int32.TryParse(Environment.GetEnvironmentVariable(ApplicationConstants.DsmHttpsPortEnvironmentVariable), out var parsedPort)
    && parsedPort > IPEndPoint.MinPort && parsedPort <= IPEndPoint.MaxPort ? parsedPort : SystemDefaults.DefaultHttpsPort;
builder.Services.AddSingleton(new DsmHttpsEndpoint(dsmHttpsPort));

// The loading overlay's clock, which counts a long wait out loud
builder.Services.AddSingleton(TimeProvider.System);

// Authentication state lives server-side in session cookies, not in client storage
builder.Services.AddSingleton<IAuthenticationService, AuthenticationService>();

builder.Services.AddScoped<INavigationGuard, AuthenticationNavigationGuard>();

builder.Services.AddScoped<IDotnetVersionService, DotnetVersionService>();
builder.Services.AddScoped<IFrameworkManagementService, FrameworkManagementService>();
builder.Services.AddScoped<IWebSiteHostingService, WebSiteHostingService>();
builder.Services.AddScoped<ILicenseService, LicenseService>();
builder.Services.AddScoped<IFileSystemService, FileSystemService>();
builder.Services.AddScoped<IDsmConnectionDiagnosticService, DsmConnectionDiagnosticService>();

builder.Services.AddScoped<ITreeContentService, TreeContentService>();

var host = builder.Build();

// Resolve CultureManager now, so CurrentUICulture is set before any page renders
using var scope = host.Services.CreateScope();
scope.ServiceProvider.GetRequiredService<ICultureManager>();

await host.RunAsync();
