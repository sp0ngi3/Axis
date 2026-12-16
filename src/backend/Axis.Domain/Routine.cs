namespace Axis.Domain;

public sealed class Routine : Entity
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Steps { get; set; } = [];
    public Guid? GoalId { get; set; }
    public Guid? MilestoneId { get; set; }
    public decimal Points { get; set; }
    public bool Archived { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
}

public sealed class RoutineDay : Entity
{
    public Guid RoutineId { get; set; }
    public DateOnly Day { get; set; }
    public List<int> CheckedSteps { get; set; } = [];
    public bool Completed { get; set; }
    public string Title { get; set; } = "";
    public Guid? GoalId { get; set; }
    public decimal Awarded { get; set; }
}
