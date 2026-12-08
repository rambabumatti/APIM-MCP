using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.HttpResults;
using Reinsurance.Api;
using Reinsurance.Api.Data;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Auth: only APIM (via its managed identity) may call this API directly.
// End users / agents authenticate to APIM; APIM authenticates to us.
// ---------------------------------------------------------------------------
const string GatewayPolicy = "ApimGatewayOnly";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var entra = builder.Configuration.GetSection("Entra");
        options.Authority = $"https://login.microsoftonline.com/{entra["TenantId"]}/v2.0";
        options.Audience = entra["Audience"];                 // e.g. api://reinsurance-api
        options.MapInboundClaims = false;
        // Accept both v1 and v2 issuers for the tenant.
        options.TokenValidationParameters.ValidIssuers =
        [
            $"https://login.microsoftonline.com/{entra["TenantId"]}/v2.0",
            $"https://sts.windows.net/{entra["TenantId"]}/",
        ];
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(GatewayPolicy, p => p
        .RequireAuthenticatedUser()
        // App role assigned to the APIM managed identity on the API's app registration.
        .RequireClaim("roles", builder.Configuration["Entra:RequiredAppRole"] ?? "Gateway.Invoke"));

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton<IReinsuranceRepository, InMemoryReinsuranceRepository>();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// Correlation: APIM forwards x-correlation-id (see mcp-server-policy.xml); echo it into logs.
app.Use(async (ctx, next) =>
{
    var correlationId = ctx.Request.Headers["x-correlation-id"].FirstOrDefault() ?? ctx.TraceIdentifier;
    ctx.Response.Headers["x-correlation-id"] = correlationId;
    using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
    {
        await next();
    }
});

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/healthz").AllowAnonymous();

const int MaxTop = 50;
const int DefaultTop = 20;

var api = app.MapGroup("/").RequireAuthorization(GatewayPolicy);

// operationIds below MUST match contracts/reinsurance-api.openapi.yaml; APIM maps them to MCP tools.
api.MapGet("/treaties/{treatyId}", async Task<Results<Ok<Treaty>, NotFound<ProblemDetailsBody>>> (
        string treatyId, IReinsuranceRepository repo, CancellationToken ct) =>
    {
        var treaty = await repo.GetTreatyAsync(treatyId.Trim(), ct);
        return treaty is null
            ? TypedResults.NotFound(new ProblemDetailsBody("Treaty not found",
                $"No treaty with id '{treatyId}'. Use search-treaties to find valid ids."))
            : TypedResults.Ok(treaty);
    })
    .WithName("get-treaty");

api.MapGet("/treaties", async Task<Results<Ok<PagedResult<TreatySummary>>, BadRequest<ProblemDetailsBody>>> (
        string? cedent, string? lineOfBusiness, int? inceptionYear, TreatyStatus? status, int? top,
        IReinsuranceRepository repo, CancellationToken ct) =>
    {
        if (inceptionYear is < 1990 or > 2100)
            return TypedResults.BadRequest(new ProblemDetailsBody("Invalid inceptionYear", "Use a four-digit year, e.g. 2026."));

        var query = new TreatySearch(Blank(cedent), Blank(lineOfBusiness), inceptionYear, status, ClampTop(top));
        return TypedResults.Ok(await repo.SearchTreatiesAsync(query, ct));
    })
    .WithName("search-treaties");

api.MapGet("/claims", async Task<Results<Ok<PagedResult<Claim>>, BadRequest<ProblemDetailsBody>>> (
        string? treatyId, ClaimStatus? status, DateOnly? lossDateFrom, DateOnly? lossDateTo, decimal? minIncurred, int? top,
        IReinsuranceRepository repo, CancellationToken ct) =>
    {
        if (lossDateFrom is not null && lossDateTo is not null && lossDateFrom > lossDateTo)
            return TypedResults.BadRequest(new ProblemDetailsBody("Invalid date range", "lossDateFrom must be on or before lossDateTo."));

        if (treatyId is null && status is null && lossDateFrom is null && lossDateTo is null && minIncurred is null)
            return TypedResults.BadRequest(new ProblemDetailsBody("Filter required",
                "Provide at least one filter (treatyId, status, lossDateFrom, lossDateTo or minIncurred)."));

        var query = new ClaimSearch(Blank(treatyId), status, lossDateFrom, lossDateTo, minIncurred, ClampTop(top));
        return TypedResults.Ok(await repo.SearchClaimsAsync(query, ct));
    })
    .WithName("search-claims");

app.Run();

static int ClampTop(int? top) => Math.Clamp(top ?? DefaultTop, 1, MaxTop);
static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

/// <summary>
/// Error body written for the model as much as for humans: 'detail' tells the agent how to recover.
/// </summary>
public sealed record ProblemDetailsBody(string Title, string Detail);

public partial class Program;
