using Microsoft.EntityFrameworkCore;
using Shared.Contracts;
using Submission.Api;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddSingleton<RabbitMqPublisher>();

var app = builder.Build();

// Khởi tạo bảng & dữ liệu mẫu (có retry để chờ PostgreSQL container sẵn sàng)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            await db.Database.EnsureCreatedAsync();
            await AppDbContext.SeedAsync(db);
            logger.LogInformation("Database initialized and seeded successfully.");
            break;
        }
        catch (Exception ex) when (attempt < 10)
        {
            logger.LogWarning("Database not ready yet (attempt {Attempt}/10): {Message}. Retrying in 2s...", attempt, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "Submission.Api" }));

// 1. GET /assignments - Tra cứu danh sách bài tập
app.MapGet("/assignments", async (AppDbContext db) =>
{
    var assignments = await db.Assignments
        .OrderBy(a => a.CreatedAtUtc)
        .ToListAsync();
    return Results.Ok(assignments);
});

// 2. POST /assignments/{id}/submissions - Nộp bài cho một bài tập
app.MapPost("/assignments/{id:guid}/submissions", async (
    Guid id,
    CreateSubmissionRequest request,
    AppDbContext db,
    RabbitMqPublisher publisher,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.StudentId) || string.IsNullOrWhiteSpace(request.Content))
        return Results.BadRequest(new { error = "StudentId và Content không được để trống." });

    var assignmentExists = await db.Assignments.AnyAsync(a => a.Id == id);
    if (!assignmentExists)
        return Results.NotFound(new { error = $"Không tìm thấy bài tập với mã {id}." });

    var studentExists = await db.Students.AnyAsync(s => s.Id == request.StudentId);
    if (!studentExists)
        return Results.NotFound(new { error = $"Không tìm thấy sinh viên với mã {request.StudentId}." });

    var correlationId = Guid.NewGuid();
    var submission = new Submission.Api.Submission
    {
        Id = Guid.NewGuid(),
        AssignmentId = id,
        StudentId = request.StudentId.Trim(),
        Content = request.Content.Trim(),
        Status = "Submitted",
        SubmittedAtUtc = DateTime.UtcNow,
        CorrelationId = correlationId
    };

    db.Submissions.Add(submission);
    await db.SaveChangesAsync();

    logger.LogInformation(
        "[CorrelationId: {CorrelationId}] Saved submission {SubmissionId} for student {StudentId} with status Submitted",
        correlationId, submission.Id, submission.StudentId);

    var evt = new SubmissionCreatedEvent(
        submission.Id,
        submission.AssignmentId,
        submission.StudentId,
        submission.Content,
        submission.SubmittedAtUtc,
        correlationId);

    try
    {
        publisher.PublishSubmissionCreated(evt);
    }
    catch (Exception ex)
    {
        logger.LogError(ex,
            "[CorrelationId: {CorrelationId}] Failed to publish submission {SubmissionId} to RabbitMQ",
            correlationId, submission.Id);
        return Results.Problem(
            detail: "Bài nộp đã được lưu nhưng hệ thống hàng đợi đang tạm gián đoạn. Vui lòng thử lại sau.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Accepted($"/submissions/{submission.Id}", submission);
});

// 3. GET /submissions/{id} - Tra cứu kết quả một bài nộp
app.MapGet("/submissions/{id:guid}", async (Guid id, AppDbContext db) =>
{
    var submission = await db.Submissions.FindAsync(id);
    return submission is not null
        ? Results.Ok(submission)
        : Results.NotFound(new { error = $"Không tìm thấy bài nộp {id}." });
});

// 4. GET /students/{studentId}/submissions - Tra cứu danh sách bài nộp của sinh viên
app.MapGet("/students/{studentId}/submissions", async (string studentId, AppDbContext db) =>
{
    var submissions = await db.Submissions
        .Where(s => s.StudentId == studentId)
        .OrderByDescending(s => s.SubmittedAtUtc)
        .ToListAsync();
    return Results.Ok(submissions);
});

app.Run();
