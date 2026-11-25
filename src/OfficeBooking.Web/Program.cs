using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OfficeBooking.Application;
using OfficeBooking.Infrastructure;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Web;
using OfficeBooking.Web.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorPages(o => o.Conventions.AuthorizeFolder("/Admin", AppPolicies.RequireAnyAdmin));
builder.Services.AddHealthChecks();
// Before AddInfrastructure: registers the signed-in ICurrentActor (Infrastructure only TryAdds the system actor).
builder.Services.AddAppAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddAppAuthorization(builder.Configuration);
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);

var app = builder.Build();

// Development/Testing: migrate + seed as configured (Database section). Production: migration bundle (ADR-014).
await app.Services.InitializeDatabaseAsync(app.Lifetime.ApplicationStopping);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

// Friendly 404/403/... pages for responses without a body (keeps the original status code).
app.UseStatusCodePagesWithReExecute("/status/{0}");
app.UseMiddleware<NegotiateHandshakeMiddleware>(); // no status page for NTLM/Kerberos handshake legs

app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthentication(); // includes user provisioning (UserProvisioningClaimsTransformation)
app.UseAuthorization();  // fallback policy: every endpoint needs a provisioned user unless [AllowAnonymous]; /Admin needs an admin role

// Anonymous by design: /health exposes no details; static assets are needed by the friendly 401/403 pages.
app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = HealthCheckResponseWriter.WriteAsync })
   .AllowAnonymous();
app.MapStaticAssets()
   .AllowAnonymous();
app.MapRazorPages()
   .WithStaticAssets();

await app.RunAsync();
