namespace Submission.Api;

public class Student
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}

public class Assignment
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal MaxScore { get; set; } = 10m;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Submission
{
    public Guid Id { get; set; }
    public Guid AssignmentId { get; set; }
    public string StudentId { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Status { get; set; } = "Submitted";
    public decimal? Score { get; set; }
    public string? Feedback { get; set; }
    public DateTime SubmittedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? GradedAtUtc { get; set; }
    public Guid CorrelationId { get; set; }
}

public record CreateSubmissionRequest(string StudentId, string Content);
