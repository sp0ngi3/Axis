using Axis.Domain;
using Axis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Axis.Api.Endpoints;

public static class SeriesEndpoints
{
    public sealed record Preview(Guid LifeAreaId, string Title, int Plans, int Templates, int Rules);
    public sealed record Confirmation(Preview Scope, string ConfirmationText, bool StopPermanently);

    public static void MapSeries(this WebApplication app)
    {
        var group = app.MapGroup("/api/activities/{id:guid}/retire");
        group.MapGet("/", async (Guid id, AxisDbContext db, CancellationToken ct) =>
        {
            var scope = await GetScope(id, db, ct);
            return scope == null ? Results.NotFound() : Results.Ok(scope);
        });

        group.MapPost("/", async Task<IResult> (Guid id, Confirmation request, AxisDbContext db, CancellationToken ct) =>
        {
            if (!request.StopPermanently || request.ConfirmationText != "REMOVE" || request.Scope == null)
                return Results.BadRequest("Confirm permanent removal.");

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var scope = await GetScope(id, db, ct);
            if (scope == null || scope != request.Scope)
                return Results.Conflict("The series changed. Review the removal again.");

            var templates = db.ActivityTemplates.Where(t => t.LifeAreaId == scope.LifeAreaId && t.Title == scope.Title);
            await db.RecurrenceRules.Where(r => templates.Any(t => t.Id == r.TemplateId)).ExecuteDeleteAsync(ct);
            await templates.ExecuteUpdateAsync(setters => setters.SetProperty(t => t.IsActive, false), ct);
            db.RetiredSeries.Add(new RetiredSeries { LifeAreaId = scope.LifeAreaId, Title = scope.Title });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<Preview?> GetScope(Guid id, AxisDbContext db, CancellationToken ct)
    {
        var activity = await db.LedgerActivities.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (activity == null) return null;
        var templates = db.ActivityTemplates.Where(t => t.LifeAreaId == activity.LifeAreaId && t.Title == activity.Title);
        var plans = db.Activities.Where(a => a.LifeAreaId == activity.LifeAreaId && a.Title == activity.Title &&
            (a.Status == ActivityStatus.Planned || a.Status == ActivityStatus.Moved));
        return new Preview(activity.LifeAreaId, activity.Title, await plans.CountAsync(ct),
            await templates.CountAsync(ct), await db.RecurrenceRules.CountAsync(r => templates.Any(t => t.Id == r.TemplateId), ct));
    }
}
