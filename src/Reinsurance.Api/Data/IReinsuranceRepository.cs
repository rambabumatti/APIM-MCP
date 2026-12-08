namespace Reinsurance.Api.Data;

/// <summary>
/// Seam for the real data source (PostgreSQL / Azure SQL / existing svc-treaty service).
/// The in-memory implementation exists so the kit runs end to end without a database.
/// </summary>
public interface IReinsuranceRepository
{
    Task<Treaty?> GetTreatyAsync(string treatyId, CancellationToken ct);
    Task<PagedResult<TreatySummary>> SearchTreatiesAsync(TreatySearch query, CancellationToken ct);
    Task<PagedResult<Claim>> SearchClaimsAsync(ClaimSearch query, CancellationToken ct);
}
