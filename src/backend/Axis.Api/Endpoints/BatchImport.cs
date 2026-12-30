using System.Text.Json;
using System.Text.Json.Serialization;
using Axis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Axis.Api.Endpoints;

internal static class BatchImport
{
    internal sealed record Request(string Document, bool Commit, int[]? Selected);
    internal sealed record Row<T>(int Index, T Item, bool Duplicate);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    internal static bool ValidLink(string? link) => string.IsNullOrWhiteSpace(link) ||
        (Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.Host.Length > 0);

    internal static async Task<IResult> Run<T, TItem, TEntity>(
        Request request, AxisDbContext db, Func<T, string?> validate,
        Func<T[], Task<Row<TItem>[]>> prepare, Func<TItem, TEntity> create,
        Func<TEntity, object> response, CancellationToken ct) where TEntity : class
    {
        if (string.IsNullOrWhiteSpace(request.Document)) return Results.BadRequest("Paste a JSON array.");
        T[]? entries;
        try
        {
            entries = JsonSerializer.Deserialize<T[]>(request.Document, Options);
        }
        catch (JsonException e)
        {
            return Results.BadRequest($"Line {e.LineNumber + 1}, {e.Path}: {e.Message}");
        }
        if (entries is not { Length: > 0 }) return Results.BadRequest("Include at least one entry.");
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i] == null) return Results.BadRequest($"Entry {i + 1} is empty.");
            if (validate(entries[i]) is string error) return Results.BadRequest($"Entry {i + 1}: {error}");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await prepare(entries);
        if (!request.Commit) return Results.Ok(rows);
        var fresh = rows.Where(row => !row.Duplicate).ToArray();
        if (fresh.Length == 0 || !fresh.Select(row => row.Index).SequenceEqual(request.Selected ?? []))
            return Results.Conflict("The set of new entries changed. Validate the batch again.");
        var entities = fresh.Select(row => create(row.Item)).ToList();
        db.Set<TEntity>().AddRange(entities);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(entities.Select(response));
    }
}
