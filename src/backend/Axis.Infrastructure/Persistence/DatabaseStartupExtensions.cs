using Axis.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Axis.Infrastructure.Persistence;

public static class DatabaseStartupExtensions
{
    public static async Task VerifyAxisDatabaseIntegrityAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AxisDbContext>();
        await VerifyDatabaseIntegrityAsync(dbContext, cancellationToken);
    }

    public static async Task InitializeAxisDatabaseAsync(
        this IServiceProvider services,
        bool seedData = false,
        bool verifyIntegrity = true,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AxisDbContext>();

        if (verifyIntegrity)
        {
            await VerifyDatabaseIntegrityAsync(dbContext, cancellationToken);
        }
        await dbContext.Database.EnsureCreatedAsync(cancellationToken);
        await ConfigureSqliteDurabilityAsync(dbContext, cancellationToken);
        var addedTemplateGoalLink = await EnsureAxisSchemaAsync(dbContext, cancellationToken);
        if (seedData)
        {
            await SeedDefaultsAsync(dbContext, cancellationToken);
            await SeedStarterPackAsync(dbContext, cancellationToken);
        }
        if (addedTemplateGoalLink || seedData)
        {
            await BackfillTemplateGoalLinksAsync(dbContext, cancellationToken);
        }
        await RemoveRetiredDsaStarterGoalAsync(dbContext, cancellationToken);
        await ReplaceOutdoorWalkWithStepsAsync(dbContext, cancellationToken);
        await RemoveFlexibleStudyRecurrencesAsync(dbContext, cancellationToken);
        await NormalizeDailyDecayRatesAsync(dbContext, cancellationToken);
        await NormalizeCheckInDurationsAsync(dbContext, cancellationToken);
        await RemoveDuplicateGeneratedActivitiesAsync(dbContext, cancellationToken);
        await SignalMetricBackfill.RunAsync(dbContext, cancellationToken);
        await InitializeRoadmapGraphsAsync(dbContext, cancellationToken);
        await MigrateDailyMeasurementsOutOfActivitiesAsync(dbContext, cancellationToken);
        await GenerateRollingRecurringActivitiesAsync(dbContext, 56, cancellationToken);
        await RemoveDuplicateGeneratedActivitiesAsync(dbContext, cancellationToken);
        await LinkStarterActivitiesToGoalsAsync(dbContext, cancellationToken);
    }

    public static async Task RefreshRollingRecurringActivitiesAsync(
        this IServiceProvider services,
        int horizonDays = 56,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AxisDbContext>();
        await GenerateRollingRecurringActivitiesAsync(dbContext, horizonDays, cancellationToken);
        await RemoveDuplicateGeneratedActivitiesAsync(dbContext, cancellationToken);
    }

    private static async Task VerifyDatabaseIntegrityAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var connectionString = dbContext.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        var connectionOptions = new SqliteConnectionStringBuilder(connectionString);
        if (connectionOptions.Mode == SqliteOpenMode.Memory || connectionOptions.DataSource == ":memory:")
        {
            return;
        }

        var databasePath = Path.GetFullPath(connectionOptions.DataSource);
        if (!File.Exists(databasePath))
        {
            var directory = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            return;
        }

        try
        {
            await dbContext.Database.OpenConnectionAsync(cancellationToken);
            await using var command = dbContext.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            var result = (await command.ExecuteScalarAsync(cancellationToken))?.ToString();
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Axis database integrity check failed: {result ?? "unknown SQLite error"}. The application stopped before making startup writes.");
            }
        }
        catch (SqliteException exception)
        {
            throw new InvalidOperationException("Axis database integrity check failed. The application stopped before making startup writes.", exception);
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    private static async Task ConfigureSqliteDurabilityAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;", cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON;", cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;", cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA wal_autocheckpoint=1000;", cancellationToken);
    }

    private static async Task<bool> EnsureAxisSchemaAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Countdowns" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Countdowns" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                "Title" TEXT NOT NULL,
                "Description" TEXT NOT NULL,
                "TargetAt" TEXT NOT NULL,
                "Category" TEXT NOT NULL,
                "Color" TEXT NOT NULL,
                "IsPinned" INTEGER NOT NULL,
                "IsArchived" INTEGER NOT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE INDEX IF NOT EXISTS "IX_Countdowns_TargetAt" ON "Countdowns" ("TargetAt");
            CREATE INDEX IF NOT EXISTS "IX_Countdowns_IsArchived" ON "Countdowns" ("IsArchived");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "PhysiqueEntries" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_PhysiqueEntries" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                "RecordedAt" TEXT NOT NULL,
                "Age" INTEGER NOT NULL,
                "Sex" TEXT NOT NULL,
                "HeightCm" TEXT NOT NULL,
                "WeightKg" TEXT NOT NULL,
                "WaistCm" TEXT NULL,
                "NeckCm" TEXT NULL,
                "HipCm" TEXT NULL,
                "BodyFatPercentOverride" TEXT NULL,
                "MuscleMassKg" TEXT NULL,
                "MoodScore" INTEGER NOT NULL,
                "Status" TEXT NOT NULL,
                "Notes" TEXT NOT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE INDEX IF NOT EXISTS "IX_PhysiqueEntries_RecordedAt" ON "PhysiqueEntries" ("RecordedAt");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "MoodEntries" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_MoodEntries" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL, "RecordedAt" TEXT NOT NULL,
                "Score" INTEGER NOT NULL, "Energy" INTEGER NOT NULL, "Stress" INTEGER NOT NULL,
                "Context" TEXT NOT NULL, "Notes" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_MoodEntries_RecordedAt" ON "MoodEntries" ("RecordedAt");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "DiaryEntries" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_DiaryEntries" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL, "OccurredAt" TEXT NOT NULL,
                "Title" TEXT NOT NULL, "Body" TEXT NOT NULL, "Tags" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_DiaryEntries_OccurredAt" ON "DiaryEntries" ("OccurredAt");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "RetiredSeries" (
                "LifeAreaId" TEXT NOT NULL, "Title" TEXT NOT NULL, PRIMARY KEY ("LifeAreaId", "Title")
            );
            CREATE TABLE IF NOT EXISTS "Routines" (
                "Id" TEXT PRIMARY KEY NOT NULL, "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "Title" TEXT NOT NULL, "Description" TEXT NOT NULL, "Steps" TEXT NOT NULL,
                "GoalId" TEXT, "MilestoneId" TEXT, "Points" TEXT NOT NULL, "Archived" INTEGER NOT NULL, "Revision" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS "RoutineDays" (
                "Id" TEXT PRIMARY KEY NOT NULL, "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "RoutineId" TEXT NOT NULL, "Day" TEXT NOT NULL, "CheckedSteps" TEXT NOT NULL,
                "Completed" INTEGER NOT NULL, "Title" TEXT NOT NULL, "GoalId" TEXT, "Awarded" TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_RoutineDays_RoutineId_Day" ON "RoutineDays" ("RoutineId", "Day");
            CREATE TABLE IF NOT EXISTS "LifeLessons" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_LifeLessons" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "Title" TEXT NOT NULL, "Content" TEXT NOT NULL, "Category" TEXT NOT NULL,
                "Source" TEXT NOT NULL, "IsPinned" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_LifeLessons_IsPinned" ON "LifeLessons" ("IsPinned");
            CREATE TABLE IF NOT EXISTS "SavingsEntries" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_SavingsEntries" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL, "RecordedAt" TEXT NOT NULL,
                "Amount" TEXT NOT NULL, "Note" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_SavingsEntries_RecordedAt" ON "SavingsEntries" ("RecordedAt");
            CREATE TABLE IF NOT EXISTS "WishlistItems" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_WishlistItems" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "Name" TEXT NOT NULL, "Description" TEXT NOT NULL, "Price" TEXT NOT NULL,
                "Priority" INTEGER NOT NULL, "IsPurchased" INTEGER NOT NULL, "PurchasedAt" TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_WishlistItems_IsPurchased" ON "WishlistItems" ("IsPurchased");
            CREATE INDEX IF NOT EXISTS "IX_WishlistItems_Priority" ON "WishlistItems" ("Priority");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "FocusNotes" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_FocusNotes" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "Title" TEXT NOT NULL, "Content" TEXT NOT NULL, "Label" TEXT NOT NULL,
                "Color" TEXT NOT NULL, "IsPinned" INTEGER NOT NULL, "IsArchived" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_FocusNotes_IsPinned" ON "FocusNotes" ("IsPinned");
            CREATE INDEX IF NOT EXISTS "IX_FocusNotes_IsArchived" ON "FocusNotes" ("IsArchived");
            CREATE INDEX IF NOT EXISTS "IX_FocusNotes_UpdatedAt" ON "FocusNotes" ("UpdatedAt");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Companies" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Companies" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "Name" TEXT NOT NULL, "Website" TEXT NOT NULL, "CareersUrl" TEXT NOT NULL,
                "Industry" TEXT NOT NULL, "CompanySize" TEXT NOT NULL, "Headquarters" TEXT NOT NULL,
                "Description" TEXT NOT NULL, "TechStack" TEXT NOT NULL,
                "VisaSponsorship" TEXT NOT NULL, "VisaNotes" TEXT NOT NULL,
                "RelocationSupport" INTEGER NOT NULL, "JobOffersChecked" INTEGER NOT NULL,
                "JobOffersCheckedAt" TEXT NULL, "MyFitRating" INTEGER NOT NULL,
                "Tier" TEXT NOT NULL, "TargetRole" TEXT NOT NULL, "ScoutingStatus" TEXT NOT NULL,
                "MainGap" TEXT NOT NULL, "CompensationNotes" TEXT NOT NULL,
                "StrategicValue" TEXT NOT NULL, "UsaOpportunity" TEXT NOT NULL,
                "Notes" TEXT NOT NULL, "IsArchived" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_Companies_Name" ON "Companies" ("Name");
            CREATE INDEX IF NOT EXISTS "IX_Companies_IsArchived" ON "Companies" ("IsArchived");

            CREATE TABLE IF NOT EXISTS "CompanyLocations" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_CompanyLocations" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "CompanyId" TEXT NOT NULL, "Name" TEXT NOT NULL,
                "City" TEXT NOT NULL, "Region" TEXT NOT NULL, "Country" TEXT NOT NULL,
                "Address" TEXT NOT NULL, "CareersUrl" TEXT NOT NULL,
                "VisaSponsorship" TEXT NOT NULL, "Notes" TEXT NOT NULL, "IsActive" INTEGER NOT NULL,
                CONSTRAINT "FK_CompanyLocations_Companies_CompanyId"
                    FOREIGN KEY ("CompanyId") REFERENCES "Companies" ("Id") ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS "IX_CompanyLocations_CompanyId_City_Country"
                ON "CompanyLocations" ("CompanyId", "City", "Country");
            CREATE INDEX IF NOT EXISTS "IX_CompanyLocations_IsActive" ON "CompanyLocations" ("IsActive");
            """, cancellationToken);

        var companyColumns = await ReadTableColumnsAsync(dbContext, "Companies", cancellationToken);
        if (!companyColumns.Contains("JobOffersChecked"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Companies\" ADD COLUMN \"JobOffersChecked\" INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }
        if (!companyColumns.Contains("MyFitRating"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Companies\" ADD COLUMN \"MyFitRating\" INTEGER NOT NULL DEFAULT 5;",
                cancellationToken);
        }
        if (!companyColumns.Contains("JobOffersCheckedAt"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Companies\" ADD COLUMN \"JobOffersCheckedAt\" TEXT NULL;",
                cancellationToken);
        }
        if (!companyColumns.Contains("Tier"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"Tier\" TEXT NOT NULL DEFAULT 'B';", cancellationToken);
        }
        if (!companyColumns.Contains("TargetRole"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"TargetRole\" TEXT NOT NULL DEFAULT '';", cancellationToken);
        }
        if (!companyColumns.Contains("ScoutingStatus"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"ScoutingStatus\" TEXT NOT NULL DEFAULT 'Researching';", cancellationToken);
        }
        if (!companyColumns.Contains("MainGap"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"MainGap\" TEXT NOT NULL DEFAULT '';", cancellationToken);
        }
        if (!companyColumns.Contains("CompensationNotes"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"CompensationNotes\" TEXT NOT NULL DEFAULT '';", cancellationToken);
        }
        if (!companyColumns.Contains("StrategicValue"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"StrategicValue\" TEXT NOT NULL DEFAULT 'Medium';", cancellationToken);
        }
        if (!companyColumns.Contains("UsaOpportunity"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"Companies\" ADD COLUMN \"UsaOpportunity\" TEXT NOT NULL DEFAULT '';", cancellationToken);
        }
        await dbContext.Database.ExecuteSqlRawAsync(
            """
            CREATE INDEX IF NOT EXISTS "IX_Companies_JobOffersChecked" ON "Companies" ("JobOffersChecked");
            CREATE INDEX IF NOT EXISTS "IX_Companies_MyFitRating" ON "Companies" ("MyFitRating");
            CREATE INDEX IF NOT EXISTS "IX_Companies_Tier" ON "Companies" ("Tier");
            CREATE INDEX IF NOT EXISTS "IX_Companies_ScoutingStatus" ON "Companies" ("ScoutingStatus");
            UPDATE "Companies"
            SET "JobOffersCheckedAt" = "UpdatedAt"
            WHERE "JobOffersChecked" = 1 AND "JobOffersCheckedAt" IS NULL;
            """,
            cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "JobApplications" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_JobApplications" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "CompanyId" TEXT NULL, "CompanyLocationId" TEXT NULL,
                "CompanyName" TEXT NOT NULL, "PositionTitle" TEXT NOT NULL,
                "Status" TEXT NOT NULL, "WorkMode" TEXT NOT NULL,
                "EmploymentType" TEXT NOT NULL, "Location" TEXT NOT NULL, "Country" TEXT NOT NULL,
                "SalaryMin" TEXT NULL, "SalaryMax" TEXT NULL, "Currency" TEXT NOT NULL,
                "DesireRating" INTEGER NOT NULL, "FitRating" INTEGER NOT NULL, "Priority" INTEGER NOT NULL,
                "CompanyUrl" TEXT NOT NULL, "PostingUrl" TEXT NOT NULL, "ApplicationUrl" TEXT NOT NULL,
                "Source" TEXT NOT NULL, "ContactName" TEXT NOT NULL, "ContactEmail" TEXT NOT NULL,
                "JobDescription" TEXT NOT NULL, "RoleRequirements" TEXT NOT NULL,
                "PreparationTopics" TEXT NOT NULL, "Notes" TEXT NOT NULL,
                "DiscoveredAt" TEXT NOT NULL, "AppliedAt" TEXT NULL, "LastContactAt" TEXT NULL,
                "FollowUpAt" TEXT NULL, "DeadlineAt" TEXT NULL, "DecisionAt" TEXT NULL,
                "IsArchived" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_Status" ON "JobApplications" ("Status");
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_Location" ON "JobApplications" ("Location");
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_DiscoveredAt" ON "JobApplications" ("DiscoveredAt");
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_FollowUpAt" ON "JobApplications" ("FollowUpAt");
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_IsArchived" ON "JobApplications" ("IsArchived");

            CREATE TABLE IF NOT EXISTS "JobApplicationStages" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_JobApplicationStages" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "JobApplicationId" TEXT NOT NULL, "Title" TEXT NOT NULL, "Status" TEXT NOT NULL,
                "Focus" TEXT NOT NULL, "Notes" TEXT NOT NULL,
                "ScheduledAt" TEXT NULL, "CompletedAt" TEXT NULL, "SortOrder" INTEGER NOT NULL,
                CONSTRAINT "FK_JobApplicationStages_JobApplications_JobApplicationId"
                    FOREIGN KEY ("JobApplicationId") REFERENCES "JobApplications" ("Id") ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS "IX_JobApplicationStages_JobApplicationId_SortOrder"
                ON "JobApplicationStages" ("JobApplicationId", "SortOrder");

            CREATE TABLE IF NOT EXISTS "JobPreparationItems" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_JobPreparationItems" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL,
                "JobApplicationStageId" TEXT NOT NULL, "Title" TEXT NOT NULL, "Notes" TEXT NOT NULL,
                "IsCompleted" INTEGER NOT NULL, "CompletedAt" TEXT NULL, "SortOrder" INTEGER NOT NULL,
                CONSTRAINT "FK_JobPreparationItems_JobApplicationStages_JobApplicationStageId"
                    FOREIGN KEY ("JobApplicationStageId") REFERENCES "JobApplicationStages" ("Id") ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS "IX_JobPreparationItems_JobApplicationStageId_SortOrder"
                ON "JobPreparationItems" ("JobApplicationStageId", "SortOrder");
            """, cancellationToken);

        var jobApplicationColumns = await ReadTableColumnsAsync(dbContext, "JobApplications", cancellationToken);
        if (!jobApplicationColumns.Contains("CompanyId"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"JobApplications\" ADD COLUMN \"CompanyId\" TEXT NULL;",
                cancellationToken);
        }
        if (!jobApplicationColumns.Contains("CompanyLocationId"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"JobApplications\" ADD COLUMN \"CompanyLocationId\" TEXT NULL;",
                cancellationToken);
        }
        if (!jobApplicationColumns.Contains("RoleRequirements"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"JobApplications\" ADD COLUMN \"RoleRequirements\" TEXT NOT NULL DEFAULT '';",
                cancellationToken);
        }
        if (!jobApplicationColumns.Contains("PreparationTopics"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"JobApplications\" ADD COLUMN \"PreparationTopics\" TEXT NOT NULL DEFAULT '';",
                cancellationToken);
        }
        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_CompanyId" ON "JobApplications" ("CompanyId");
            CREATE INDEX IF NOT EXISTS "IX_JobApplications_CompanyLocationId" ON "JobApplications" ("CompanyLocationId");
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "WikiPages" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_WikiPages" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                "Slug" TEXT NOT NULL,
                "Title" TEXT NOT NULL,
                "Category" TEXT NOT NULL,
                "Summary" TEXT NOT NULL,
                "Body" TEXT NOT NULL,
                "Sources" TEXT NOT NULL,
                "SortOrder" INTEGER NOT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WikiPages_Slug" ON "WikiPages" ("Slug");
            CREATE INDEX IF NOT EXISTS "IX_WikiPages_SortOrder" ON "WikiPages" ("SortOrder");
            """, cancellationToken);

        var templateColumns = await ReadTableColumnsAsync(dbContext, "ActivityTemplates", cancellationToken);
        var addedTemplateGoalLink = false;
        if (!templateColumns.Contains("GoalId"))
        {
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE \"ActivityTemplates\" ADD COLUMN \"GoalId\" TEXT NULL;", cancellationToken);
            addedTemplateGoalLink = true;
        }

        await dbContext.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_ActivityTemplates_GoalId\" ON \"ActivityTemplates\" (\"GoalId\");", cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Roadmaps" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Roadmaps" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                "Title" TEXT NOT NULL,
                "Description" TEXT NOT NULL,
                "Color" TEXT NOT NULL,
                "LayoutDirection" TEXT NOT NULL,
                "IsArchived" INTEGER NOT NULL,
                "GraphInitialized" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_Roadmaps_IsArchived" ON "Roadmaps" ("IsArchived");
            CREATE INDEX IF NOT EXISTS "IX_Roadmaps_UpdatedAt" ON "Roadmaps" ("UpdatedAt");

            CREATE TABLE IF NOT EXISTS "RoadmapItems" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_RoadmapItems" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                "RoadmapId" TEXT NOT NULL,
                "GoalId" TEXT NULL,
                "Title" TEXT NOT NULL,
                "Description" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "TargetDate" TEXT NULL,
                "SortOrder" INTEGER NOT NULL,
                CONSTRAINT "FK_RoadmapItems_Roadmaps_RoadmapId"
                    FOREIGN KEY ("RoadmapId") REFERENCES "Roadmaps" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_RoadmapItems_Goals_GoalId"
                    FOREIGN KEY ("GoalId") REFERENCES "Goals" ("Id") ON DELETE SET NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_RoadmapItems_RoadmapId_SortOrder"
                ON "RoadmapItems" ("RoadmapId", "SortOrder");
            CREATE INDEX IF NOT EXISTS "IX_RoadmapItems_GoalId" ON "RoadmapItems" ("GoalId");
            """, cancellationToken);

        var roadmapColumns = await ReadTableColumnsAsync(dbContext, "Roadmaps", cancellationToken);
        if (!roadmapColumns.Contains("LayoutDirection"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Roadmaps\" ADD COLUMN \"LayoutDirection\" TEXT NOT NULL DEFAULT 'Vertical';",
                cancellationToken);
        }
        if (!roadmapColumns.Contains("GraphInitialized"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Roadmaps\" ADD COLUMN \"GraphInitialized\" INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "RoadmapConnections" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_RoadmapConnections" PRIMARY KEY,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                "RoadmapId" TEXT NOT NULL,
                "SourceItemId" TEXT NOT NULL,
                "TargetItemId" TEXT NOT NULL,
                CONSTRAINT "FK_RoadmapConnections_Roadmaps_RoadmapId"
                    FOREIGN KEY ("RoadmapId") REFERENCES "Roadmaps" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_RoadmapConnections_RoadmapItems_SourceItemId"
                    FOREIGN KEY ("SourceItemId") REFERENCES "RoadmapItems" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_RoadmapConnections_RoadmapItems_TargetItemId"
                    FOREIGN KEY ("TargetItemId") REFERENCES "RoadmapItems" ("Id") ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS "IX_RoadmapConnections_RoadmapId"
                ON "RoadmapConnections" ("RoadmapId");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_RoadmapConnections_SourceItemId_TargetItemId"
                ON "RoadmapConnections" ("SourceItemId", "TargetItemId");
            """, cancellationToken);
        return addedTemplateGoalLink;
    }

    private static async Task InitializeRoadmapGraphsAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var roadmaps = await dbContext.Roadmaps
            .Include(roadmap => roadmap.Items)
            .Include(roadmap => roadmap.Connections)
            .AsSplitQuery()
            .Where(roadmap => !roadmap.GraphInitialized)
            .ToListAsync(cancellationToken);

        foreach (var roadmap in roadmaps)
        {
            var orderedItems = roadmap.Items
                .OrderBy(item => item.SortOrder)
                .ThenBy(item => item.CreatedAt)
                .ToList();

            if (roadmap.Connections.Count == 0)
            {
                for (var index = 1; index < orderedItems.Count; index++)
                {
                    dbContext.RoadmapConnections.Add(new RoadmapConnection
                    {
                        RoadmapId = roadmap.Id,
                        SourceItemId = orderedItems[index - 1].Id,
                        TargetItemId = orderedItems[index].Id
                    });
                }
            }

            roadmap.GraphInitialized = true;
            roadmap.LayoutDirection = NormalizeRoadmapDirection(roadmap.LayoutDirection);
        }

        if (roadmaps.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static string NormalizeRoadmapDirection(string? direction)
    {
        return string.Equals(direction, "Horizontal", StringComparison.OrdinalIgnoreCase)
            ? "Horizontal"
            : "Vertical";
    }

    private static async Task<HashSet<string>> ReadTableColumnsAsync(AxisDbContext dbContext, string tableName, CancellationToken cancellationToken)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = dbContext.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\");";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                columns.Add(reader.GetString(1));
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }

        return columns;
    }

    private static async Task BackfillTemplateGoalLinksAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var templates = await dbContext.ActivityTemplates.Where(template => template.GoalId == null).ToListAsync(cancellationToken);
        if (templates.Count == 0)
        {
            return;
        }

        var goals = await dbContext.Goals.AsNoTracking().ToListAsync(cancellationToken);
        foreach (var template in templates)
        {
            var goal = FindGoalForTemplate(template.Title, template.LifeAreaId, goals);
            if (goal is not null)
            {
                template.GoalId = goal.Id;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static Goal? FindGoalForTemplate(string templateTitle, Guid lifeAreaId, IReadOnlyCollection<Goal> goals)
    {
        var preferredTitles = templateTitle switch
        {
            "Creatine dose" => new[] { "Creatine saturation and maintenance" },
            "Desk mobility reset" => new[] { "Desk mobility and pain-control streak" },
            "Hypertrophy workout" => new[] { "Lean muscle recomposition" },
            "No alcohol check-in" => new[] { "Alcohol-free baseline" },
            "No vape check-in" => new[] { "Vape-free baseline" },
            "Diet check-in" => new[] { "Diet adherence for leanness" },
            "Grooming reset" => new[] { "Weekly grooming maintenance" },
            "DSA problem rep" => new[] { "DSA Job Prep" },
            "System design case study" => new[] { "System Design Study", "System design interview track" },
            _ => []
        };

        return preferredTitles
            .Select(title => goals.FirstOrDefault(goal => goal.LifeAreaId == lifeAreaId && goal.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(goal => goal is not null);
    }

    private static async Task SeedDefaultsAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        if (await dbContext.LifeAreas.AnyAsync(cancellationToken))
        {
            return;
        }

        var career = new LifeArea { Name = "Career", Description = "Deep work, interviews, projects, and job progress.", Color = "#3b82f6", Icon = "briefcase", PriorityWeight = 30, TargetScore = 80 };
        var fitness = new LifeArea { Name = "Fitness", Description = "Strength, cardio, body composition, and mobility.", Color = "#16a34a", Icon = "dumbbell", PriorityWeight = 20, TargetScore = 70 };
        var health = new LifeArea { Name = "Health", Description = "Sleep, recovery, stress, and baseline wellbeing.", Color = "#f59e0b", Icon = "heart-pulse", PriorityWeight = 20, TargetScore = 75 };
        var learning = new LifeArea { Name = "Learning", Description = "Courses, reading, deliberate practice, and skill growth.", Color = "#8b5cf6", Icon = "book-open", PriorityWeight = 15, TargetScore = 70 };
        var social = new LifeArea { Name = "Social Life", Description = "Friends, family, community, and relationships.", Color = "#ec4899", Icon = "users", PriorityWeight = 15, TargetScore = 65 };

        dbContext.LifeAreas.AddRange(career, fitness, health, learning, social);
        dbContext.ActivityTemplates.AddRange(
            new ActivityTemplate { LifeArea = career, Title = "Deep work block", Description = "Focused work on the current primary career goal.", DefaultDurationMinutes = 90, EnergyCost = LoadLevel.High, MentalLoad = LoadLevel.High, PhysicalLoad = LoadLevel.Low, DefaultPoints = 12 },
            new ActivityTemplate { LifeArea = fitness, Title = "Gym session", Description = "Strength or conditioning session.", DefaultDurationMinutes = 60, EnergyCost = LoadLevel.High, MentalLoad = LoadLevel.Low, PhysicalLoad = LoadLevel.High, DefaultPoints = 10 },
            new ActivityTemplate { LifeArea = health, Title = "Stretching", Description = "Low-pressure mobility maintenance.", DefaultDurationMinutes = 20, EnergyCost = LoadLevel.Low, MentalLoad = LoadLevel.Low, PhysicalLoad = LoadLevel.Low, DefaultPoints = 5 },
            new ActivityTemplate { LifeArea = social, Title = "Social check-in", Description = "Message, call, or meet someone intentionally.", DefaultDurationMinutes = 30, EnergyCost = LoadLevel.Medium, MentalLoad = LoadLevel.Medium, PhysicalLoad = LoadLevel.Low, DefaultPoints = 6 });

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedStarterPackAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var career = await GetOrCreateAreaAsync(dbContext, "Career", "Deep work, interviews, projects, and job progress.", "#00d5ff", "briefcase", 30, cancellationToken);
        var fitness = await GetOrCreateAreaAsync(dbContext, "Fitness", "Strength, cardio, body composition, muscle gain, leanness, and mobility.", "#66ffd4", "dumbbell", 24, cancellationToken);
        var health = await GetOrCreateAreaAsync(dbContext, "Health", "Sleep, recovery, supplements, alcohol, vaping, and baseline wellbeing.", "#ff4f8b", "heart-pulse", 22, cancellationToken);
        var learning = await GetOrCreateAreaAsync(dbContext, "Learning", "DSA, system design, deliberate practice, and interview skill.", "#d060e8", "book-open", 30, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        var today = DateOnly.FromDateTime(DateTimeOffset.Now.DateTime);
        var systemDesignGoal = await EnsureGoalAsync(dbContext, learning, new Goal
        {
            Title = "System design interview track",
            Description = "Build a repeatable interview toolkit: fundamentals, 30 design cases, trade-off drills, and spoken walkthroughs.",
            Priority = GoalPriority.Secondary,
            ProgressType = ProgressType.MilestoneBased,
            TargetValue = 100,
            Unit = "%",
            TargetDate = today.AddMonths(6),
            MaintenanceThreshold = 75,
            MaintenanceTargetPerWeek = 2
        }, cancellationToken);

        await EnsureMilestonesAsync(dbContext, systemDesignGoal, cancellationToken,
            ("Core fundamentals: capacity, latency, consistency, caching", 0, 1, "track", 1),
            ("30 system design cases", 0, 30, "cases", 2),
            ("10 verbal mock walkthroughs", 0, 10, "mocks", 3));

        var creatineGoal = await EnsureGoalAsync(dbContext, health, new Goal
        {
            Title = "Creatine saturation and maintenance",
            Description = "At 74 kg: optional loading is about 22 g/day split into 4 doses for 5-7 days. Simpler plan: 3-5 g/day, use 5 g here, saturation expected over roughly 3-4 weeks. Missing a day is low impact; long breaks slowly decay stores.",
            Priority = GoalPriority.Maintenance,
            ProgressType = ProgressType.Decay,
            CurrentValue = 0,
            TargetValue = 100,
            Unit = "%",
            MaintenanceThreshold = 85,
            MaintenanceTargetPerWeek = 6,
            DecayRatePercentPerWeek = 1.7m
        }, cancellationToken);

        var mobilityGoal = await EnsureGoalAsync(dbContext, fitness, new Goal
        {
            Title = "Desk mobility and pain-control streak",
            Description = "Daily 10-minute mobility is the default. Minimum useful floor: 2-3 days per week, but desk-work pain usually responds better to small daily sessions.",
            Priority = GoalPriority.Maintenance,
            ProgressType = ProgressType.Maintenance,
            TargetValue = 100,
            Unit = "%",
            MaintenanceThreshold = 80,
            MaintenanceTargetPerWeek = 6,
            DecayRatePercentPerWeek = 1.1m
        }, cancellationToken);

        var hypertrophyGoal = await EnsureGoalAsync(dbContext, fitness, new Goal
        {
            Title = "Lean muscle recomposition",
            Description = "Glow-up hypertrophy target: 4 hard sessions/week, roughly 10-16 challenging sets per muscle group/week, clean technique, progressive overload, and at least 1.6 g protein/kg/day.",
            Priority = GoalPriority.Secondary,
            ProgressType = ProgressType.Maintenance,
            TargetValue = 100,
            Unit = "%",
            MaintenanceThreshold = 85,
            MaintenanceTargetPerWeek = 4,
            DecayRatePercentPerWeek = 0.5m
        }, cancellationToken);

        if (hypertrophyGoal.MaintenanceTargetPerWeek == 3 && hypertrophyGoal.MaintenanceThreshold == 75)
        {
            hypertrophyGoal.Description = "Glow-up hypertrophy target: 4 hard sessions/week, roughly 10-16 challenging sets per muscle group/week, clean technique, progressive overload, and at least 1.6 g protein/kg/day.";
            hypertrophyGoal.MaintenanceTargetPerWeek = 4;
            hypertrophyGoal.MaintenanceThreshold = 85;
            hypertrophyGoal.DecayRatePercentPerWeek = 0.5m;
        }

        if (hypertrophyGoal.Description.Contains("reps in reserve", StringComparison.OrdinalIgnoreCase))
        {
            hypertrophyGoal.Description = "Glow-up hypertrophy target: 4 hard sessions/week, roughly 10-16 challenging sets per muscle group/week, clean technique, progressive overload, and at least 1.6 g protein/kg/day.";
        }

        _ = await EnsureGoalAsync(dbContext, health, new Goal
        {
            Title = "Weekly grooming maintenance",
            Description = "A practical weekly reset for hair, facial hair, brows, nails, and the small grooming tasks that need regular upkeep.",
            Priority = GoalPriority.Maintenance,
            ProgressType = ProgressType.Decay,
            TargetValue = 100,
            Unit = "% fresh",
            MaintenanceThreshold = 1,
            MaintenanceTargetPerWeek = 1,
            DecayRatePercentPerWeek = 14.3m
        }, cancellationToken);

        await EnsureGoalAsync(dbContext, health, new Goal
        {
            Title = "Alcohol-free baseline",
            Description = "Track no-alcohol days and drinks. A single planned exception after a long streak is data, not failure; repeated high-frequency drinking should visibly lower the score.",
            Priority = GoalPriority.Maintenance,
            ProgressType = ProgressType.Streak,
            TargetValue = 60,
            Unit = "days",
            MaintenanceThreshold = 80,
            MaintenanceTargetPerWeek = 5,
            DecayRatePercentPerWeek = 2.6m
        }, cancellationToken);

        await EnsureGoalAsync(dbContext, health, new Goal
        {
            Title = "Vape-free baseline",
            Description = "Track vape-free days. Recovery markers improve with time off nicotine; relapse frequency matters more than one isolated slip.",
            Priority = GoalPriority.Maintenance,
            ProgressType = ProgressType.Streak,
            TargetValue = 60,
            Unit = "days",
            MaintenanceThreshold = 80,
            MaintenanceTargetPerWeek = 5,
            DecayRatePercentPerWeek = 2.6m
        }, cancellationToken);

        var dietGoal = await EnsureGoalAsync(dbContext, fitness, new Goal
        {
            Title = "Diet adherence for leanness",
            Description = "Daily check-in for protein, calories, vegetables, and alcohol-free choices. Keep it boring enough to repeat.",
            Priority = GoalPriority.Maintenance,
            ProgressType = ProgressType.Maintenance,
            TargetValue = 180,
            Unit = "days",
            MaintenanceThreshold = 80,
            MaintenanceTargetPerWeek = 5,
            DecayRatePercentPerWeek = 1.4m
        }, cancellationToken);

        if (dietGoal.TargetValue == 100 && dietGoal.Unit == "%")
        {
            dietGoal.TargetValue = 180;
            dietGoal.Unit = "days";
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var legacyMuscleMetric = await dbContext.Metrics.FirstOrDefaultAsync(item => item.Name == "Muscle mass", cancellationToken);
        var hasLeanMassMetric = await dbContext.Metrics.AnyAsync(item => item.Name == "Lean mass", cancellationToken);
        if (legacyMuscleMetric is not null && !hasLeanMassMetric)
        {
            legacyMuscleMetric.Name = "Lean mass";
        }

        await EnsureMetricAsync(dbContext, fitness, hypertrophyGoal, "Body weight", "kg", MetricValueType.Number, 78, 1, 74, "Initial estimate from profile.", cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, hypertrophyGoal, "Waist circumference", "cm", MetricValueType.Number, null, 2, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, hypertrophyGoal, "Estimated body fat", "%", MetricValueType.Percentage, 12, 3, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, hypertrophyGoal, "Lean mass", "kg", MetricValueType.Number, null, 4, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, creatineGoal, "Creatine dose", "g", MetricValueType.Number, 5, 5, 5, "Default maintenance dose for 74 kg.", cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Alcohol drinks", "drinks", MetricValueType.Number, 0, 6, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Vape-free day", "0/1", MetricValueType.Boolean, 1, 7, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Mood", "1-10", MetricValueType.Rating, null, 8, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Protein intake", "g", MetricValueType.Number, 120, 9, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Sleep duration", "h", MetricValueType.Number, 8, 10, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "SPF 30+", "0/1", MetricValueType.Boolean, 1, 11, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Mobility session", "0/1", MetricValueType.Boolean, 1, 12, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, hypertrophyGoal, "Strength training session", "0/1", MetricValueType.Boolean, 1, 13, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Alcohol-free day", "0/1", MetricValueType.Boolean, 1, 14, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Diet adherence", "0/1", MetricValueType.Boolean, 1, 15, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Night retinoid", "0/1", MetricValueType.Boolean, 1, 16, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Flossing", "0/1", MetricValueType.Boolean, 1, 17, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Outdoor walk", "min", MetricValueType.Duration, 30, 18, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Calories", "kcal", MetricValueType.Number, null, 19, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Carbohydrates", "g", MetricValueType.Number, null, 20, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Fat intake", "g", MetricValueType.Number, null, 21, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, fitness, null, "Fiber intake", "g", MetricValueType.Number, null, 22, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Steps", "steps", MetricValueType.Number, 10000, 23, null, null, cancellationToken);
        await EnsureMetricAsync(dbContext, health, null, "Water consumed", "ml", MetricValueType.Number, 2600, 24, null, null, cancellationToken);

        if (!await dbContext.PhysiqueEntries.AnyAsync(cancellationToken))
        {
            dbContext.PhysiqueEntries.Add(new PhysiqueEntry
            {
                Age = 27,
                Sex = "Male",
                HeightCm = 175,
                WeightKg = 74,
                MoodScore = 5,
                Status = "Baseline",
                Notes = "Add waist and neck measurements to unlock Navy body-fat estimate."
            });
        }

        await EnsureCountdownAsync(dbContext, new Countdown
        {
            Title = "GTA VI release",
            Description = "Starter countdown using the currently announced Rockstar release date.",
            TargetAt = new DateTimeOffset(2026, 11, 19, 0, 0, 0, TimeSpan.Zero),
            Category = "Games",
            Color = "#ff2fa6",
            IsPinned = true
        }, cancellationToken);

        var creatineTemplate = await EnsureTemplateAsync(dbContext, health, "Creatine dose", "Take 5 g creatine monohydrate and log the metric. Loading option from the wiki: about 22 g/day split across 5-7 days.", 1, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 4, cancellationToken);
        var mobilityTemplate = await EnsureTemplateAsync(dbContext, fitness, "Desk mobility reset", "10 minutes: hip flexors, hamstrings, thoracic extension, pecs/neck, and one pain-free breathing/reset drill.", 10, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 6, cancellationToken);
        var strengthTemplate = await EnsureTemplateAsync(dbContext, fitness, "Hypertrophy workout", "Progressive resistance session. Aim for hard sets, clean reps, and logged progression.", 75, LoadLevel.High, LoadLevel.Medium, LoadLevel.High, 12, cancellationToken);
        var alcoholTemplate = await EnsureTemplateAsync(dbContext, health, "No alcohol check-in", "Log whether today stayed alcohol-free and how many drinks happened if not.", 1, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 5, cancellationToken);
        var vapeTemplate = await EnsureTemplateAsync(dbContext, health, "No vape check-in", "Log vape-free day status and any triggers.", 1, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 5, cancellationToken);
        var dietTemplate = await EnsureTemplateAsync(dbContext, fitness, "Diet check-in", "Protein target, calories, vegetables, and evening cravings check.", 1, LoadLevel.Low, LoadLevel.Medium, LoadLevel.Low, 6, cancellationToken);
        var dsaTemplate = await EnsureTemplateAsync(dbContext, learning, "DSA problem rep", "Solve or review DSA problems from your current study plan.", 75, LoadLevel.High, LoadLevel.High, LoadLevel.Low, 12, cancellationToken);
        var systemTemplate = await EnsureTemplateAsync(dbContext, learning, "System design case study", "Design one system aloud: requirements, scale, API, data model, architecture, bottlenecks, trade-offs.", 90, LoadLevel.High, LoadLevel.High, LoadLevel.Low, 12, cancellationToken);
        var sleepTemplate = await EnsureTemplateAsync(dbContext, health, "Sleep log", "Record the estimated number of hours slept. Axis evaluates the duration against an 8-hour target.", 1, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 4, cancellationToken);
        var spfTemplate = await EnsureTemplateAsync(dbContext, health, "SPF 30+", "Confirm broad-spectrum SPF 30+ use for exposed skin during daylight.", 1, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 3, cancellationToken);
        var retinoidTemplate = await EnsureTemplateAsync(dbContext, health, "Night retinoid", "Use a pea-sized amount at night on dry skin. Start 2-3 nights/week, moisturize, and reduce frequency if irritated.", 2, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 4, cancellationToken);
        var flossTemplate = await EnsureTemplateAsync(dbContext, health, "Floss teeth", "Clean between teeth once today; consistency matters more than perfect technique.", 3, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 3, cancellationToken);
        var groomingTemplate = await EnsureTemplateAsync(dbContext, health, "Grooming reset", "Weekly reset for hair, facial hair, brows, nails, and other grooming that is due.", 1, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 6, cancellationToken);
        _ = await EnsureTemplateAsync(dbContext, health, "Outdoor walk", "Low-intensity outdoor walk for movement, daylight, and recovery.", 30, LoadLevel.Low, LoadLevel.Low, LoadLevel.Low, 5, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        await EnsureRecurrenceAsync(dbContext, creatineTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, mobilityTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        var oldStrengthRule = await dbContext.RecurrenceRules.FirstOrDefaultAsync(rule => rule.TemplateId == strengthTemplate.Id && rule.Frequency == RecurrenceFrequency.Weekly && rule.DaysOfWeek == "Monday,Wednesday,Friday", cancellationToken);
        if (oldStrengthRule is not null) oldStrengthRule.DaysOfWeek = "Monday,Tuesday,Thursday,Saturday";
        await EnsureRecurrenceAsync(dbContext, strengthTemplate, RecurrenceFrequency.Weekly, 1, "Monday,Tuesday,Thursday,Saturday", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, alcoholTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, vapeTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, dietTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, sleepTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, spfTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, retinoidTemplate, RecurrenceFrequency.Weekly, 1, "Monday,Wednesday,Friday", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, flossTemplate, RecurrenceFrequency.Daily, 1, "", today, cancellationToken);
        await EnsureRecurrenceAsync(dbContext, groomingTemplate, RecurrenceFrequency.Weekly, 1, "Saturday", today, cancellationToken);
        await SeedWikiPagesAsync(dbContext, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task MigrateDailyMeasurementsOutOfActivitiesAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var measurementTitles = new[] { "Daily nutrition", "Steps", "Water intake" };
        var templates = await dbContext.ActivityTemplates
            .Where(template => measurementTitles.Contains(template.Title))
            .ToListAsync(cancellationToken);
        if (templates.Count == 0)
        {
            return;
        }

        foreach (var template in templates)
        {
            template.IsActive = false;
        }

        var templateIds = templates.Select(template => template.Id).ToList();
        var rules = await dbContext.RecurrenceRules
            .Where(rule => templateIds.Contains(rule.TemplateId))
            .ToListAsync(cancellationToken);
        var measurementActivities = await dbContext.Activities
            .Where(activity => activity.TemplateId != null && templateIds.Contains(activity.TemplateId.Value))
            .ToListAsync(cancellationToken);

        dbContext.RecurrenceRules.RemoveRange(rules);
        dbContext.Activities.RemoveRange(measurementActivities);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task ReplaceOutdoorWalkWithStepsAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var walkTemplate = await dbContext.ActivityTemplates.FirstOrDefaultAsync(item => item.Title == "Outdoor walk", cancellationToken);
        if (walkTemplate is not null)
        {
            walkTemplate.IsActive = false;
            var rules = await dbContext.RecurrenceRules.Where(rule => rule.TemplateId == walkTemplate.Id).ToListAsync(cancellationToken);
            dbContext.RecurrenceRules.RemoveRange(rules);
            var today = DateTime.Now.Date;
            var unresolvedCandidates = await dbContext.Activities
                .Where(activity => activity.TemplateId == walkTemplate.Id
                    && (activity.Status == ActivityStatus.Planned || activity.Status == ActivityStatus.Moved))
                .ToListAsync(cancellationToken);
            var unresolved = unresolvedCandidates
                .Where(activity => activity.PlannedStartAt is null || activity.PlannedStartAt.Value.LocalDateTime.Date >= today)
                .ToList();
            dbContext.Activities.RemoveRange(unresolved);
        }

        var walkMetric = await dbContext.Metrics.FirstOrDefaultAsync(item => item.Name == "Outdoor walk", cancellationToken);
        if (walkMetric is not null) walkMetric.IsActive = false;
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task<LifeArea> GetOrCreateAreaAsync(AxisDbContext dbContext, string name, string description, string color, string icon, int priorityWeight, CancellationToken cancellationToken)
    {
        var area = await dbContext.LifeAreas.FirstOrDefaultAsync(item => item.Name == name, cancellationToken);
        if (area is not null)
        {
            return area;
        }

        area = new LifeArea
        {
            Name = name,
            Description = description,
            Color = color,
            Icon = icon,
            PriorityWeight = priorityWeight,
            TargetScore = 80,
            IsActive = true
        };
        dbContext.LifeAreas.Add(area);
        return area;
    }

    private static async Task<Goal> EnsureGoalAsync(AxisDbContext dbContext, LifeArea area, Goal goal, CancellationToken cancellationToken)
    {
        var existing = await dbContext.Goals.Include(item => item.Milestones).FirstOrDefaultAsync(item => item.Title == goal.Title, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        goal.LifeAreaId = area.Id;
        dbContext.Goals.Add(goal);
        return goal;
    }

    private static async Task EnsureMilestonesAsync(AxisDbContext dbContext, Goal goal, CancellationToken cancellationToken, params (string Title, decimal Current, decimal Target, string Unit, int Order)[] milestones)
    {
        foreach (var milestone in milestones)
        {
            var exists = await dbContext.Milestones.AnyAsync(item => item.GoalId == goal.Id && item.Title == milestone.Title, cancellationToken);
            if (exists)
            {
                continue;
            }

            dbContext.Milestones.Add(new Milestone
            {
                GoalId = goal.Id,
                Title = milestone.Title,
                Type = MilestoneType.Count,
                CurrentValue = milestone.Current,
                TargetValue = milestone.Target,
                Unit = milestone.Unit,
                SortOrder = milestone.Order,
                Status = MilestoneStatus.Active
            });
        }
    }

    private static async Task<ActivityTemplate> EnsureTemplateAsync(AxisDbContext dbContext, LifeArea area, string title, string description, int minutes, LoadLevel energy, LoadLevel mental, LoadLevel physical, int points, CancellationToken cancellationToken)
    {
        var template = await dbContext.ActivityTemplates.FirstOrDefaultAsync(item => item.Title == title, cancellationToken);
        if (template is not null)
        {
            return template;
        }

        template = new ActivityTemplate
        {
            LifeAreaId = area.Id,
            Title = title,
            Description = description,
            DefaultDurationMinutes = minutes,
            EnergyCost = energy,
            MentalLoad = mental,
            PhysicalLoad = physical,
            DefaultPoints = points,
            IsActive = true
        };
        dbContext.ActivityTemplates.Add(template);
        return template;
    }

    private static async Task EnsureRecurrenceAsync(AxisDbContext dbContext, ActivityTemplate template, RecurrenceFrequency frequency, int interval, string daysOfWeek, DateOnly startDate, CancellationToken cancellationToken)
    {
        if (await dbContext.RetiredSeries.AnyAsync(s => s.LifeAreaId == template.LifeAreaId && s.Title == template.Title, cancellationToken))
            return;

        var exists = await dbContext.RecurrenceRules.AnyAsync(item => item.TemplateId == template.Id && item.Frequency == frequency && item.DaysOfWeek == daysOfWeek, cancellationToken);
        if (exists)
        {
            return;
        }

        dbContext.RecurrenceRules.Add(new RecurrenceRule
        {
            TemplateId = template.Id,
            Frequency = frequency,
            Interval = interval,
            DaysOfWeek = daysOfWeek,
            StartDate = startDate
        });
    }

    private static async Task EnsureStarterActivitiesAsync(AxisDbContext dbContext, DateOnly startDate, int days, CancellationToken cancellationToken, params ActivityTemplate[] templates)
    {
        var offset = DateTimeOffset.Now.Offset;
        var hourMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Creatine dose"] = 8,
            ["Desk mobility reset"] = 11,
            ["No alcohol check-in"] = 20,
            ["No vape check-in"] = 20,
            ["Diet check-in"] = 21,
            ["DSA problem rep"] = 18,
            ["System design case study"] = 19,
            ["Hypertrophy workout"] = 17,
            ["Sleep log"] = 8,
            ["SPF 30+"] = 8
        };

        for (var offsetDays = 0; offsetDays < days; offsetDays++)
        {
            var date = startDate.AddDays(offsetDays);
            foreach (var template in templates)
            {
                if (template.Title == "Hypertrophy workout" && date.DayOfWeek is not (DayOfWeek.Monday or DayOfWeek.Wednesday or DayOfWeek.Friday))
                {
                    continue;
                }

                if (template.Title == "System design case study" && date.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday or DayOfWeek.Saturday))
                {
                    continue;
                }

                var hour = hourMap.GetValueOrDefault(template.Title, 9);
                var plannedStart = new DateTimeOffset(date.ToDateTime(new TimeOnly(hour, 0)), offset);
                var exists = await dbContext.Activities.AnyAsync(item => item.TemplateId == template.Id && item.PlannedStartAt == plannedStart, cancellationToken);
                if (exists)
                {
                    continue;
                }

                dbContext.Activities.Add(new Activity
                {
                    LifeAreaId = template.LifeAreaId,
                    TemplateId = template.Id,
                    Title = template.Title,
                    Description = template.Description,
                    PlannedStartAt = plannedStart,
                    PlannedEndAt = plannedStart.AddMinutes(template.DefaultDurationMinutes),
                    DurationMinutes = template.DefaultDurationMinutes,
                    Status = ActivityStatus.Planned,
                    EnergyCost = template.EnergyCost,
                    MentalLoad = template.MentalLoad,
                    PhysicalLoad = template.PhysicalLoad,
                    Points = template.DefaultPoints
                });
            }
        }
    }

    private static async Task GenerateRollingRecurringActivitiesAsync(AxisDbContext dbContext, int horizonDays, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.Now.DateTime);
        var recentStart = today.AddDays(-2);
        var endDate = today.AddDays(Math.Max(1, horizonDays));
        var rules = await dbContext.RecurrenceRules
            .Include(rule => rule.Template)
            .Where(rule => rule.Template != null && rule.Template.IsActive)
            .Where(rule => dbContext.AvailableTemplates.Any(t => t.Id == rule.TemplateId))
            .ToListAsync(cancellationToken);

        foreach (var rule in rules)
        {
            if (rule.Template is null)
            {
                continue;
            }

            var plannedDates = ExpandRecurrence(rule, recentStart, endDate, GetDefaultHour(rule.Template)).ToList();
            if (plannedDates.Count == 0)
            {
                continue;
            }

            var existing = await dbContext.Activities
                .Where(activity => activity.TemplateId == rule.TemplateId && activity.PlannedStartAt != null)
                .Select(activity => activity.PlannedStartAt)
                .ToListAsync(cancellationToken);
            var existingKeys = existing
                .Where(value => value is not null)
                .Select(value => ToDayKey(value!.Value))
                .ToHashSet();

            foreach (var plannedStart in plannedDates)
            {
                var dayKey = ToDayKey(plannedStart);
                if (existingKeys.Contains(dayKey))
                {
                    continue;
                }

                dbContext.Activities.Add(new Activity
                {
                    LifeAreaId = rule.Template.LifeAreaId,
                    GoalId = rule.Template.GoalId,
                    TemplateId = rule.TemplateId,
                    Title = rule.Template.Title,
                    Description = rule.Template.Description,
                    PlannedStartAt = plannedStart,
                    PlannedEndAt = plannedStart.AddMinutes(rule.Template.DefaultDurationMinutes),
                    DurationMinutes = rule.Template.DefaultDurationMinutes,
                    Status = ActivityStatus.Planned,
                    EnergyCost = rule.Template.EnergyCost,
                    MentalLoad = rule.Template.MentalLoad,
                    PhysicalLoad = rule.Template.PhysicalLoad,
                    Points = rule.Template.DefaultPoints
                });
                existingKeys.Add(dayKey);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task LinkStarterActivitiesToGoalsAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var titleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Creatine dose"] = "Creatine saturation and maintenance",
            ["Desk mobility reset"] = "Desk mobility and pain-control streak",
            ["Hypertrophy workout"] = "Lean muscle recomposition",
            ["No alcohol check-in"] = "Alcohol-free baseline",
            ["No vape check-in"] = "Vape-free baseline",
            ["Diet check-in"] = "Diet adherence for leanness",
            ["Grooming reset"] = "Weekly grooming maintenance",
            ["System design case study"] = "System design interview track"
        };
        var goals = await dbContext.Goals.Where(goal => titleMap.Values.Contains(goal.Title)).ToDictionaryAsync(goal => goal.Title, cancellationToken);
        var activities = await dbContext.Activities.Where(activity => activity.GoalId == null && titleMap.Keys.Contains(activity.Title)).ToListAsync(cancellationToken);
        foreach (var activity in activities)
        {
            if (titleMap.TryGetValue(activity.Title, out var goalTitle) && goals.TryGetValue(goalTitle, out var goal)) activity.GoalId = goal.Id;
        }
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task RemoveFlexibleStudyRecurrencesAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var flexibleTemplates = await dbContext.ActivityTemplates
            .Where(template => template.Title == "DSA problem rep" || template.Title == "System design case study")
            .ToListAsync(cancellationToken);
        if (flexibleTemplates.Count == 0)
        {
            return;
        }

        var templateIds = flexibleTemplates.Select(template => template.Id).ToList();
        var rules = await dbContext.RecurrenceRules
            .Where(rule => templateIds.Contains(rule.TemplateId))
            .ToListAsync(cancellationToken);
        dbContext.RecurrenceRules.RemoveRange(rules);

        var now = DateTimeOffset.Now;
        var plannedStudyActivities = await dbContext.Activities
            .Where(activity =>
                activity.Status == ActivityStatus.Planned
                && (activity.Title == "DSA problem rep" || activity.Title == "System design case study"))
            .ToListAsync(cancellationToken);
        var futureGeneratedPlans = plannedStudyActivities
            .Where(activity =>
                activity.TemplateId is not null
                && templateIds.Contains(activity.TemplateId.Value)
                && (activity.PlannedStartAt is null || activity.PlannedStartAt >= now))
            .ToList();
        dbContext.Activities.RemoveRange(futureGeneratedPlans);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task RemoveRetiredDsaStarterGoalAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        const string retiredTitle = "DSA 250 list x6 repetitions";
        const string retiredDescription = "Finish a 250-problem DSA list six times: first pass for understanding, later passes for speed, recall, and interview fluency.";
        var candidates = await dbContext.Goals
            .Include(goal => goal.Milestones)
            .Where(goal => goal.Title == retiredTitle)
            .ToListAsync(cancellationToken);

        foreach (var goal in candidates)
        {
            var isStarter = goal.Description == retiredDescription
                || goal.Milestones.Any(milestone => milestone.Title == "Pass 1: understand 250 problems");
            if (!isStarter)
            {
                continue;
            }

            var milestoneIds = goal.Milestones.Select(milestone => milestone.Id).ToList();
            var activities = await dbContext.Activities
                .Where(activity => activity.GoalId == goal.Id || (activity.MilestoneId != null && milestoneIds.Contains(activity.MilestoneId.Value)))
                .ToListAsync(cancellationToken);
            foreach (var activity in activities)
            {
                activity.GoalId = null;
                activity.MilestoneId = null;
            }

            var metrics = await dbContext.Metrics.Where(metric => metric.GoalId == goal.Id).ToListAsync(cancellationToken);
            foreach (var metric in metrics)
            {
                metric.GoalId = null;
            }

            dbContext.Milestones.RemoveRange(goal.Milestones);
            dbContext.Goals.Remove(goal);
        }

        var wikiPage = await dbContext.WikiPages.FirstOrDefaultAsync(page => page.Slug == "dsa-system-design", cancellationToken);
        if (wikiPage is not null && wikiPage.Body.Contains("DSA is seeded as 250 problems x6 repetitions", StringComparison.Ordinal))
        {
            wikiPage.Summary = "Use flexible DSA and system design logs without a forced starter goal.";
            wikiPage.Body = """
                DSA practice is available as a flexible activity, without an automatically recreated 250 x6 goal. Create a goal only when you decide on the list, repetitions, and deadline you actually want. System design keeps its fundamentals, case practice, and spoken walkthrough structure.

                How to use Axis: log DSA problem reps whenever you study, attach them to a goal you created if useful, and use weekly/monthly reviews to check whether interview preparation is receiving enough time.
                """.Trim();
        }

        var dsaTemplate = await dbContext.ActivityTemplates.FirstOrDefaultAsync(template => template.Title == "DSA problem rep", cancellationToken);
        if (dsaTemplate is not null && dsaTemplate.Description.Contains("250 x6", StringComparison.OrdinalIgnoreCase))
        {
            dsaTemplate.Description = "Solve or review DSA problems from your current study plan.";
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task NormalizeDailyDecayRatesAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var dailyDefaults = new Dictionary<string, (decimal LegacyWeekly, decimal Daily)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Creatine saturation and maintenance"] = (12, 1.7m),
            ["Desk mobility and pain-control streak"] = (8, 1.1m),
            ["Lean muscle recomposition"] = (5, 0.7m),
            ["Alcohol-free baseline"] = (18, 2.6m),
            ["Vape-free baseline"] = (18, 2.6m),
            ["Diet adherence for leanness"] = (10, 1.4m)
        };

        var goals = await dbContext.Goals
            .Where(goal => dailyDefaults.Keys.Contains(goal.Title))
            .ToListAsync(cancellationToken);

        foreach (var goal in goals)
        {
            var defaults = dailyDefaults[goal.Title];
            if (goal.DecayRatePercentPerWeek == defaults.LegacyWeekly)
            {
                goal.DecayRatePercentPerWeek = defaults.Daily;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task NormalizeCheckInDurationsAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var checkInTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Creatine dose",
            "Desk mobility reset",
            "No alcohol check-in",
            "No vape check-in",
            "Diet check-in",
            "Daily nutrition",
            "Steps",
            "Water intake",
            "Sleep log",
            "SPF 30+",
            "Grooming reset"
        };

        var templates = await dbContext.ActivityTemplates
            .Where(template => checkInTitles.Contains(template.Title) && template.DefaultDurationMinutes != 1)
            .ToListAsync(cancellationToken);
        foreach (var template in templates)
        {
            template.DefaultDurationMinutes = 1;
        }

        var planned = await dbContext.Activities
            .Where(activity => activity.Status == ActivityStatus.Planned && checkInTitles.Contains(activity.Title) && activity.DurationMinutes != 1)
            .ToListAsync(cancellationToken);
        foreach (var activity in planned)
        {
            var start = activity.PlannedStartAt ?? DateTimeOffset.Now;
            activity.DurationMinutes = 1;
            activity.PlannedEndAt = start.AddMinutes(1);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task RemoveDuplicateGeneratedActivitiesAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        var generatedTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Creatine dose",
            "Desk mobility reset",
            "Hypertrophy workout",
            "No alcohol check-in",
            "No vape check-in",
            "Diet check-in",
            "Daily nutrition",
            "Steps",
            "Water intake",
            "Sleep log",
            "SPF 30+",
            "Grooming reset"
        };

        var candidates = await dbContext.Activities
            .Where(activity => generatedTitles.Contains(activity.Title))
            .ToListAsync(cancellationToken);

        var duplicates = candidates
            .GroupBy(activity => new
            {
                activity.LifeAreaId,
                Title = activity.Title.Trim().ToLowerInvariant(),
                Day = DateOnly.FromDateTime(GetActivitySortDate(activity).LocalDateTime)
            })
            .SelectMany(group => group
                .OrderBy(ActivityStatusRank)
                .ThenBy(GetActivitySortDate)
                .Skip(1)
                .Where(activity => string.IsNullOrWhiteSpace(activity.Notes)))
            .ToList();

        if (duplicates.Count == 0)
        {
            return;
        }

        dbContext.Activities.RemoveRange(duplicates);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static int ActivityStatusRank(Activity activity)
    {
        return activity.Status switch
        {
            _ when !string.IsNullOrWhiteSpace(activity.Notes) => -1,
            ActivityStatus.Completed => 0,
            ActivityStatus.Planned => 1,
            ActivityStatus.Moved => 2,
            ActivityStatus.Skipped => 3,
            ActivityStatus.Cancelled => 4,
            _ => 5
        };
    }

    private static DateTimeOffset GetActivitySortDate(Activity activity)
    {
        return activity.PlannedStartAt ?? activity.ActualStartAt ?? activity.CreatedAt;
    }

    private static IEnumerable<DateTimeOffset> ExpandRecurrence(RecurrenceRule rule, DateOnly from, DateOnly to, int hour)
    {
        var effectiveStart = rule.StartDate > from ? rule.StartDate : from;
        var effectiveEnd = rule.EndDate is not null && rule.EndDate < to ? rule.EndDate.Value : to;
        var time = new TimeOnly(Math.Clamp(hour, 0, 23), 0);
        var offset = DateTimeOffset.Now.Offset;

        for (var day = effectiveStart; day <= effectiveEnd; day = day.AddDays(1))
        {
            if (OccursOn(rule, day))
            {
                yield return new DateTimeOffset(day.ToDateTime(time), offset);
            }
        }
    }

    private static bool OccursOn(RecurrenceRule rule, DateOnly day)
    {
        var interval = Math.Max(1, rule.Interval);
        var daysSinceStart = day.DayNumber - rule.StartDate.DayNumber;
        if (daysSinceStart < 0)
        {
            return false;
        }

        return rule.Frequency switch
        {
            RecurrenceFrequency.Daily => daysSinceStart % interval == 0,
            RecurrenceFrequency.Weekly => daysSinceStart / 7 % interval == 0 && ParseDaysOfWeek(rule).Contains(day.DayOfWeek),
            RecurrenceFrequency.Monthly => MonthsBetween(rule.StartDate, day) % interval == 0 && day.Day == rule.StartDate.Day,
            _ => false
        };
    }

    private static HashSet<DayOfWeek> ParseDaysOfWeek(RecurrenceRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.DaysOfWeek))
        {
            return [rule.StartDate.DayOfWeek];
        }

        return rule.DaysOfWeek
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Enum.TryParse<DayOfWeek>(value, true, out var day) ? day : (DayOfWeek?)null)
            .Where(day => day is not null)
            .Select(day => day!.Value)
            .DefaultIfEmpty(rule.StartDate.DayOfWeek)
            .ToHashSet();
    }

    private static int MonthsBetween(DateOnly start, DateOnly day)
    {
        return (day.Year - start.Year) * 12 + day.Month - start.Month;
    }

    private static string ToDayKey(DateTimeOffset value)
    {
        return DateOnly.FromDateTime(value.LocalDateTime).ToString("yyyy-MM-dd");
    }

    private static int GetDefaultHour(ActivityTemplate template)
    {
        return template.Title switch
        {
            "Creatine dose" => 8,
            "Desk mobility reset" => 11,
            "Hypertrophy workout" => 17,
            "DSA problem rep" => 18,
            "System design case study" => 19,
            "No alcohol check-in" => 20,
            "No vape check-in" => 20,
            "Diet check-in" => 21,
            "Night retinoid" => 22,
            "Floss teeth" => 22,
            "Outdoor walk" => 13,
            "Daily nutrition" => 21,
            "Steps" => 20,
            "Water intake" => 21,
            "Sleep log" => 22,
            "SPF 30+" => 8,
            "Grooming reset" => 10,
            _ => 9
        };
    }

    private static async Task EnsureMetricAsync(AxisDbContext dbContext, LifeArea area, Goal? goal, string name, string unit, MetricValueType valueType, decimal? targetValue, int sortOrder, decimal? initialValue, string? initialNote, CancellationToken cancellationToken)
    {
        var metric = await dbContext.Metrics.FirstOrDefaultAsync(item => item.Name == name, cancellationToken);
        if (metric is null)
        {
            metric = new Metric
            {
                LifeAreaId = area.Id,
                GoalId = goal?.Id,
                Name = name,
                Unit = unit,
                ValueType = valueType,
                TargetValue = targetValue,
                SortOrder = sortOrder,
                IsActive = true
            };
            dbContext.Metrics.Add(metric);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        if (initialValue is not null && !await dbContext.MetricEntries.AnyAsync(entry => entry.MetricId == metric.Id, cancellationToken))
        {
            dbContext.MetricEntries.Add(new MetricEntry
            {
                MetricId = metric.Id,
                Value = initialValue.Value,
                Notes = initialNote ?? string.Empty
            });
        }
    }

    private static async Task EnsureCountdownAsync(AxisDbContext dbContext, Countdown countdown, CancellationToken cancellationToken)
    {
        if (await dbContext.Countdowns.AnyAsync(item => item.Title == countdown.Title, cancellationToken))
        {
            return;
        }

        dbContext.Countdowns.Add(countdown);
    }

    private static async Task SeedWikiPagesAsync(AxisDbContext dbContext, CancellationToken cancellationToken)
    {
        await EnsureWikiPageAsync(dbContext, "axis-start-here", "Start here: the simple Axis workflow", "Getting started", "Use four screens for almost everything: Today, Signals, Physique, and Goals.", """
            Start with Today when you want to see what is planned. Use Signals when you want the fastest workflow: choose a time range, scan the momentum graph and activity rows, then use Log now only after the confirmation appears. If a quick log was wrong, remove it under Recent quick logs.

            Use Physique when you have new measurements. Enter weight, waist, neck, and hip circumference; Axis calculates body-fat estimate, fat mass, lean mass, BMI, and FFMI. You do not need to calculate these yourself. Mood, status, and notes are optional context.

            Open Goals when you want the bigger picture. Click a goal card to see progress, recent history, linked metrics, and milestones. DSA and system design are flexible: log them when you actually study instead of treating every empty day as failure.

            The rest is optional power: Calendar is for planning exact times, Metrics is for detailed numeric history, Reviews is for reflection, and Backup protects the local database. You do not need those screens for a normal daily check-in.
            """, "", 0, cancellationToken);

        await EnsureWikiPageAsync(dbContext, "creatine-saturation", "Creatine saturation", "Health", "Use a daily creatine marker to build and preserve saturation.", """
            For your estimated 74 kg body weight, the aggressive loading option is about 22 g/day for 5-7 days, split into smaller doses. The simpler option is 3-5 g/day; Axis seeds 5 g/day because it is easy to remember and inside the common maintenance range.

            How to use Axis: complete the daily Creatine dose activity and log the Creatine dose metric. Missing 1-2 days after you are saturated should barely matter. Longer breaks should slowly show up through the decay goal; the default decay is intentionally gentle week to week, then visible across a month.
            """, "ISSN creatine position stand: https://pmc.ncbi.nlm.nih.gov/articles/PMC5469049/", 1, cancellationToken);

        await EnsureWikiPageAsync(dbContext, "mobility-desk-pain", "Mobility for desk-work pain", "Fitness", "Small daily sessions beat heroic occasional stretching.", """
            Axis seeds a 10-minute daily Desk mobility reset. Focus on pain-free ranges: hip flexors, hamstrings, thoracic extension, pecs, neck, and breathing. The minimum evidence-based floor for flexibility is 2-3 days/week, but daily work is usually more practical for desk stiffness.

            How to use Axis: mark the mobility activity done every day. If pain spikes, write it in notes instead of forcing intensity. A skipped day is not a disaster; repeated misses lower the maintenance score.
            """, "ACSM flexibility guidance summary: https://pmc.ncbi.nlm.nih.gov/articles/PMC13006343/", 2, cancellationToken);

        await EnsureWikiPageAsync(dbContext, "hypertrophy-lean", "Hypertrophy and leanness", "Fitness", "Lift hard, keep protein high, and measure waist plus body weight.", """
            The seeded plan uses three hypertrophy workouts per week. For muscle growth, progressive resistance training matters most. A useful protein target for you is around 120 g/day at 74 kg using the 1.6 g/kg/day evidence threshold; higher can be useful during calorie deficits.

            How to use Axis: log Body weight, Waist circumference, Estimated body fat, Protein intake, Mood, and workouts. The Physique page estimates body fat when you add waist and neck measurements, then derives fat mass and lean mass from weight.
            """, "ACSM resistance training overview: https://pmc.ncbi.nlm.nih.gov/articles/PMC12965823/ | Protein meta-analysis: https://pmc.ncbi.nlm.nih.gov/articles/PMC5867436/", 3, cancellationToken);

        await EnsureWikiPageAsync(dbContext, "alcohol-vape-recovery", "Alcohol and vape recovery", "Health", "Track abstinent days, not moral failure.", """
            Axis seeds no-alcohol and no-vape check-ins. If you usually drink a few beers daily, the first goal is visibility: how many drinks, which triggers, and how many alcohol-free days. For vaping, track vape-free days and triggers. One isolated slip after a long streak is not the same as returning to daily use; repeated slips should show up in the streak and decay signals.

            How to use Axis: each evening complete the check-ins, log Alcohol drinks, and log Vape-free day as 1 or 0. Reviews should look for patterns: weekends, stress, late nights, boredom, social settings.
            """, "CDC alcohol health: https://www.cdc.gov/alcohol/about-alcohol-use/index.html | WHO alcohol and cancer: https://www.who.int/europe/news/item/04-01-2023-no-level-of-alcohol-consumption-is-safe-for-our-health | CDC quitting smoking benefits: https://www.cdc.gov/tobacco/about/benefits-of-quitting.html", 4, cancellationToken);

        await EnsureWikiPageAsync(dbContext, "diet-recomposition", "Diet for recomposition", "Fitness", "Protein, calories, adherence, and alcohol reduction drive the body-comp trend.", """
            The Diet check-in is a daily guardrail: protein, calories, vegetables, and evening cravings. For a lean muscular look, the app should help you see whether body weight, waist, mood, and training are moving together.

            How to use Axis: log Protein intake and Body weight often enough to see the weekly trend. If weight rises and waist rises quickly, adjust calories. If strength and mood crash, recovery or calories may be too low.
            """, "ISSN protein position stand: https://pmc.ncbi.nlm.nih.gov/articles/PMC5477153/ | CDC healthy weight and activity: https://www.cdc.gov/healthy-weight-growth/physical-activity/", 5, cancellationToken);

        await EnsureWikiPageAsync(dbContext, "dsa-system-design", "DSA and system design track", "Learning", "Use flexible DSA and system design logs without a forced starter goal.", """
            DSA practice is available as a flexible activity and does not create a goal automatically. Create a goal only when you choose a list, repetition plan, and deadline that fit your schedule. System design is seeded as fundamentals plus 30 cases and 10 spoken mocks.

            How to use Axis: log DSA problem reps whenever you study, attach them to a goal you created if useful, and use weekly/monthly reviews to check whether interview preparation is receiving enough time.
            """, "Physical Activity Guidelines are unrelated here; this page is a workflow recipe built from your stated goal.", 6, cancellationToken);
    }

    private static async Task EnsureWikiPageAsync(AxisDbContext dbContext, string slug, string title, string category, string summary, string body, string sources, int sortOrder, CancellationToken cancellationToken)
    {
        if (await dbContext.WikiPages.AnyAsync(item => item.Slug == slug, cancellationToken))
        {
            return;
        }

        dbContext.WikiPages.Add(new WikiPage
        {
            Slug = slug,
            Title = title,
            Category = category,
            Summary = summary,
            Body = body.Trim(),
            Sources = sources,
            SortOrder = sortOrder
        });
    }
}
