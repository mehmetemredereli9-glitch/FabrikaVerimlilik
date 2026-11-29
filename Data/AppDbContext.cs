using FabrikaVerimlilik.Models;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<ProductionLine> ProductionLines => Set<ProductionLine>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ReasonCode> ReasonCodes => Set<ReasonCode>();
    public DbSet<ShiftRun> ShiftRuns => Set<ShiftRun>();
    public DbSet<DowntimeLog> DowntimeLogs => Set<DowntimeLog>();
    public DbSet<ScrapLog> ScrapLogs => Set<ScrapLog>();
    public DbSet<ShiftRevisionLog> ShiftRevisionLogs => Set<ShiftRevisionLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<ShiftRun>()
            .HasOne(r => r.Shift)
            .WithMany(s => s.ShiftRuns)
            .HasForeignKey(r => r.ShiftId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ShiftRun>()
            .HasOne(r => r.ProductionLine)
            .WithMany(l => l.ShiftRuns)
            .HasForeignKey(r => r.ProductionLineId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ShiftRun>()
            .HasOne(r => r.Product)
            .WithMany(p => p.ShiftRuns)
            .HasForeignKey(r => r.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<DowntimeLog>()
            .HasOne(d => d.ShiftRun)
            .WithMany(r => r.DowntimeLogs)
            .HasForeignKey(d => d.ShiftRunId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DowntimeLog>()
            .HasOne(d => d.ReasonCode)
            .WithMany(rc => rc.DowntimeLogs)
            .HasForeignKey(d => d.ReasonCodeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScrapLog>()
            .HasOne(s => s.ShiftRun)
            .WithMany(r => r.ScrapLogs)
            .HasForeignKey(s => s.ShiftRunId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ScrapLog>()
            .HasOne(s => s.ReasonCode)
            .WithMany(rc => rc.ScrapLogs)
            .HasForeignKey(s => s.ReasonCodeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ShiftRevisionLog>()
            .HasOne(rev => rev.ShiftRun)
            .WithMany(r => r.RevisionLogs)
            .HasForeignKey(rev => rev.ShiftRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<BranchLocation> BranchLocations => Set<BranchLocation>();
    public DbSet<LineStation> LineStations => Set<LineStation>();
    public DbSet<EmployeeRecord> EmployeeRecords => Set<EmployeeRecord>();
    public DbSet<ShiftTeam> ShiftTeams => Set<ShiftTeam>();
    public DbSet<WorkSchedulePlan> WorkSchedulePlans => Set<WorkSchedulePlan>();
    public DbSet<OvertimePolicy> OvertimePolicies => Set<OvertimePolicy>();
    public DbSet<PayrollSummary> PayrollSummaries => Set<PayrollSummary>();
    public DbSet<LeaveRequestRecord> LeaveRequestRecords => Set<LeaveRequestRecord>();
    public DbSet<OperationTaskRecord> OperationTaskRecords => Set<OperationTaskRecord>();
    public DbSet<MasterDataCode> MasterDataCodes => Set<MasterDataCode>();
    public DbSet<SupportTicketRecord> SupportTicketRecords => Set<SupportTicketRecord>();
    public DbSet<AuditLogRecord> AuditLogs => Set<AuditLogRecord>();
    public DbSet<ShiftClosureRecord> ShiftClosures => Set<ShiftClosureRecord>();
}