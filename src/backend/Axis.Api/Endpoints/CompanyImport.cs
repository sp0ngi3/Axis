using Axis.Api.Contracts;
using Axis.Domain;
using Axis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Axis.Api.Endpoints;

internal static class CompanyImport
{
    private sealed record Office(string Name, string? City = null, string? Region = null, string? Country = null,
        string? Address = null, string? CareersUrl = null, string? VisaSponsorship = null, string? Notes = null,
        bool IsActive = true);

    private sealed record Profile(string Name, string? Website = null, string? CareersUrl = null,
        string? Industry = null, string? CompanySize = null, string? Headquarters = null, string? HeadquartersSource = null,
        string? Description = null, string? TechStack = null, string? VisaSponsorship = null, string? VisaNotes = null,
        bool RelocationSupport = false, string? Notes = null, int MyFitRating = 5, Office[]? Locations = null,
        string? Tier = null, string? TargetRole = null, string? ScoutingStatus = null, string? MainGap = null,
        string? CompensationNotes = null, string? StrategicValue = null, string? UsaOpportunity = null)
    {
        public string? Validate()
        {
            if (string.IsNullOrWhiteSpace(Name)) return "Company name is required.";
            if (MyFitRating is < 1 or > 10) return "myFitRating must be between 1 and 10.";
            if (!BatchImport.ValidLink(Website) || !BatchImport.ValidLink(CareersUrl) || !BatchImport.ValidLink(HeadquartersSource))
                return "Use complete HTTP or HTTPS links.";
            if (!string.IsNullOrWhiteSpace(Headquarters) && string.IsNullOrWhiteSpace(HeadquartersSource))
                return "Provide headquartersSource or omit headquarters if unconfirmed.";
            if (Tier is not (null or "S" or "A" or "B" or "C" or "D")) return "Invalid tier.";
            if (StrategicValue is not (null or "Low" or "Medium" or "High" or "VeryHigh")) return "Invalid strategicValue.";
            if (ScoutingStatus is not (null or "Researching" or "Monitoring" or "OpenRoles" or "NoSuitableRoles" or "Priority"))
                return "Invalid scoutingStatus.";
            if (!ValidVisa(VisaSponsorship)) return "Invalid visaSponsorship.";
            foreach (var office in Locations ?? [])
            {
                if (office == null || string.IsNullOrWhiteSpace(office.Name)) return "Each location needs a name.";
                if (!BatchImport.ValidLink(office.CareersUrl)) return $"Invalid careers URL for {office.Name}.";
                if (office.VisaSponsorship != "Inherit" && !ValidVisa(office.VisaSponsorship))
                    return $"Invalid visaSponsorship for {office.Name}.";
            }
            return null;
        }

        private static bool ValidVisa(string? value) => value is null or "Unknown" or "Yes" or "No" or "Limited";

        public CompanyRequest ToRequest()
        {
            var offices = (Locations ?? []).Select(o => new CompanyLocationRequest(o.Name, o.City, o.Region,
                o.Country, o.Address, o.CareersUrl, o.VisaSponsorship, o.Notes, o.IsActive)).ToArray();
            var opportunity = string.IsNullOrWhiteSpace(HeadquartersSource) ? UsaOpportunity :
                $"{UsaOpportunity}\nHQ source: {HeadquartersSource.Trim()}".Trim();
            return new CompanyRequest(Name, Website, CareersUrl, Industry, CompanySize, Headquarters,
                Description, TechStack, VisaSponsorship, VisaNotes, RelocationSupport, Notes, IsArchived: false,
                MyFitRating: MyFitRating, Locations: offices, Tier: Tier, TargetRole: TargetRole,
                ScoutingStatus: ScoutingStatus, MainGap: MainGap, CompensationNotes: CompensationNotes,
                StrategicValue: StrategicValue, UsaOpportunity: opportunity);
        }
    }

    public static Task<IResult> ProcessAsync(BatchImport.Request request, AxisDbContext db,
        Func<CompanyRequest, Company> create, Func<Company, object> response, CancellationToken ct) =>
        BatchImport.Run<Profile, CompanyRequest, Company>(request, db, profile => profile.Validate(),
            profiles => Prepare(profiles, db, ct), create, response, ct);

    private static async Task<BatchImport.Row<CompanyRequest>[]> Prepare(Profile[] profiles, AxisDbContext db, CancellationToken ct)
    {
        var existing = await db.Companies.AsNoTracking().Select(c => new { c.Name, c.Website }).ToListAsync(ct);
        var names = existing.Select(c => c.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var domains = existing.Select(c => DomainName(c.Website)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return profiles.Select((profile, index) =>
        {
            var name = profile.Name.Trim();
            var domain = DomainName(profile.Website);
            var duplicate = names.Contains(name) || (domain != null && domains.Contains(domain));
            if (!duplicate)
            {
                names.Add(name);
                if (domain != null) domains.Add(domain);
            }
            return new BatchImport.Row<CompanyRequest>(index, profile.ToRequest(), duplicate);
        }).ToArray();
    }

    private static string? DomainName(string? website)
    {
        if (!Uri.TryCreate(website?.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0) return null;
        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
    }
}
