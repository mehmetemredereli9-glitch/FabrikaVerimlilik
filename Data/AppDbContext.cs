using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Models.Enterprise;
using FabrikaVerimlilik.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FabrikaVerimlilik.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : this((DbContextOptions)options)
    {
    }

    /// <summary>Sağlayıcıya özgü alt sınıf (<see cref="PostgresAppDbContext"/>) kendi seçenek tipiyle buradan geçer.</summary>
    protected AppDbContext(DbContextOptions options)
        : base(options)
    {
        // Liste aramaları SQL'de çalışır; SQLite'ın lower()'ı Türkçe harfleri bilmediği için C# kuralı
        // veritabanına fonksiyon olarak verilir. Bağlantı kapalıysa kayıt açılışta uygulanır.
        if (Database.GetDbConnection() is SqliteConnection sqlite)
            sqlite.CreateFunction(ListFilter.SqlFunction, (string? value) => ListFilter.Normalize(value), isDeterministic: true);
    }

    /// <summary>
    /// true iken kayıtlar dış dünyaya duyurulmaz: ERP'ye teyit kuyruğa yazılmaz, canlı bildirim gitmez.
    /// Kurulum ve örnek veri yazımı içindir; geçmiş veri "yeni olay" değildir (ERP'ye 270 eski vardiya gitmesin).
    /// </summary>
    public bool SuppressIntegrationEvents { get; set; }

    public DbSet<ProductionLine> ProductionLines => Set<ProductionLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDbFunction(typeof(ListFilter).GetMethod(nameof(ListFilter.Normalize))!).HasName(ListFilter.SqlFunction);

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

        // Duruş / fire kaydı en fazla bir vardiya kapanışında sayılır. Kapanış silinirse kayıt silinmez, bağı boşalır.
        modelBuilder.Entity<OperationTaskRecord>()
            .HasOne(r => r.ShiftClosure)
            .WithMany()
            .HasForeignKey(r => r.ShiftClosureId)
            .OnDelete(DeleteBehavior.SetNull);

        // Bir hattın bir üretim günündeki vardiyası (raporlar ve kapanış önerisi bu alanlarla arar).
        modelBuilder.Entity<ShiftClosureRecord>()
            .HasIndex(c => new { c.LineCode, c.ShiftDate, c.ShiftNo });

        // Tarih aralığı filtreleri ve "en yeni üstte" listeleri (rapor, pano, liste ekranları).
        modelBuilder.Entity<ShiftClosureRecord>().HasIndex(c => c.ShiftDate);
        modelBuilder.Entity<OperationTaskRecord>().HasIndex(r => r.OccurredAt);
        modelBuilder.Entity<OperationTaskRecord>().HasIndex(r => new { r.LineCode, r.OccurredAt }); // vardiya kapanış önerisi
        modelBuilder.Entity<OperationTaskRecord>().HasIndex(r => r.Code).IsUnique();
        modelBuilder.Entity<AttendanceRecord>().HasIndex(a => new { a.WorkDate, a.Code });
        modelBuilder.Entity<LeaveRequestRecord>().HasIndex(l => l.StartDate);
        modelBuilder.Entity<AuditLogRecord>().HasIndex(a => a.CreatedAt);

        // Türkçe arama / filtre sütunları (RefreshSearchKeys doldurur). Eşitlik ve sıralama indeksle çözülür;
        // SearchKey ortada geçen aramayla tarandığı için indekslenmez (bkz. docs/PERFORMANS.md "Büyük veri").
        modelBuilder.Entity<SpcLimit>().HasIndex(l => l.LineCode).IsUnique();
        modelBuilder.Entity<OperationTaskRecord>().HasIndex(r => new { r.CategoryKey, r.OccurredAt }); // liste, pano, CSV
        modelBuilder.Entity<OperationTaskRecord>().HasIndex(r => r.StatusKey);                       // açık görevler
        modelBuilder.Entity<ShiftClosureRecord>().HasIndex(c => new { c.LineKey, c.ShiftDate });     // hat filtresi
        modelBuilder.Entity<AuditLogRecord>().HasIndex(a => new { a.Action, a.Id });                 // güvenlik olayları

        // --- ERP entegrasyonu ---
        // İş emri numarası ERP ile ortak anahtar: bir kez.
        modelBuilder.Entity<WorkOrder>().HasIndex(w => w.OrderNo).IsUnique();
        // İyimser eşzamanlılık: aynı iş emrinin iki sürümü aynı anda gelirse eski sürüm yenisinin üzerine yazamaz.
        modelBuilder.Entity<WorkOrder>().Property(w => w.Revision).IsConcurrencyToken();
        modelBuilder.Entity<ShiftClosureRecord>().Property(c => c.Revision).IsConcurrencyToken();
        // Kapanışta hattın sıradaki iş emri aranır.
        modelBuilder.Entity<WorkOrder>().HasIndex(w => new { w.LineCode, w.Status, w.DueDate });
        // Aynı mesaj iki kez kuyruğa yazılamaz (tekrar gönderim anahtarı ERP'de de bu).
        modelBuilder.Entity<ErpOutboxMessage>().ToTable("ErpOutbox").HasIndex(m => m.IdempotencyKey).IsUnique();
        // Gönderici: sırası gelmiş bekleyen mesajlar.
        modelBuilder.Entity<ErpOutboxMessage>().HasIndex(m => new { m.Status, m.NextAttemptAt });
        modelBuilder.Entity<ErpOutboxMessage>().HasIndex(m => m.AggregateKey);
        // Bir iş emrinin kapanışları (ilerleme hesabı).
        modelBuilder.Entity<ShiftClosureRecord>().HasIndex(c => c.WorkOrderNo);

        // --- Zaman damgaları UTC (bkz. FactoryTime) ---
        // Yazarken: sistem saatine göre üretilmiş (Kind = Local) bir değer kaçarsa UTC'ye çevrilir.
        // Okurken: SQLite saat dilimi bilgisi saklamadığı için değer UTC olarak işaretlenir (API'de "Z" ile döner).
        modelBuilder.Entity<AuditLogRecord>().Property(a => a.CreatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ShiftClosureRecord>().Property(c => c.ClosedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<OperationTaskRecord>().Property(r => r.CreatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<OperationTaskRecord>().Property(r => r.OccurredAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ShiftAssignmentOverrideRecord>().Property(o => o.UpdatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ActionItemRecord>().Property(a => a.CreatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ActionItemRecord>().Property(a => a.ClosedAt).HasConversion(NullableUtcConverter);
        modelBuilder.Entity<ShiftHandoverRecord>().Property(h => h.CreatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ShiftHandoverRecord>().Property(h => h.AcknowledgedAt).HasConversion(NullableUtcConverter);
        modelBuilder.Entity<ThresholdRuleRecord>().Property(r => r.UpdatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<WorkOrder>().Property(w => w.ReceivedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<WorkOrder>().Property(w => w.UpdatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ErpOutboxMessage>().Property(m => m.CreatedAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ErpOutboxMessage>().Property(m => m.NextAttemptAt).HasConversion(UtcConverter);
        modelBuilder.Entity<ErpOutboxMessage>().Property(m => m.LastAttemptAt).HasConversion(NullableUtcConverter);
        modelBuilder.Entity<ErpOutboxMessage>().Property(m => m.SentAt).HasConversion(NullableUtcConverter);
    }

    private static readonly ValueConverter<DateTime, DateTime> UtcConverter = new(
        v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private static readonly ValueConverter<DateTime?, DateTime?> NullableUtcConverter = new(
        v => v.HasValue
            ? v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc)
            : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<BranchLocation> BranchLocations => Set<BranchLocation>();
    public DbSet<EmployeeRecord> EmployeeRecords => Set<EmployeeRecord>();
    public DbSet<ShiftTeam> ShiftTeams => Set<ShiftTeam>();
    public DbSet<WorkSchedulePlan> WorkSchedulePlans => Set<WorkSchedulePlan>();
    public DbSet<OvertimePolicy> OvertimePolicies => Set<OvertimePolicy>();
    public DbSet<LeaveRequestRecord> LeaveRequestRecords => Set<LeaveRequestRecord>();
    public DbSet<OperationTaskRecord> OperationTaskRecords => Set<OperationTaskRecord>();
    public DbSet<MasterDataCode> MasterDataCodes => Set<MasterDataCode>();
    public DbSet<SpcLimit> SpcLimits => Set<SpcLimit>();
    public DbSet<SupportTicketRecord> SupportTicketRecords => Set<SupportTicketRecord>();
    public DbSet<AuditLogRecord> AuditLogs => Set<AuditLogRecord>();
    public DbSet<ShiftClosureRecord> ShiftClosures => Set<ShiftClosureRecord>();

    // ERP entegrasyonu: gelen iş emirleri ve giden mesaj kuyruğu (outbox).
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<ErpOutboxMessage> ErpOutbox => Set<ErpOutboxMessage>();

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
        BumpShiftClosureRevisions();
        RefreshSearchKeys();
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
        BumpShiftClosureRevisions();
        RefreshSearchKeys();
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

    /// <summary>
    /// Arama / filtre anahtarları tek noktada, her kaydetmede yeniden hesaplanır: alanı değiştiren yeni bir kod yolu
    /// anahtarı güncellemeyi unutamaz. Alan listesi ekranların aradığı alanlarla aynıdır (ShiftClosuresController,
    /// OperationRecordService). ExecuteUpdate bu kancayı atlar; bu tablolarda kullanılmaz.
    /// </summary>
    private void RefreshSearchKeys()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;
            if (entry.State == EntityState.Added && entry.Entity is OperationTaskRecord added && added.OccurredAt == default)
                added.OccurredAt = added.CreatedAt;
            switch (entry.Entity)
            {
                case ShiftClosureRecord c:
                    c.SearchKey = ListFilter.Key(c.ShiftCode, c.ShiftName, c.ClosedBy, c.Notes);
                    c.LineKey = ListFilter.Normalize(c.LineCode);
                    break;
                case OperationTaskRecord r:
                    r.SearchKey = ListFilter.Key(r.Code, r.Title, r.Owner, r.LineCode);
                    r.CategoryKey = ListFilter.Normalize(r.Category);
                    r.StatusKey = ListFilter.Normalize(r.Status);
                    r.LineKey = ListFilter.Normalize(r.LineCode);
                    // Kayıp sınıfı: operatör, makine ve tohum verisi aynı noktadan sınıflanır.
                    r.LossClass = r.CategoryKey != ListFilter.Normalize(OperationRecordService.CategoryDowntime) ? string.Empty
                        : r.LossClass.Length > 0 ? r.LossClass : LossClasses.Classify(r.Title);
                    r.ReasonCode = r.CategoryKey != ListFilter.Normalize(OperationRecordService.CategoryDowntime) ? string.Empty
                        : r.ReasonCode.Length > 0 ? r.ReasonCode : DowntimeReasons.FromText(r.Title);
                    break;
                case AuditLogRecord a:
                    a.UserKey = ListFilter.Normalize(a.UserName);
                    break;
            }
        }
    }

    // Tek noktada artırılır: kapanışı güncelleyen yeni bir kod yolu sürümü artırmayı unutamaz.
    private void BumpShiftClosureRevisions()
    {
        foreach (var entry in ChangeTracker.Entries<ShiftClosureRecord>().Where(e => e.State == EntityState.Modified))
            entry.Entity.Revision++;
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
