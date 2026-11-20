using System.Net;
using LocalRag.Data.VectorStore;
using LocalRag.Orchestration;
using LocalRag.SyncState;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

var trustedProxyAddresses = builder.Configuration
    .GetSection("ForwardedHeaders:KnownProxies")
    .Get<string[]>() ?? [];
var trustedProxyIps = trustedProxyAddresses.Select(IPAddress.Parse).ToArray();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardLimit = 1;
    if (trustedProxyIps.Length == 0)
    {
        options.ForwardedHeaders = ForwardedHeaders.None;
        return;
    }

    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
    foreach (var trustedProxyIp in trustedProxyIps)
    {
        options.KnownProxies.Add(trustedProxyIp);
    }
});

builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor();

var syncStateConnectionString = builder.Configuration["SyncState:ConnectionString"] ?? "Data Source=localrag-sync.db";
var dataProtectionKeysPath = builder.Configuration["SyncState:DataProtectionKeysPath"] ?? "";

builder.Services.AddSyncState(syncStateConnectionString, dataProtectionKeysPath);
builder.Services.AddVectorStore(builder.Configuration);
builder.Services.AddOrchestration(builder.Configuration);

var app = builder.Build();

if (string.IsNullOrWhiteSpace(builder.Configuration["Sql:ConnectionString"]))
{
    app.Logger.LogWarning("SQL plugin functions are disabled because Sql:ConnectionString is empty.");
}

// Ensure the vector-store collection exists before serving traffic.
await app.Services.GetRequiredService<IVectorStore>().EnsureCollectionAsync(app.Lifetime.ApplicationStopping);

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

if (builder.Configuration.GetValue("Web:UseHttpsRedirection", true))
{
    app.UseHttpsRedirection();
}
app.UseStaticFiles();

app.UseRouting();

app.MapBlazorHub();
app.MapFallbackToPage("/_Host");

await app.RunAsync();
