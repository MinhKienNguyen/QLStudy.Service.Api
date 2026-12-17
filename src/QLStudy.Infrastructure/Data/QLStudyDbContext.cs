using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Data;

public class QLStudyDbContext : DbContext
{
    private readonly ICurrentTenant _currentTenant;

    public QLStudyDbContext(
        DbContextOptions<QLStudyDbContext> options,
        ICurrentTenant currentTenant)
        : base(options)
    {
        _currentTenant = currentTenant;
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

        // Dependent join tables filtered via tenant-scoped principal navigation
        modelBuilder.Entity<StudentClass>()
            .HasQueryFilter(sc => sc.Student != null && sc.Student.CenterId == _currentTenant.CenterId);
        modelBuilder.Entity<StudentReward>()
            .HasQueryFilter(sr => sr.Student != null && sr.Student.CenterId == _currentTenant.CenterId);
        modelBuilder.Entity<UserSubject>()
            .HasQueryFilter(us => us.User != null && us.User.CenterId == _currentTenant.CenterId);
    }

    private void ApplyTenantToNewEntities()
    {
        var activeCenterId = _currentTenant.CenterId > 0 ? _currentTenant.CenterId : 1;

        foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
        {
            if (entry.State == EntityState.Added && entry.Entity.CenterId <= 0)
            {
                entry.Entity.CenterId = activeCenterId;
            }
        }
    }

    private void ConfigureTenant<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantScoped
    {
        modelBuilder.Entity<TEntity>()
            .HasQueryFilter(entity => entity.CenterId == _currentTenant.CenterId);

        modelBuilder.Entity<TEntity>()
            .HasIndex(entity => entity.CenterId);

        modelBuilder.Entity<TEntity>()
            .HasOne(entity => entity.Center)
            .WithMany()
            .HasForeignKey(entity => entity.CenterId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
