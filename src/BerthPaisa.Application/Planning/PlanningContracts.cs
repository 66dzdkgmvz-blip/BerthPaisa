// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Planning;

namespace BerthPaisa.Application.Planning;

public sealed record CalculationSnapshot(Guid Id, Guid? ProfileId, string SubjectType, string SubjectId, string CalcName, string CalcVersion, string? Label, string InputsJson, string OutputsJson, DateTimeOffset CreatedUtc);

public sealed record GoalContribution(Guid Id, Guid GoalId, DateOnly Date, decimal Amount, string? Note);

public sealed record FormulaVersion(int Version, string Expression, DateTimeOffset CreatedUtc);

public sealed record DashboardLayout(Guid Id, string ScopeKey, string Name, string LayoutJson, bool IsActive);

/// <summary>Persistence port for budgets, schedules, goals, snapshots and dashboard layouts.</summary>
public interface IPlanningStore
{
    Task<IReadOnlyList<Budget>> BudgetsAsync(ProfileScope scope, bool includeArchived = false);
    Task SaveBudgetAsync(Budget b);
    Task ArchiveBudgetAsync(Guid id);

    Task<IReadOnlyList<Schedule>> SchedulesAsync(ProfileScope scope, bool includeInactive = false);
    Task SaveScheduleAsync(Schedule s, string? notes = null);
    Task DeleteScheduleAsync(Guid id);
    Task<IReadOnlyList<OccurrenceResolution>> ResolutionsAsync(ProfileScope scope, DateOnly from, DateOnly to);
    Task SetResolutionAsync(OccurrenceResolution r);
    Task ClearResolutionAsync(Guid scheduleId, DateOnly dueDate);
    Task<IReadOnlyList<ActualForMatching>> ActualsAsync(ProfileScope scope, DateOnly from, DateOnly to);

    Task<IReadOnlyList<Goal>> GoalsAsync(ProfileScope scope, bool includeArchived = false);
    /// <summary>Saves a goal. If the formula text changed, a new formula version is created (old versions are kept).</summary>
    Task<Goal> SaveGoalAsync(Goal g);
    Task<IReadOnlyList<FormulaVersion>> FormulaHistoryAsync(Guid goalId);
    Task<IReadOnlyList<GoalContribution>> ContributionsAsync(Guid goalId);
    Task AddContributionAsync(GoalContribution c);
    Task<decimal> ContributionTotalAsync(Guid goalId);

    Task AddSnapshotAsync(CalculationSnapshot s);
    Task<IReadOnlyList<CalculationSnapshot>> SnapshotsAsync(string subjectType, string subjectId, int limit = 50);

    Task<IReadOnlyList<DashboardLayout>> LayoutsAsync(string scopeKey);
    Task SaveLayoutAsync(DashboardLayout layout);
    Task DeleteLayoutAsync(Guid id);
}
