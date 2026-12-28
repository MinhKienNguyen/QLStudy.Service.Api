using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Data;

public class QLStudyDbContext : DbContext
{
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public QLStudyDbContext(
        DbContextOptions<QLStudyDbContext> options,
        IHttpContextAccessor? httpContextAccessor = null)
        : base(options)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public int ActiveCenterId
    {
        get
        {
            var tenant = _httpContextAccessor?.HttpContext?.RequestServices.GetService<ICurrentTenant>();
            return tenant is { CenterId: > 0 } ? tenant.CenterId : 1;
        }
    }

    public DbSet<Center> Centers => Set<Center>();
    public DbSet<Semester> Semesters => Set<Semester>();
    public DbSet<Class> Classes => Set<Class>();
    public DbSet<ClassSchedule> ClassSchedules => Set<ClassSchedule>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentClass> StudentClasses => Set<StudentClass>();
    public DbSet<StudentClassEnrollment> StudentClassEnrollments => Set<StudentClassEnrollment>();
    public DbSet<RewardOption> RewardOptions => Set<RewardOption>();
    public DbSet<StudentReward> StudentRewards => Set<StudentReward>();
    public DbSet<TuitionPeriod> TuitionPeriods => Set<TuitionPeriod>();
    public DbSet<TuitionPayment> TuitionPayments => Set<TuitionPayment>();
    public DbSet<TuitionAdjustment> TuitionAdjustments => Set<TuitionAdjustment>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserSubject> UserSubjects => Set<UserSubject>();
    public DbSet<ScreenPermission> ScreenPermissions => Set<ScreenPermission>();
    public DbSet<PenaltyRule> PenaltyRules => Set<PenaltyRule>();
    public DbSet<StudentPenalty> StudentPenalties => Set<StudentPenalty>();
    public DbSet<StudentScore> StudentScores => Set<StudentScore>();
    public DbSet<Announcement> Announcements => Set<Announcement>();
    public DbSet<PayOSTransaction> PayOSTransactions => Set<PayOSTransaction>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<SecurityAuditLog> SecurityAuditLogs => Set<SecurityAuditLog>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<ClassLessonLog> ClassLessonLogs => Set<ClassLessonLog>();
    public DbSet<TuitionTransferConfirmation> TuitionTransferConfirmations => Set<TuitionTransferConfirmation>();
    public DbSet<AdmissionLead> AdmissionLeads => Set<AdmissionLead>();
    public DbSet<StudyCard> StudyCards => Set<StudyCard>();
    public DbSet<StudyCardAttempt> StudyCardAttempts => Set<StudyCardAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(QLStudyDbContext).Assembly);
        ApplyGlobalTenantFilters(modelBuilder);
    }

    public override int SaveChanges()
    {
        ApplyTenantToNewEntities();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyTenantToNewEntities();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void ApplyGlobalTenantFilters(ModelBuilder modelBuilder)
    {
        ConfigureTenant<User>(modelBuilder);
        ConfigureTenant<Semester>(modelBuilder);
        ConfigureTenant<Class>(modelBuilder);
        ConfigureTenant<ClassSchedule>(modelBuilder);
        ConfigureTenant<Student>(modelBuilder);
        ConfigureTenant<StudentClassEnrollment>(modelBuilder);
        ConfigureTenant<RewardOption>(modelBuilder);
        ConfigureTenant<TuitionPeriod>(modelBuilder);
        ConfigureTenant<TuitionPayment>(modelBuilder);
        ConfigureTenant<TuitionAdjustment>(modelBuilder);
        ConfigureTenant<Attendance>(modelBuilder);
        ConfigureTenant<Subject>(modelBuilder);
        ConfigureTenant<ScreenPermission>(modelBuilder);
        ConfigureTenant<PenaltyRule>(modelBuilder);
        ConfigureTenant<StudentPenalty>(modelBuilder);
        ConfigureTenant<StudentScore>(modelBuilder);
        ConfigureTenant<Announcement>(modelBuilder);
        ConfigureTenant<PayOSTransaction>(modelBuilder);
        ConfigureTenant<UserSession>(modelBuilder);
        ConfigureTenant<SecurityAuditLog>(modelBuilder);
        ConfigureTenant<LeaveRequest>(modelBuilder);
        ConfigureTenant<ClassLessonLog>(modelBuilder);
        ConfigureTenant<TuitionTransferConfirmation>(modelBuilder);
        ConfigureTenant<AdmissionLead>(modelBuilder);
        ConfigureTenant<StudyCard>(modelBuilder);
        ConfigureTenant<StudyCardAttempt>(modelBuilder);

        modelBuilder.Entity<UserSession>()
            .HasOne(s => s.User)
            .WithMany(u => u.Sessions)
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentClass>()
            .HasQueryFilter(sc => sc.Student != null && sc.Student.CenterId == ActiveCenterId);
        modelBuilder.Entity<StudentReward>()
            .HasQueryFilter(sr => sr.Student != null && sr.Student.CenterId == ActiveCenterId);
        modelBuilder.Entity<UserSubject>()
            .HasQueryFilter(us => us.User != null && us.User.CenterId == ActiveCenterId);
    }

    private void ApplyTenantToNewEntities()
    {
        var centerId = ActiveCenterId;

        foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
        {
            if (entry.State == EntityState.Added && entry.Entity.CenterId <= 0)
            {
                entry.Entity.CenterId = centerId;
            }
        }
    }

    private void ConfigureTenant<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantScoped
    {
        modelBuilder.Entity<TEntity>()
            .HasQueryFilter(entity => entity.CenterId == ActiveCenterId);

        modelBuilder.Entity<TEntity>()
            .HasIndex(entity => entity.CenterId);

        modelBuilder.Entity<TEntity>()
            .HasOne(entity => entity.Center)
            .WithMany()
            .HasForeignKey(entity => entity.CenterId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
