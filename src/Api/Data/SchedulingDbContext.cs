using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ShiftScheduler.Api.Data;

public abstract class SchedulingDbContext(DbContextOptions options) : IdentityUserContext<IdentityUser<Guid>, Guid>(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<RosterMember> Members => Set<RosterMember>();
    public DbSet<MemberRole> MemberRoles => Set<MemberRole>();
    public DbSet<MemberAccessGrant> MemberAccess => Set<MemberAccessGrant>();
    public DbSet<MemberInvitation> Invitations => Set<MemberInvitation>();
    public DbSet<SchedulingPeriod> Periods => Set<SchedulingPeriod>();
    public DbSet<PeriodMember> PeriodMembers => Set<PeriodMember>();
    public DbSet<AvailabilityWindow> Availability => Set<AvailabilityWindow>();
    public DbSet<ShiftDefinition> Shifts => Set<ShiftDefinition>();
    public DbSet<StaffingRequirement> Requirements => Set<StaffingRequirement>();
    public DbSet<ShiftPreference> Preferences => Set<ShiftPreference>();
    public DbSet<SchedulingJob> Jobs => Set<SchedulingJob>();
    public DbSet<ScheduleDraft> Drafts => Set<ScheduleDraft>();
    public DbSet<DraftAssignment> Assignments => Set<DraftAssignment>();
    public DbSet<AssignmentLock> AssignmentLocks => Set<AssignmentLock>();
    public DbSet<PublishedSchedule> Publications => Set<PublishedSchedule>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<Organization>(table =>
        {
            table.Property(row => row.Name).HasMaxLength(120);
            table.Property(row => row.OwnerKey).HasMaxLength(64).IsUnicode(false);
            table.HasIndex(row => new { row.OwnerKey, row.Id });
            table.HasIndex(row => new { row.OwnerKey, row.IsDemo }).HasFilter("[IsDemo] = 1").IsUnique();
        });
        model.Entity<RosterMember>(table =>
        {
            table.HasAlternateKey(row => new { row.OrganizationId, row.Id });
            table.Property(row => row.Name).HasMaxLength(120);
            table.HasOne<Organization>().WithMany().HasForeignKey(row => row.OrganizationId).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<MemberRole>(table =>
        {
            table.HasKey(row => new { row.OrganizationId, row.MemberId, row.Role });
            table.Property(row => row.Role).HasMaxLength(48).IsUnicode(false);
            table.HasOne<RosterMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.MemberId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<MemberAccessGrant>(table =>
        {
            table.HasKey(row => new { row.OrganizationId, row.MemberId });
            table.HasIndex(row => new { row.AccountId, row.OrganizationId }).IsUnique();
            table.HasOne<RosterMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.MemberId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
            table.HasOne<IdentityUser<Guid>>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<MemberInvitation>(table =>
        {
            table.HasIndex(row => row.TokenHash).IsUnique();
            table.HasIndex(row => new { row.OrganizationId, row.MemberId, row.ExpiresAt });
            table.Property(row => row.TokenHash).HasMaxLength(64).IsUnicode(false);
            table.HasOne<RosterMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.MemberId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<SchedulingPeriod>(table =>
        {
            table.HasAlternateKey(row => new { row.OrganizationId, row.Id });
            table.Property(row => row.Name).HasMaxLength(120);
            table.Property(row => row.Revision).IsConcurrencyToken();
            table.HasOne<Organization>().WithMany().HasForeignKey(row => row.OrganizationId).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<PeriodMember>(table =>
        {
            table.HasKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId });
            table.HasOne<SchedulingPeriod>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
            table.HasOne<RosterMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.MemberId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<AvailabilityWindow>(table =>
        {
            table.ToTable(t => t.HasCheckConstraint("CK_Availability_Time", "[StartMinute] < [EndMinute]"));
            table.HasIndex(row => new { row.OrganizationId, row.PeriodId, row.MemberId, row.StartMinute, row.EndMinute }).IsUnique();
            table.HasOne<PeriodMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId })
                .OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<ShiftDefinition>(table =>
        {
            table.ToTable(t => t.HasCheckConstraint("CK_Shifts_Time", "[StartMinute] < [EndMinute]"));
            table.HasAlternateKey(row => new { row.OrganizationId, row.PeriodId, row.Id });
            table.Property(row => row.Name).HasMaxLength(120);
            table.Property(row => row.OriginalName).HasMaxLength(120);
            table.HasOne<SchedulingPeriod>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<StaffingRequirement>(table =>
        {
            table.ToTable(t => t.HasCheckConstraint("CK_Requirements_Count", "[Count] BETWEEN 1 AND 250"));
            table.HasKey(row => new { row.OrganizationId, row.PeriodId, row.ShiftId, row.Role });
            table.Property(row => row.Role).HasMaxLength(48).IsUnicode(false);
            table.HasOne<ShiftDefinition>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.ShiftId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.PeriodId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<ShiftPreference>(table =>
        {
            table.ToTable(t => t.HasCheckConstraint("CK_Preferences_Points", "[Points] BETWEEN 0 AND 3"));
            table.HasKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId, row.ShiftId });
            table.HasOne<PeriodMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId })
                .OnDelete(DeleteBehavior.NoAction);
            table.HasOne<ShiftDefinition>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.ShiftId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.PeriodId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<SchedulingJob>(table =>
        {
            table.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Jobs_Budget", "[BudgetMilliseconds] BETWEEN 10 AND 30000");
                t.HasCheckConstraint("CK_Jobs_ActiveSlot",
                    "([State] IN (0, 1) AND [ActiveSlot] IS NOT NULL AND [ActiveSlot] = 1) OR ([State] IN (2, 3, 4) AND [ActiveSlot] IS NULL)");
            });
            table.HasAlternateKey(row => new { row.OrganizationId, row.PeriodId, row.Id, row.InputRevision });
            table.HasIndex(row => new { row.State, row.QueuedAt, row.Id });
            table.HasIndex(row => new { row.OrganizationId, row.PeriodId, row.ActiveSlot })
                .HasFilter("[ActiveSlot] IS NOT NULL").IsUnique();
            table.Property(row => row.Engine).HasMaxLength(24).IsUnicode(false);
            table.Property(row => row.Version).IsConcurrencyToken();
            table.HasOne<SchedulingPeriod>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<ScheduleDraft>(table =>
        {
            table.HasKey(row => row.JobId);
            table.HasAlternateKey(row => new { row.OrganizationId, row.PeriodId, row.JobId });
            table.HasIndex(row => new { row.OrganizationId, row.PeriodId, row.InputRevision, row.CreatedAt });
            table.HasOne<SchedulingJob>().WithMany()
                .HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.JobId, row.InputRevision })
                .HasPrincipalKey(row => new { row.OrganizationId, row.PeriodId, row.Id, row.InputRevision }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<PublishedSchedule>(table =>
        {
            table.HasIndex(row => new { row.OrganizationId, row.PeriodId, row.PublishedAt, row.Id });
            table.HasIndex(row => new { row.OrganizationId, row.PeriodId, row.JobId }).IsUnique();
            table.HasOne<ScheduleDraft>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.JobId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.PeriodId, row.JobId }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<AssignmentLock>(table =>
        {
            table.HasKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId, row.ShiftId });
            table.Property(row => row.Role).HasMaxLength(48).IsUnicode(false);
            table.HasOne<PeriodMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId })
                .OnDelete(DeleteBehavior.NoAction);
            table.HasOne<StaffingRequirement>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.ShiftId, row.Role })
                .OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<DraftAssignment>(table =>
        {
            table.HasKey(row => new { row.OrganizationId, row.PeriodId, row.JobId, row.MemberId, row.ShiftId });
            table.Property(row => row.Role).HasMaxLength(48).IsUnicode(false);
            table.HasOne<ScheduleDraft>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.JobId })
                .HasPrincipalKey(row => new { row.OrganizationId, row.PeriodId, row.JobId }).OnDelete(DeleteBehavior.NoAction);
            table.HasOne<PeriodMember>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.MemberId })
                .OnDelete(DeleteBehavior.NoAction);
            table.HasOne<StaffingRequirement>().WithMany().HasForeignKey(row => new { row.OrganizationId, row.PeriodId, row.ShiftId, row.Role })
                .OnDelete(DeleteBehavior.NoAction);
        });
    }
}

public sealed class SqliteSchedulingDbContext(DbContextOptions<SqliteSchedulingDbContext> options) : SchedulingDbContext(options);
public sealed class SqlServerSchedulingDbContext(DbContextOptions<SqlServerSchedulingDbContext> options) : SchedulingDbContext(options);
