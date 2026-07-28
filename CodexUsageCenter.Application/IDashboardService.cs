using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Application;

public interface IDashboardService
{
    Task<DashboardSnapshot> GetSnapshotAsync(
        DashboardQuery query,
        CancellationToken cancellationToken = default);
}
