using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OfficeBooking.Application;
using OfficeBooking.Infrastructure;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Web;
using OfficeBooking.Web.Endpoints;
using OfficeBooking.Web.Logging;
using OfficeBooking.Web.Security;

var builder = WebApplication.CreateBuilder(args);

// IIS: server settings file outside the app folder (connection string, admin groups, log path) – ADR-028.
builder.Configuration.AddServerSettingsFile(Environment.GetEnvironmentVariable(ServerSettings.FileVariable));

// Serilog: console + rolling file (section Serilog) + system_logs (section SystemLogs) – ADR-009, ADR-026.
builder.AddAppLogging();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/Admin", AppPolicies.RequireAnyAdmin);
    // Not for Site Managers / Power Users (ADR-032; ADR-053: locations are Site Admin only); the services check the
    // site scope as well.
    o.Conventions.AuthorizeFolder("/Admin/Users", AppPolicies.RequireSiteOrGlobalAdmin);
    o.Conventions.AuthorizeFolder("/Admin/Policies", AppPolicies.RequireSiteOrGlobalAdmin);
    o.Conventions.AuthorizeFolder("/Admin/Logs", AppPolicies.RequireSiteOrGlobalAdmin);
    o.Conventions.AuthorizeFolder("/Admin/Audit", AppPolicies.RequireSiteOrGlobalAdmin);
    o.Conventions.AuthorizeFolder("/Admin/Sites", AppPolicies.RequireSiteOrGlobalAdmin);
}).AddMvcOptions(o => o.Filters.Add<AntiforgeryFailureMarker>()); // "page expired" text on the 400 page (PT-009)
builder.Services.AddHealthChecks();
// Before AddInfrastructure: registers the signed-in ICurrentActor (Infrastructure only TryAdds the system actor).
builder.Services.AddAppAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddAppAuthorization(builder.Configuration);
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
// Temporary demo login for the external PoC test – off unless DemoLogin:Enabled (ADR-023, ADR-044).
builder.Services.AddDemoLogin(builder.Configuration);
// T22: no Kestrel Server header, HSTS max-age, antiforgery cookie Secure + Strict (ADR-057).
builder.Services.AddHttpHardening(builder.WebHost, builder.Environment);

await using var app = builder.Build();

try
{
    app.Services.LogAdminConfiguration(); // ADR-025: config-sourced admin groups / bootstrap entries

    // Development/Testing: migrate + seed as configured (Database section). Production: migration bundle (ADR-014).
    await app.Services.InitializeDatabaseAsync(app.Lifetime.ApplicationStopping);
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    // Disposing the app (await using) flushes the log sinks, so this reaches file and database where possible.
    app.Logger.LogCritical(ex, "Application startup failed");
    throw;
}

// Demo tunnel only: client IP + https scheme from the loopback tunnel client, before anything logs or redirects.
app.UseDemoLoginForwardedHeaders();
// CSP, nosniff, frame and referrer policy etc. on every response, error pages included (T22, ADR-057).
app.UseSecurityHeaders();
// Outermost: one summary event per request, with the final status code (also for handled exceptions).
app.UseAppRequestLogging();
// Outside Development: static 500 page if even the friendly error page fails (e.g. database down – PT-002).
app.UseFallbackErrorPage(app.Environment);
// Outside Development: log unhandled exceptions once (Error + stack trace), then /Error page or ProblemDetails.
app.UseAppExceptionHandling();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// GET, HEAD and POST only – anything else 405 before authentication (PT-004).
app.UseAllowedMethodsOnly();

// Demo login only: no Windows auth handshake on a demo host; the dedicated demo site serves demo hosts only (T36h).
app.UseDemoHostGuard();

// Friendly 404/403/... pages for responses without a body (keeps the original status code).
app.UseStatusCodePagesWithReExecute("/status/{0}");
app.UseMiddleware<NegotiateHandshakeMiddleware>(); // no status page for NTLM/Kerberos handshake legs
app.UseNoNulInUrl(); // %00 in path or query → 400 instead of a database error (PT-011)

app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthentication(); // includes user provisioning (UserProvisioningClaimsTransformation)
app.UseAuthorization();  // fallback policy: every endpoint needs a provisioned user unless [AllowAnonymous]; /Admin needs an admin role
app.UseRateLimiter();    // demo login POST (ADR-044)

// Anonymous by design: /health exposes no details (GET/HEAD only – PT-003); static assets are needed by the friendly
// 401/403 pages.
app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = HealthCheckResponseWriter.WriteAsync })
   .WithMetadata(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]))
   .AllowAnonymous();
app.MapStaticAssets()
   .AllowAnonymous();
app.MapRazorPages()
   .WithStaticAssets();
app.MapFloorPlanEndpoints();
app.MapBrandingEndpoints();
app.MapDevEndpoints(); // Development/Testing only

await app.RunAsync();
