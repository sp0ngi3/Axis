using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Axis.Domain;
using Axis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Axis.Api.Endpoints;

public static partial class RoadmapEndpoints
{
    public sealed record JsonRequest(string Document, Guid? RoadmapId, string? Revision, bool Commit, string[]? ConfirmRemoved);
    private sealed record Document(int Version, string Title, string Description, string Color,
        string LayoutDirection, bool IsArchived, Step[] Items);
    private sealed record Step(string Key, string Title, string Description, string Status,
        Guid? GoalId, DateOnly? TargetDate, string[] DependsOn);

    private static readonly JsonSerializerOptions DocumentOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    // Include child changes even when only a connection changed.
    private static string Revision(Roadmap map) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            map.Id, map.UpdatedAt,
            Items = map.Items.OrderBy(i => i.Id).Select(i => new { i.Id, i.UpdatedAt, i.GoalId }),
            Edges = map.Connections.Select(c => c.Id).Order()
        })));

    private static string? Validate(Document doc)
    {
        if (doc.Version != 1) return "Expected version 1.";
        if (string.IsNullOrWhiteSpace(doc.Title) || doc.Title.Length > 200 || doc.Description.Length > 4000)
            return "Use a title of 1–200 characters and a description of at most 4000.";
        if (!Regex.IsMatch(doc.Color, @"^#[0-9a-fA-F]{6}\z") || doc.LayoutDirection is not ("Horizontal" or "Vertical"))
            return "Use a #RRGGBB color and Horizontal or Vertical layoutDirection.";

        var keys = new HashSet<string>();
        foreach (var item in doc.Items)
        {
            if (item == null || !Regex.IsMatch(item.Key, @"^[A-Za-z0-9_-]{1,100}\z") || !keys.Add(item.Key))
                return $"Invalid or duplicate step key '{item?.Key}'.";
            if (string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 240 || item.Description.Length > 4000)
                return $"Step {item.Key} needs a title of 1–240 characters and a description of at most 4000.";
            if (!Enum.GetNames<RoadmapItemStatus>().Contains(item.Status))
                return $"Unknown status for {item.Key}.";
        }

        var incoming = doc.Items.ToDictionary(i => i.Key, i => i.DependsOn.Length);
        var outgoing = keys.ToDictionary(key => key, _ => new List<string>());
        foreach (var item in doc.Items)
        {
            var seen = new HashSet<string>();
            foreach (var key in item.DependsOn)
            {
                if (key == null || !keys.Contains(key) || !seen.Add(key))
                    return $"Step {item.Key} has an unknown or repeated prerequisite '{key}'.";
                outgoing[key].Add(item.Key);
            }
        }
        var queue = new Queue<string>(keys.Where(key => incoming[key] == 0));
        while (queue.TryDequeue(out var key))
            foreach (var next in outgoing[key])
                if (--incoming[next] == 0) queue.Enqueue(next);
        var blocked = keys.FirstOrDefault(key => incoming[key] > 0);
        return blocked == null ? null : $"A dependency cycle blocks '{blocked}'. Check dependsOn.";
    }

    private static async Task<IResult> ProcessJsonAsync(JsonRequest request, AxisDbContext db, CancellationToken ct)
    {
        Document? doc;
        if (string.IsNullOrWhiteSpace(request.Document)) return Results.BadRequest("Enter a JSON document.");
        try
        {
            doc = JsonSerializer.Deserialize<Document>(request.Document, DocumentOptions);
        }
        catch (JsonException ex)
        {
            return Results.BadRequest($"Line {ex.LineNumber + 1}, {ex.Path}: {ex.Message}");
        }
        if (doc == null) return Results.BadRequest("Expected a roadmap object.");
        if (Validate(doc) is string error) return Results.BadRequest(error);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var map = request.RoadmapId == null ? new Roadmap() :
            await db.Roadmaps.Include(m => m.Items).Include(m => m.Connections).AsSplitQuery()
                .SingleOrDefaultAsync(m => m.Id == request.RoadmapId, ct);
        if (map == null) return Results.NotFound("Roadmap no longer exists.");
        if (request.RoadmapId != null && Revision(map) != request.Revision)
            return Results.Conflict("Someone edited this roadmap. Copy your draft and refresh before applying it.");

        var goals = await db.Goals.AsNoTracking().ToDictionaryAsync(g => g.Id, ct);
        var missing = doc.Items.FirstOrDefault(i => i.GoalId is Guid id && !goals.ContainsKey(id));
        if (missing != null) return Results.BadRequest($"Unknown goal for {missing.Key}. Use an existing goal ID or null.");

        var existing = map.Items.ToDictionary(i => i.Id.ToString());
        var nodes = doc.Items.ToDictionary(i => i.Key, i => existing.GetValueOrDefault(i.Key) ?? new RoadmapItem { RoadmapId = map.Id });
        var removed = existing.Where(pair => !nodes.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
        if (!request.Commit)
            return Results.Ok(new
            {
                doc.Title, doc.IsArchived,
                Added = nodes.Keys.Count(key => !existing.ContainsKey(key)),
                Removed = removed.Select(i => new { i.Id, i.Title, i.Status }),
                Items = doc.Items.Select(i => new { i.Key, i.Title, i.Status, i.DependsOn, i.TargetDate,
                    Goal = i.GoalId is Guid id ? goals[id].Title : null })
            });

        if (!removed.Select(i => i.Id.ToString()).ToHashSet().SetEquals(request.ConfirmRemoved ?? []))
            return Results.BadRequest("Review and confirm the removed nodes first.");

        Apply(map, new(doc.Title, doc.Description, doc.Color, doc.LayoutDirection, doc.IsArchived));
        map.GraphInitialized = true;
        map.UpdatedAt = DateTimeOffset.UtcNow;
        if (request.RoadmapId == null) db.Roadmaps.Add(map);
        db.RoadmapItems.RemoveRange(removed);
        var edges = new HashSet<(Guid Source, Guid Target)>();
        for (var index = 0; index < doc.Items.Length; index++)
        {
            var step = doc.Items[index];
            var node = nodes[step.Key];
            Apply(node, new(step.GoalId, step.Title, step.Description, Enum.Parse<RoadmapItemStatus>(step.Status),
                step.TargetDate, index, null), index);
            if (!existing.ContainsKey(step.Key)) db.RoadmapItems.Add(node);
            foreach (var key in step.DependsOn) edges.Add((nodes[key].Id, node.Id));
        }
        foreach (var edge in map.Connections.ToArray())
            if (!edges.Remove((edge.SourceItemId, edge.TargetItemId))) db.RoadmapConnections.Remove(edge);
        foreach (var group in edges.GroupBy(e => e.Target))
            AddIncomingConnections(db, map.Id, group.Key, group.Select(e => e.Source).ToArray());

        await db.SaveChangesAsync(ct);
        var saved = await db.Roadmaps.AsNoTracking().Include(m => m.Items).ThenInclude(i => i.Goal)
            .Include(m => m.Connections).AsSplitQuery().SingleAsync(m => m.Id == map.Id, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(ToResponse(saved));
    }
}
