using System.Text.Json;
using System.Text.Json.Serialization;
using Axis.Api.Contracts;
using Axis.Domain;
using Axis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Axis.Api.Endpoints;

internal static class JobImport
{
    public sealed record Request(string Document, bool Commit, int[]? Selected);

    private sealed record Offer(
        string CompanyName, string PositionTitle, string? WorkMode = null, string? Status = null,
        string? EmploymentType = null, string? Location = null, string? Country = null,
        decimal? SalaryMin = null, decimal? SalaryMax = null, string? Currency = null,
        int? DesireRating = null, int? FitRating = null, int? Priority = null,
        string? CompanyUrl = null, string? PostingUrl = null, string? ApplicationUrl = null,
        string? Source = null, string? ContactName = null, string? ContactEmail = null,
        string? JobDescription = null, string? Notes = null, string? RoleRequirements = null,
        string? PreparationTopics = null, DateTimeOffset? DiscoveredAt = null,
        DateTimeOffset? AppliedAt = null, DateTimeOffset? DeadlineAt = null,
        DateTimeOffset? LastContactAt = null, DateTimeOffset? FollowUpAt = null, DateTimeOffset? DecisionAt = null)
    {
        public string? Validate()
        {
            if (string.IsNullOrWhiteSpace(CompanyName) || string.IsNullOrWhiteSpace(PositionTitle))
                return "Company name and position title are required.";
            if (WorkMode != null && !Enum.GetNames<JobWorkMode>().Contains(WorkMode)) return "Invalid workMode.";
            if (Status != null && !Enum.GetNames<JobApplicationStatus>().Contains(Status)) return "Invalid status.";
            if (SalaryMin < 0 || SalaryMax < 0 || SalaryMin > SalaryMax) return "Invalid salary range.";
            if ((SalaryMin != null || SalaryMax != null) && string.IsNullOrWhiteSpace(Currency))
                return "Include the currency for the salary or leave the salary in notes.";
            if (FitRating is < 1 or > 10 || DesireRating is < 1 or > 10 || Priority is < 1 or > 5)
                return "Use ratings from 1 to 10 and priority from 1 to 5.";
            foreach (var link in new[] { CompanyUrl, PostingUrl, ApplicationUrl })
                if (!string.IsNullOrWhiteSpace(link) && (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0))
                    return "Links must be complete HTTP or HTTPS URLs.";
            return null;
        }

        public JobApplicationRequest ToRequest(DateTimeOffset now, Guid? companyId) => new(
            CompanyName, PositionTitle, Status == null ? JobApplicationStatus.Scouted : Enum.Parse<JobApplicationStatus>(Status),
            WorkMode == null ? JobWorkMode.Unknown : Enum.Parse<JobWorkMode>(WorkMode),
            EmploymentType, Location, Country, SalaryMin, SalaryMax, Currency, DesireRating ?? 7, FitRating ?? 7,
            Priority ?? 3, CompanyUrl, PostingUrl, ApplicationUrl, Source, ContactName, ContactEmail, JobDescription,
            Notes, DiscoveredAt ?? now, AppliedAt, LastContactAt, FollowUpAt, DeadlineAt, DecisionAt,
            IsArchived: Status == "Archived", CompanyId: companyId, RoleRequirements: RoleRequirements,
            PreparationTopics: PreparationTopics);
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    private sealed record Identity(string CompanyName, string PositionTitle, string Location, string Country, string PostingUrl)
    {
        public bool Matches(Identity other)
        {
            if (PostingUrl.Length > 0 && other.PostingUrl.Length > 0)
                return PostingUrl.TrimEnd('/') == other.PostingUrl.TrimEnd('/');
            return Same(CompanyName, other.CompanyName) && Same(PositionTitle, other.PositionTitle)
                && Same(Location, other.Location) && Same(Country, other.Country);
        }

        private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<IResult> ProcessAsync(Request request, AxisDbContext db,
        Func<JobApplicationRequest, JobApplication> create, Func<JobApplication, object> response, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Document)) return Results.BadRequest("Paste an array of offers.");
        Offer[]? offers;
        try
        {
            offers = JsonSerializer.Deserialize<Offer[]>(request.Document, Options);
        }
        catch (JsonException e)
        {
            return Results.BadRequest($"Line {e.LineNumber + 1}, {e.Path}: {e.Message}");
        }
        if (offers is not { Length: > 0 }) return Results.BadRequest("Include at least one offer.");
        for (var i = 0; i < offers.Length; i++)
        {
            if (offers[i] == null) return Results.BadRequest($"Offer {i + 1} is empty.");
            if (offers[i].Validate() is string error) return Results.BadRequest($"Offer {i + 1}: {error}");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var known = await db.JobApplications.AsNoTracking().Select(j =>
            new Identity(j.CompanyName, j.PositionTitle, j.Location, j.Country, j.PostingUrl)).ToListAsync(ct);
        var companies = (await db.Companies.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync(ct))
            .ToLookup(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;
        var rows = offers.Select((offer, index) =>
        {
            var matches = companies[offer.CompanyName.Trim()];
            var item = offer.ToRequest(now, matches.Count() == 1 ? matches.First().Id : null);
            var identity = new Identity(item.CompanyName, item.PositionTitle, item.Location ?? "",
                item.Country ?? "", item.PostingUrl?.Trim() ?? "");
            var duplicate = known.Any(identity.Matches);
            if (!duplicate) known.Add(identity);
            return new { Index = index, Item = item, Duplicate = duplicate };
        }).ToArray();

        if (!request.Commit) return Results.Ok(rows);
        var fresh = rows.Where(row => !row.Duplicate).ToArray();
        if (fresh.Length == 0 || !fresh.Select(row => row.Index).SequenceEqual(request.Selected ?? []))
            return Results.Conflict("The set of new offers changed. Validate the batch again.");
        var jobs = fresh.Select(row => create(row.Item)).ToList();
        db.JobApplications.AddRange(jobs);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(jobs.Select(response));
    }
}
