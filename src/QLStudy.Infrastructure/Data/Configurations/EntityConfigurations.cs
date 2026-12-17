using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Data.Configurations;

internal sealed class CenterConfiguration : IEntityTypeConfiguration<Center>
{
    public void Configure(EntityTypeBuilder<Center> builder)
    {
        builder.HasIndex(c => c.Code).IsUnique();
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasIndex(u => new { u.CenterId, u.Email }).IsUnique();

        builder.HasOne(u => u.Student)
            .WithMany()
            .HasForeignKey(u => u.StudentId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.AssociatedStudents)
            .WithMany(s => s.ParentUsers)
            .UsingEntity<Dictionary<string, object>>(
                "ParentStudents",
                j => j.HasOne<Student>()
                    .WithMany()
                    .HasForeignKey("StudentId")
                    .OnDelete(DeleteBehavior.Cascade),
                j => j.HasOne<User>()
                    .WithMany()
                    .HasForeignKey("ParentUserId")
                    .OnDelete(DeleteBehavior.Cascade));
    }
}

internal sealed class ClassConfiguration : IEntityTypeConfiguration<Class>
{
    public void Configure(EntityTypeBuilder<Class> builder)
    {
        builder.HasOne(c => c.Semester)
            .WithMany(s => s.Classes)
            .HasForeignKey(c => c.SemesterId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(c => c.Subject)
            .WithMany()
            .HasForeignKey(c => c.SubjectId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(c => c.Teacher)
            .WithMany()
            .HasForeignKey(c => c.TeacherId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ClassScheduleConfiguration : IEntityTypeConfiguration<ClassSchedule>
{
    public void Configure(EntityTypeBuilder<ClassSchedule> builder)
    {
        builder.HasOne(cs => cs.Class)
            .WithMany(c => c.Schedules)
            .HasForeignKey(cs => cs.ClassId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class StudentClassConfiguration : IEntityTypeConfiguration<StudentClass>
{
    public void Configure(EntityTypeBuilder<StudentClass> builder)
    {
        builder.HasKey(sc => new { sc.StudentId, sc.ClassId });
        builder.HasIndex(sc => sc.ClassId);

        builder.HasOne(sc => sc.Student)
            .WithMany(s => s.StudentClasses)
            .HasForeignKey(sc => sc.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(sc => sc.Class)
            .WithMany(c => c.StudentClasses)
            .HasForeignKey(sc => sc.ClassId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class StudentClassEnrollmentConfiguration : IEntityTypeConfiguration<StudentClassEnrollment>
{
    public void Configure(EntityTypeBuilder<StudentClassEnrollment> builder)
    {
        builder.HasIndex(e => new { e.StudentId, e.ClassId });
        builder.HasIndex(e => new { e.ClassId, e.Status });

        builder.HasOne(e => e.Student)
            .WithMany(s => s.StudentClassEnrollments)
            .HasForeignKey(e => e.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(e => e.Class)
            .WithMany(c => c.StudentClassEnrollments)
            .HasForeignKey(e => e.ClassId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class StudentRewardConfiguration : IEntityTypeConfiguration<StudentReward>
{
    public void Configure(EntityTypeBuilder<StudentReward> builder)
    {
        builder.HasKey(sr => new { sr.StudentId, sr.RewardOptionId });

        builder.HasOne(sr => sr.Student)
            .WithMany(s => s.StudentRewards)
            .HasForeignKey(sr => sr.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(sr => sr.RewardOption)
            .WithMany(r => r.StudentRewards)
            .HasForeignKey(sr => sr.RewardOptionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserSubjectConfiguration : IEntityTypeConfiguration<UserSubject>
{
    public void Configure(EntityTypeBuilder<UserSubject> builder)
    {
        builder.HasKey(us => new { us.UserId, us.SubjectId });

        builder.HasOne(us => us.User)
            .WithMany(u => u.UserSubjects)
            .HasForeignKey(us => us.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(us => us.Subject)
            .WithMany()
            .HasForeignKey(us => us.SubjectId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TuitionConfiguration
    : IEntityTypeConfiguration<TuitionPeriod>,
      IEntityTypeConfiguration<TuitionPayment>,
      IEntityTypeConfiguration<TuitionAdjustment>
{
    public void Configure(EntityTypeBuilder<TuitionPeriod> builder)
    {
        builder.HasOne(tp => tp.Semester)
            .WithMany(s => s.TuitionPeriods)
            .HasForeignKey(tp => tp.SemesterId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<TuitionPayment> builder)
    {
        builder.HasIndex(tp => new { tp.StudentId, tp.ClassId, tp.TuitionPeriodId });
        builder.HasIndex(tp => new { tp.ClassId, tp.TuitionPeriodId });

        builder.HasOne(tp => tp.Student)
            .WithMany(s => s.Payments)
            .HasForeignKey(tp => tp.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(tp => tp.Class)
            .WithMany()
            .HasForeignKey(tp => tp.ClassId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(tp => tp.TuitionPeriod)
            .WithMany()
            .HasForeignKey(tp => tp.TuitionPeriodId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<TuitionAdjustment> builder)
    {
        builder.HasIndex(ta => new { ta.StudentId, ta.ClassId, ta.TuitionPeriodId }).IsUnique();

        builder.HasOne(ta => ta.Student)
            .WithMany()
            .HasForeignKey(ta => ta.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(ta => ta.Class)
            .WithMany()
            .HasForeignKey(ta => ta.ClassId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(ta => ta.TuitionPeriod)
            .WithMany()
            .HasForeignKey(ta => ta.TuitionPeriodId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AcademicTrackingConfiguration
    : IEntityTypeConfiguration<Attendance>,
      IEntityTypeConfiguration<StudentPenalty>,
      IEntityTypeConfiguration<StudentScore>,
      IEntityTypeConfiguration<Announcement>,
      IEntityTypeConfiguration<PayOSTransaction>
{
    public void Configure(EntityTypeBuilder<Attendance> builder)
    {
        builder.HasIndex(a => new { a.ClassId, a.Date });

        builder.HasOne(a => a.Class)
            .WithMany()
            .HasForeignKey(a => a.ClassId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(a => a.Student)
            .WithMany()
            .HasForeignKey(a => a.StudentId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<StudentPenalty> builder)
    {
        builder.HasIndex(sp => new { sp.ClassId, sp.Date });

        builder.HasOne(sp => sp.Student)
            .WithMany()
            .HasForeignKey(sp => sp.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(sp => sp.Class)
            .WithMany()
            .HasForeignKey(sp => sp.ClassId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(sp => sp.PenaltyRule)
            .WithMany(pr => pr.StudentPenalties)
            .HasForeignKey(sp => sp.PenaltyRuleId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<StudentScore> builder)
    {
        builder.HasIndex(ss => new { ss.StudentId, ss.ClassId });

        builder.HasOne(ss => ss.Student)
            .WithMany()
            .HasForeignKey(ss => ss.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(ss => ss.Class)
            .WithMany()
            .HasForeignKey(ss => ss.ClassId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<Announcement> builder)
    {
        builder.HasIndex(a => a.ClassId);

        builder.HasOne(a => a.Class)
            .WithMany()
            .HasForeignKey(a => a.ClassId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<PayOSTransaction> builder)
    {
        builder.HasIndex(t => t.Status);

        builder.HasOne(t => t.Student)
            .WithMany()
            .HasForeignKey(t => t.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(t => t.Class)
            .WithMany()
            .HasForeignKey(t => t.ClassId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(t => t.TuitionPeriod)
            .WithMany()
            .HasForeignKey(t => t.TuitionPeriodId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
