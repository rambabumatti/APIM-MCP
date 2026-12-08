namespace Reinsurance.Api.Data;

public sealed class InMemoryReinsuranceRepository : IReinsuranceRepository
{
    private static readonly Treaty[] Treaties =
    [
        new("TRT-2026-0001", "Atlas Mutual", "Property Cat", "Excess of Loss",
            new(2026, 1, 1), new(2026, 12, 31), "USD", 50_000_000m, 10_000_000m, null, TreatyStatus.Bound, "j.morgan"),
        new("TRT-2026-0002", "Atlas Mutual", "Marine", "Quota Share",
            new(2026, 4, 1), new(2027, 3, 31), "USD", 25_000_000m, 0m, 40m, TreatyStatus.Bound, "a.chen"),
        new("TRT-2026-0003", "Northwind Re Cedent", "Aviation Hull", "Excess of Loss",
            new(2026, 7, 1), new(2027, 6, 30), "USD", 75_000_000m, 15_000_000m, null, TreatyStatus.Bound, "r.iyer"),
        new("TRT-2025-0114", "Contoso General", "Casualty", "Quota Share",
            new(2025, 1, 1), new(2025, 12, 31), "EUR", 20_000_000m, 0m, 25m, TreatyStatus.Expired, "a.chen"),
        new("TRT-2027-0002", "Contoso General", "Property Cat", "Excess of Loss",
            new(2027, 1, 1), new(2027, 12, 31), "EUR", 40_000_000m, 8_000_000m, null, TreatyStatus.Draft, "j.morgan"),
    ];

    private static readonly Claim[] Claims =
    [
        new("CLM-10021", "TRT-2026-0001", new(2026, 8, 29), "Hurricane wind damage, Gulf Coast portfolio",
            "USD", 18_500_000m, 6_000_000m, 12_500_000m, ClaimStatus.Reserved),
        new("CLM-10022", "TRT-2026-0001", new(2026, 9, 14), "Hail event, Texas commercial schedule",
            "USD", 2_300_000m, 2_300_000m, 0m, ClaimStatus.Paid),
        new("CLM-10040", "TRT-2026-0002", new(2026, 6, 2), "Cargo loss, container vessel fire",
            "USD", 4_100_000m, 1_000_000m, 3_100_000m, ClaimStatus.Open),
        new("CLM-10077", "TRT-2026-0003", new(2026, 10, 3), "Runway excursion, narrow-body hull damage",
            "USD", 22_000_000m, 0m, 22_000_000m, ClaimStatus.Open),
        new("CLM-09811", "TRT-2025-0114", new(2025, 3, 19), "Products liability settlement",
            "EUR", 1_750_000m, 1_750_000m, 0m, ClaimStatus.Closed),
    ];

    public Task<Treaty?> GetTreatyAsync(string treatyId, CancellationToken ct) =>
        Task.FromResult(Treaties.FirstOrDefault(t =>
            string.Equals(t.TreatyId, treatyId, StringComparison.OrdinalIgnoreCase)));

    public Task<PagedResult<TreatySummary>> SearchTreatiesAsync(TreatySearch q, CancellationToken ct)
    {
        var matches = Treaties
            .Where(t => q.Cedent is null || t.Cedent.Contains(q.Cedent, StringComparison.OrdinalIgnoreCase))
            .Where(t => q.LineOfBusiness is null || t.LineOfBusiness.Contains(q.LineOfBusiness, StringComparison.OrdinalIgnoreCase))
            .Where(t => q.InceptionYear is null || t.InceptionDate.Year == q.InceptionYear)
            .Where(t => q.Status is null || t.Status == q.Status)
            .OrderByDescending(t => t.InceptionDate)
            .Select(t => new TreatySummary(t.TreatyId, t.Cedent, t.LineOfBusiness, t.TreatyType, t.InceptionDate, t.Status));

        return Task.FromResult(Page(matches, q.Top));
    }

    public Task<PagedResult<Claim>> SearchClaimsAsync(ClaimSearch q, CancellationToken ct)
    {
        var matches = Claims
            .Where(c => q.TreatyId is null || string.Equals(c.TreatyId, q.TreatyId, StringComparison.OrdinalIgnoreCase))
            .Where(c => q.Status is null || c.Status == q.Status)
            .Where(c => q.LossDateFrom is null || c.LossDate >= q.LossDateFrom)
            .Where(c => q.LossDateTo is null || c.LossDate <= q.LossDateTo)
            .Where(c => q.MinIncurred is null || c.Incurred >= q.MinIncurred)
            .OrderByDescending(c => c.Incurred);

        return Task.FromResult(Page(matches, q.Top));
    }

    private static PagedResult<T> Page<T>(IEnumerable<T> source, int top)
    {
        // Take one extra row to detect truncation without a separate count query.
        var rows = source.Take(top + 1).ToList();
        var truncated = rows.Count > top;
        if (truncated) rows.RemoveAt(rows.Count - 1);
        return new PagedResult<T>(rows, rows.Count, truncated);
    }
}
