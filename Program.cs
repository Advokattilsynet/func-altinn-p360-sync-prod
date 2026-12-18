using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using OpenTelemetry;
using func_altinn_p360_sync_prod.Models;
using func_altinn_p360_sync_prod.Services;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Azure.Security.KeyVault.Certificates;
using System.Security.Cryptography.X509Certificates;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

builder.Services.AddOpenTelemetry()
    .UseFunctionsWorkerDefaults()
    .UseAzureMonitorExporter();

// KeyVaultUri must come from app settings (ApimSettings__KeyVaultUri in Azure) since it's needed to reach Key Vault
var keyVaultUri = builder.Configuration["ApimSettings:KeyVaultUri"];
if (string.IsNullOrEmpty(keyVaultUri))
{
    throw new Exception("ApimSettings:KeyVaultUri is missing in configuration.");
}

// Add Key Vault as a configuration source BEFORE reading the rest of the settings,
// so secrets named e.g. "ApimSettings--P360Url" resolve to ApimSettings:P360Url
builder.Configuration.AddAzureKeyVault(
    new Uri(keyVaultUri),
    new DefaultAzureCredential());

var apimSettings = builder.Configuration.GetSection("ApimSettings").Get<ApimSettings>()
    ?? throw new Exception("ApimSettings is missing in configuration.");

// Get cert from Keyvault
X509Certificate2 cert;
try
{
    var secretClient = new SecretClient(
        new Uri(apimSettings.KeyVaultUri),
        new DefaultAzureCredential()
    );

    KeyVaultSecret certSecret = await secretClient.GetSecretAsync(apimSettings.CertName!);
    byte[] privateKeyBytes = Convert.FromBase64String(certSecret.Value);

    cert = X509CertificateLoader.LoadPkcs12(privateKeyBytes, null, X509KeyStorageFlags.MachineKeySet);
}
catch (Exception ex)
{
    Console.WriteLine($"Failed to load certificate from Key Vault: {ex.Message}");
    throw;
}

// HttpClient Altinn Storage (instances/data)
builder.Services.AddHttpClient(AltinnService.StorageClientName, client => {
    client.BaseAddress = new Uri(apimSettings.AltinnStorageUrl!);
})
.ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = new HttpClientHandler();
    handler.ClientCertificates.Add(cert);
    return handler;
});
// HttpClient Altinn API (complete instance)
builder.Services.AddHttpClient(AltinnService.ApiClientName, client => {
    client.BaseAddress = new Uri(apimSettings.AltinnApiUrl!);
})
.ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = new HttpClientHandler();
    handler.ClientCertificates.Add(cert);
    return handler;
});
builder.Services.AddTransient<AltinnService>();
// HttpClient Skarv
builder.Services.AddHttpClient<SkarvService>(client => {
    client.BaseAddress = new Uri(apimSettings.SkarvUrl!);
})
.ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = new HttpClientHandler();
    handler.ClientCertificates.Add(cert);
    return handler;
});
// HttpClient P360
builder.Services.AddHttpClient<P360Service>(client => {
    client.BaseAddress = new Uri(apimSettings.P360Url!);
})
.ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = new HttpClientHandler();
    handler.ClientCertificates.Add(cert);
    return handler;
});

builder.Services.AddSingleton<PdfMergeService>();

builder.Services.Configure<ApimSettings>(builder.Configuration.GetSection("ApimSettings")); // Bind settings to DI container for rest of the app

builder.Build().Run();
