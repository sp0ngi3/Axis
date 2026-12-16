using Axis.Application.Progress;
using Axis.Domain;
using Axis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Axis.Api.Endpoints;

public static class RoutineEndpoints
{
    public sealed record Definition(string Title, string? Description, List<string> Steps,
        Guid? GoalId, Guid? MilestoneId, decimal Points, bool Archived, Guid? Revision);
    public sealed record Check(DateOnly Day, Guid Revision, List<int> CheckedSteps);

    public static void MapRoutines(this WebApplication app)
    {
        var group = app.MapGroup("/api/routines");
        group.MapGet("/", async (DateOnly day, AxisDbContext db, CancellationToken ct) => new
        {
            routines = await db.Routines.AsNoTracking().OrderBy(r => r.Title).ToListAsync(ct),
            days = await db.RoutineDays.AsNoTracking().Where(d => d.Completed || d.Day == day)
                .OrderByDescending(d => d.Day).ToListAsync(ct)
        });
        group.MapPost("/", (Definition input, AxisDbContext db, CancellationToken ct) => Save(null, input, db, ct));
        group.MapPut("/{id:guid}", (Guid id, Definition input, AxisDbContext db, CancellationToken ct) => Save(id, input, db, ct));
        group.MapPut("/{id:guid}/check", CheckSteps);
    }

    private static async Task<IResult> Save(Guid? id, Definition input, AxisDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Title) || input.Steps is not { Count: > 0 }
            || input.Steps.Any(string.IsNullOrWhiteSpace) || input.Points < 0)
            return Results.BadRequest("Enter a title, steps and a non-negative reward.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var routine = id == null ? new Routine() : await db.Routines.FindAsync([id.Value], ct);
        if (routine == null) return Results.NotFound();
        if (id != null && routine.Revision != input.Revision) return Stale();

        if (input.GoalId is Guid goalId && !input.Archived)
        {
            var goal = await db.Goals.Include(g => g.Milestones).SingleOrDefaultAsync(g => g.Id == goalId, ct);
            if (goal?.Status != GoalStatus.Active || !ValidTarget(goal, input.MilestoneId, input.Points))
                return Results.BadRequest("Choose an active goal and a valid reward target.");
        }

        var steps = input.Steps.Select(s => s.Trim()).ToList();
        if (id == null) db.Routines.Add(routine);
        else if (!steps.SequenceEqual(routine.Steps))
            await db.RoutineDays.Where(d => d.RoutineId == id && !d.Completed).ExecuteDeleteAsync(ct);

        routine.Title = input.Title.Trim();
        routine.Description = input.Description?.Trim() ?? "";
        routine.Steps = steps;
        routine.GoalId = input.GoalId;
        routine.MilestoneId = input.GoalId == null ? null : input.MilestoneId;
        routine.Points = input.GoalId == null ? 0 : input.Points;
        routine.Archived = input.Archived;
        routine.Revision = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(routine);
    }

    private static IResult Stale() => Results.Conflict("Routine changed. Refresh before continuing.");

    private static bool UsesMilestones(Goal goal) =>
        goal.ProgressType is not (ProgressType.Manual or ProgressType.CountBased or ProgressType.MetricBased)
        && goal.Milestones.Count > 0;

    private static bool ValidTarget(Goal goal, Guid? milestoneId, decimal points) =>
        points == 0 || (UsesMilestones(goal)
            ? goal.Milestones.Any(m => m.Id == milestoneId && m.Status == MilestoneStatus.Active)
            : milestoneId == null);

    private static async Task<IResult> CheckSteps(Guid id, Check input, AxisDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var routine = await db.Routines.FindAsync([id], ct);
        if (routine == null || routine.Archived) return Results.NotFound();
        if (routine.Revision != input.Revision) return Stale();
        if (input.CheckedSteps == null || input.CheckedSteps.Any(i => i < 0 || i >= routine.Steps.Count)
            || input.CheckedSteps.Distinct().Count() != input.CheckedSteps.Count)
            return Results.BadRequest("Invalid checklist.");

        var day = await db.RoutineDays.SingleOrDefaultAsync(d => d.RoutineId == id && d.Day == input.Day, ct);
        if (day?.Completed == true) return Results.Ok(day);
        if (day == null)
        {
            day = new RoutineDay { RoutineId = id, Day = input.Day };
            db.RoutineDays.Add(day);
        }
        day.CheckedSteps = input.CheckedSteps;
        day.Completed = day.CheckedSteps.Count == routine.Steps.Count;
        if (day.Completed)
        {
            day.Title = routine.Title;
            day.GoalId = routine.GoalId;
            if (routine.GoalId is Guid goalId && routine.Points > 0)
            {
                var goal = await db.Goals.Include(g => g.Milestones).SingleOrDefaultAsync(g => g.Id == goalId, ct);
                if (goal?.Status != GoalStatus.Active || !ValidTarget(goal, routine.MilestoneId, routine.Points))
                    return Results.Conflict("Reward unavailable. Edit the linked goal or remove the reward.");
                day.Awarded = Award(goal, routine);
            }
        }
        routine.Revision = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(day);
    }

    private static decimal Award(Goal goal, Routine routine)
    {
        var milestone = goal.Milestones.SingleOrDefault(m => m.Id == routine.MilestoneId);
        var remaining = milestone == null ? goal.TargetValue - goal.CurrentValue : milestone.TargetValue - milestone.CurrentValue;
        var amount = Math.Clamp(remaining, 0, routine.Points);
        if (milestone == null) goal.CurrentValue += amount;
        else
        {
            milestone.CurrentValue += amount;
            if (milestone.CurrentValue >= milestone.TargetValue) milestone.Status = MilestoneStatus.Completed;
            goal.CurrentValue = ProgressCalculator.CalculateGoalProgress(goal);
        }
        return amount;
    }
}
