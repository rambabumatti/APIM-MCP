namespace Reinsurance.Api;

// Response shapes are deliberately compact: every field here ends up in an LLM context window
// once APIM exposes the operation as an MCP tool. Prefer flat, self-describing fields.

public enum TreatyStatus { Draft, Bound, Expired, Cancelled }

public enum ClaimStatus { Open, Reserved, Paid, Closed }

public sealed record Treaty(
    string TreatyId,
    string Cedent,
    string LineOfBusiness,
    string TreatyType,          // e.g. "Quota Share", "Excess of Loss"
    DateOnly InceptionDate,
    DateOnly ExpiryDate,
    string Currency,
    decimal Limit,
    decimal Retention,
    decimal? CessionPercent,    // quota share only
    TreatyStatus Status,
    string Underwriter);

public sealed record TreatySummary(
    string TreatyId,
    string Cedent,
    string LineOfBusiness,
    string TreatyType,
    DateOnly InceptionDate,
    TreatyStatus Status);

public sealed record Claim(
    string ClaimId,
    string TreatyId,
    DateOnly LossDate,
    string LossDescription,
    string Currency,
    decimal Incurred,
    decimal Paid,
    decimal OutstandingReserve,
    ClaimStatus Status);

/// <summary>Uniform paged envelope so the model always knows whether results were truncated.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int ReturnedCount, bool Truncated);

public sealed record TreatySearch(
    string? Cedent,
    string? LineOfBusiness,
    int? InceptionYear,
    TreatyStatus? Status,
    int Top);

public sealed record ClaimSearch(
    string? TreatyId,
    ClaimStatus? Status,
    DateOnly? LossDateFrom,
    DateOnly? LossDateTo,
    decimal? MinIncurred,
    int Top);
