using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Grading.Worker;

[Table("Submissions")]
public class SubmissionEntity
{
    public Guid Id { get; set; }
    public Guid AssignmentId { get; set; }
    public string StudentId { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Status { get; set; } = "Submitted";
    public decimal? Score { get; set; }
    public string? Feedback { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public DateTime? GradedAtUtc { get; set; }
    public Guid CorrelationId { get; set; }
}

public class GradingDbContext(DbContextOptions<GradingDbContext> options) : DbContext(options)
{
    public DbSet<SubmissionEntity> Submissions => Set<SubmissionEntity>();
}