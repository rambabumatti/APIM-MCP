// ---------------------------------------------------------------------------
// MCP gateway smoke test: run in CI after every deployment, and by any team
// onboarding a new API. Exits non-zero on failure.
//
//   export MCP_ENDPOINT=https://<apim>.azure-api.net/reinsurance-mcp/mcp
//   export MCP_SCOPE=api://mcp-gateway/.default
//   az login            # or a workload identity / service principal in CI
//   dotnet run --project tools/McpSmokeTest
// ---------------------------------------------------------------------------
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

var endpoint = new Uri(Env("MCP_ENDPOINT"));
var scope = Env("MCP_SCOPE");
var expectedTools = new[] { "get-treaty", "search-treaties", "search-claims" };

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var ct = cts.Token;
var failures = new List<string>();

// Entra token for the gateway audience; APIM validates it in mcp-server-policy.xml.
var credential = new DefaultAzureCredential();
var http = new HttpClient(new BearerTokenHandler(credential, scope) { InnerHandler = new HttpClientHandler() })
{
    Timeout = TimeSpan.FromSeconds(30),
};
http.DefaultRequestHeaders.Add("x-correlation-id", $"smoke-{Guid.NewGuid():N}");

var transport = new HttpClientTransport(new HttpClientTransportOptions
{
    Endpoint = endpoint,
    TransportMode = HttpTransportMode.StreamableHttp,
    Name = "apim-mcp-smoke-test",
}, http, ownsHttpClient: true);

await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
Console.WriteLine($"Connected to {endpoint}");

// 1. Tool discovery: the exact tools we published must be present, with descriptions.
var tools = await client.ListToolsAsync(cancellationToken: ct);
foreach (var t in tools)
    Console.WriteLine($"  tool: {t.Name,-18} {t.Description}");

foreach (var name in expectedTools)
{
    var tool = tools.FirstOrDefault(t => t.Name == name);
    if (tool is null) failures.Add($"Missing tool '{name}'.");
    else if (string.IsNullOrWhiteSpace(tool.Description)) failures.Add($"Tool '{name}' has no description (LLMs need it).");
}

// 2. Happy path calls.
await Check("search-treaties", new() { ["lineOfBusiness"] = "Aviation", ["top"] = 5 }, expectError: false);
await Check("get-treaty", new() { ["treatyId"] = "TRT-2026-0003" }, expectError: false);
await Check("search-claims", new() { ["minIncurred"] = 5_000_000 }, expectError: false);

// 3. Guardrail: a call that the backend must reject should surface as a tool error, not a crash.
await Check("search-claims", new(), expectError: true);

if (failures.Count > 0)
{
    Console.Error.WriteLine($"\nFAILED ({failures.Count}):");
    failures.ForEach(f => Console.Error.WriteLine($"  - {f}"));
    return 1;
}

Console.WriteLine("\nAll checks passed.");
return 0;

async Task Check(string tool, Dictionary<string, object?> args, bool expectError)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var result = await client.CallToolAsync(tool, args, cancellationToken: ct);
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        var isError = result.IsError == true;
        Console.WriteLine($"  {tool} {JsonSerializer.Serialize(args)} -> {(isError ? "error" : "ok")} in {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"    {Truncate(text, 240)}");

        if (isError != expectError)
            failures.Add($"{tool}: expected {(expectError ? "an error" : "success")}, got {(isError ? "error" : "success")}: {Truncate(text, 200)}");
    }
    catch (Exception ex) when (expectError)
    {
        // Some gateways map a 4xx to a protocol error instead of an isError result; both are acceptable.
        Console.WriteLine($"  {tool} -> rejected as expected ({ex.GetType().Name})");
    }
    catch (Exception ex)
    {
        failures.Add($"{tool}: {ex.GetType().Name}: {ex.Message}");
    }
}

static string Env(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v
        ? v
        : throw new InvalidOperationException($"Set the {name} environment variable.");

static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

/// <summary>Adds a cached, auto-refreshed Entra bearer token to every request.</summary>
sealed class BearerTokenHandler(TokenCredential credential, string scope) : DelegatingHandler
{
    private AccessToken _token;
    private readonly SemaphoreSlim _lock = new(1, 1);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (_token.ExpiresOn < DateTimeOffset.UtcNow.AddMinutes(5))
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (_token.ExpiresOn < DateTimeOffset.UtcNow.AddMinutes(5))
                    _token = await credential.GetTokenAsync(new TokenRequestContext([scope]), ct);
            }
            finally { _lock.Release(); }
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token.Token);
        return await base.SendAsync(request, ct);
    }
}
