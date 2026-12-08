using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.Enterprise;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<ProductionLine> ProductionLines => Set<ProductionLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // --- Benzersizlik kuralları: uygulama kontrolünün yanında veritabanı seviyesinde son savunma ---

        // Aynı kullanıcı adıyla iki hesap olamaz.
        modelBuilder.Entity<SystemUser>()
            .HasIndex(u => u.UserName)
            .IsUnique();

        // Bir personel kartı en fazla bir kullanıcı hesabına bağlanabilir. Personel kartı silinirse
        // hesap silinmez, bağlantısı boşalır.
        modelBuilder.Entity<SystemUser>()
            .HasOne(u => u.Employee)
            .WithMany()
            .HasForeignKey(u => u.EmployeeId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<SystemUser>()
            .HasIndex(u => u.EmployeeId)
            .IsUnique();

        // Bir hattın bir vardiyası yalnızca bir kez kapatılır.
        modelBuilder.Entity<ShiftClosureRecord>()
            .HasIndex(c => new { c.ShiftCode, c.LineCode })
            .IsUnique();

        // Bir personelin bir günü için tek vardiya değişikliği kaydı.
        modelBuilder.Entity<ShiftAssignmentOverrideRecord>()
            .ToTable("ShiftAssignmentOverrides")
            .HasIndex(o => new { o.WorkDate, o.EmployeeCode })
            .IsUnique();

        // Her eşik metriği tek satır.
        modelBuilder.Entity<ThresholdRuleRecord>()
            .HasIndex(r => r.MetricName)
            .IsUnique();
    }
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<BranchLocation> BranchLocations => Set<BranchLocation>();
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

    // Kullanıcılar ve haftalık plan değişiklikleri
    public DbSet<SystemUser> SystemUsers => Set<SystemUser>();
    public DbSet<ShiftAssignmentOverrideRecord> ShiftAssignmentOverrides => Set<ShiftAssignmentOverrideRecord>();

    // Kurumsal Kontrol Merkezi tabloları
    public DbSet<ActionItemRecord> ActionItems => Set<ActionItemRecord>();
    public DbSet<ShiftHandoverRecord> ShiftHandovers => Set<ShiftHandoverRecord>();
    public DbSet<ThresholdRuleRecord> ThresholdRules => Set<ThresholdRuleRecord>();

    // ----------------------------------------------------------------------------------
    // Denetim izi hash zinciri
    // ----------------------------------------------------------------------------------

    /// <summary>
    /// Yeni denetim kayıtlarının özeti, son kaydın özetine bağlanarak burada hesaplanır. Kilit, iki isteğin
    /// aynı "son özeti" okuyup zinciri çatallamasını önler (uygulama tek süreç + SQLite tek yazar).
    /// </summary>
    private static readonly SemaphoreSlim AuditChainLock = new(1, 1);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var pending = PendingAuditRecords();
        if (pending.Count == 0)
            return base.SaveChanges(acceptAllChangesOnSuccess);

        AuditChainLock.Wait();
        try
        {
            ChainAuditRecords(pending, LastAuditHash());
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        finally
        {
            AuditChainLock.Release();
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var pending = PendingAuditRecords();
        if (pending.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        await AuditChainLock.WaitAsync(cancellationToken);
        try
        {
            var last = await AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).Select(a => a.ChainHash).FirstOrDefaultAsync(cancellationToken);
            ChainAuditRecords(pending, last);
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        finally
        {
            AuditChainLock.Release();
        }
    }

    private List<AuditLogRecord> PendingAuditRecords() =>
        ChangeTracker.Entries<AuditLogRecord>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();

    private string? LastAuditHash() =>
        AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).Select(a => a.ChainHash).FirstOrDefault();

    private static void ChainAuditRecords(List<AuditLogRecord> pending, string? previousHash)
    {
        var previous = previousHash ?? string.Empty;
        foreach (var record in pending)
        {
            record.ChainHash = AuditChain.Compute(previous, record);
            previous = record.ChainHash;
        }
    }
}
