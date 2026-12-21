using Abp.Zero.EntityFrameworkCore;
using TOEIC.Authorization.Roles;
using TOEIC.Authorization.Users;
using TOEIC.Exams;
using TOEIC.MultiTenancy;
using Microsoft.EntityFrameworkCore;

namespace TOEIC.EntityFrameworkCore;

public class TOEICDbContext : AbpZeroDbContext<Tenant, Role, User, TOEICDbContext>
{
    /* Define a DbSet for each entity of the application */
    public DbSet<Exam> Exams { get; set; }
    public DbSet<QuestionGroup> QuestionGroups { get; set; }
    public DbSet<Passage> Passages { get; set; }
    public DbSet<Question> Questions { get; set; }
    public DbSet<Option> Options { get; set; }
    public DbSet<Attempt> Attempts { get; set; }
    public DbSet<AttemptQuestion> AttemptQuestions { get; set; }

    public TOEICDbContext(DbContextOptions<TOEICDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Exam>().Property(e => e.Title).IsRequired().HasMaxLength(Exam.MaxTitleLength);

        modelBuilder.Entity<Question>().HasIndex(q => new { q.ExamId, q.QuestionNumber }).IsUnique();

        modelBuilder.Entity<Option>(b =>
        {
            b.Property(o => o.Label).IsRequired().HasMaxLength(Option.MaxLabelLength);
            b.HasIndex(o => new { o.QuestionId, o.Label }).IsUnique();
        });

        modelBuilder.Entity<AttemptQuestion>(b =>
        {
            b.Property(a => a.DisplayOrder).HasMaxLength(AttemptQuestion.MaxDisplayOrderLength);
            // SQL Server cấm nhiều đường cascade: Exam→Attempt→AttemptQuestion và Exam→Question→AttemptQuestion
            b.HasOne(a => a.Question).WithMany().HasForeignKey(a => a.QuestionId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
