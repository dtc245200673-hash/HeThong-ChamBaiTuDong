using Microsoft.EntityFrameworkCore;

namespace Submission.Api;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<Submission> Submissions => Set<Submission>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Student>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(32);
            e.Property(x => x.FullName).HasMaxLength(150).IsRequired();
            e.Property(x => x.Email).HasMaxLength(150).IsRequired();
        });

        modelBuilder.Entity<Assignment>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<Submission>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.StudentId).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.StudentId);
            e.HasIndex(x => x.AssignmentId);
        });
    }

    public static async Task SeedAsync(AppDbContext db)
    {
        if (!await db.Students.AnyAsync())
        {
            db.Students.AddRange(
                new Student { Id = "SV001", FullName = "Nguyễn Văn An", Email = "an.nv@student.edu.vn" },
                new Student { Id = "SV002", FullName = "Trần Thị Bình", Email = "binh.tt@student.edu.vn" }
            );
        }

        if (!await db.Assignments.AnyAsync())
        {
            db.Assignments.AddRange(
                new Assignment
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                    Title = "Bài tập 1: Lập trình Socket & REST API cơ bản",
                    Description = "Xây dựng dịch vụ RESTful với ASP.NET Core Minimal API và xử lý JSON.",
                    MaxScore = 10m,
                    CreatedAtUtc = DateTime.UtcNow
                },
                new Assignment
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                    Title = "Bài tập 2: Giao tiếp bất đồng bộ với RabbitMQ",
                    Description = "Thiết kế mô hình Producer - Consumer đảm bảo không mất thông điệp.",
                    MaxScore = 10m,
                    CreatedAtUtc = DateTime.UtcNow
                }
            );
        }

        await db.SaveChangesAsync();
    }
}
