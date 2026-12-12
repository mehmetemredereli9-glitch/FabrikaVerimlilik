using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Yöneticinin kayıt silme işlemi ve kuralları (controller'da değil burada, testli):
///  • Kilitli vardiya kapanışı silinemez; önce bilinçli olarak (gerekçeyle) kilidi açılmalıdır.
///  • Kilitli bir kapanışta sayılmış duruş / fire kaydı silinemez; aksi halde kapanıştaki toplam ile kayıtlar ayrışır.
///  • Personel silinirse bağlı kullanıcı hesabının oturumu düşer (sicil eskir).
///  • Her silme, silinen kaydın özetiyle (eski değer) denetim izine yazılır; silen kişi denetim kaydının sahibidir.
/// </summary>
public sealed class RecordDeletionService
{
    /// <summary>Silinebilen kayıt türleri (formdaki "entity" değeri).</summary>
    public static readonly IReadOnlyList<string> Entities = new[] { "Attendance", "Personnel", "Team", "Task", "Leave", "ShiftClosure" };

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;

    public RecordDeletionService(AppDbContext db, AuditTrail audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<OperationResult> DeleteAsync(string? entity, int id, AuditActor actor)
    {
        var kind = (entity ?? string.Empty).Trim();
        if (id <= 0 || kind.Length == 0)
            return new OperationResult(false, "Geçersiz silme isteği.");
        if (!Entities.Contains(kind))
            return new OperationResult(false, $"Desteklenmeyen kayıt türü '{kind}'.");

        var error = kind switch
        {
            "Attendance" => await DeleteAttendanceAsync(id, actor),
            "Personnel" => await DeletePersonnelAsync(id, actor),
            "Team" => await DeleteTeamAsync(id, actor),
            "Task" => await DeleteTaskAsync(id, actor),
            "Leave" => await DeleteLeaveAsync(id, actor),
            _ => await DeleteShiftClosureAsync(id, actor)
        };
        if (error is not null)
            return new OperationResult(false, error);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return new OperationResult(false, "Kayıt bu sırada başka biri tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }
        return new OperationResult(true, _deletedLabel + " kaydı silindi.", id);
    }

    private string _deletedLabel = string.Empty;

    private static string NotFound(string kind, int id) => $"Kayıt bulunamadı ({kind} #{id}).";

    private void Log(AuditActor actor, string module, string action, string label, string details = "")
    {
        _deletedLabel = label;
        _audit.Add(actor, module, action, string.IsNullOrEmpty(details) ? label : $"{label} | {details}");
    }

    private async Task<string?> DeleteAttendanceAsync(int id, AuditActor actor)
    {
        var record = await _db.AttendanceRecords.FirstOrDefaultAsync(x => x.Id == id);
        if (record is null) return NotFound("Attendance", id);
        Log(actor, "Giriş-Çıkış", "Kayıt Silindi", $"{record.Code} - {record.EmployeeName}",
            $"Gün: {record.WorkDate:dd.MM.yyyy} | Giriş: {record.CheckIn} | Çıkış: {record.CheckOut}");
        _db.AttendanceRecords.Remove(record);
        return null;
    }

    private async Task<string?> DeletePersonnelAsync(int id, AuditActor actor)
    {
        var employee = await _db.EmployeeRecords.FirstOrDefaultAsync(x => x.Id == id);
        if (employee is null) return NotFound("Personnel", id);
        Log(actor, "Personel", "Kayıt Silindi", $"{employee.Code} - {employee.FullName}", $"Rol: {employee.Role} | Ekip: {employee.TeamName}");
        // Bağlı hesabın oturumundaki sicil eskir: oturum düşürülür (bağ veritabanında SetNull ile kalkar).
        foreach (var account in await _db.SystemUsers.Where(u => u.EmployeeId == employee.Id).ToListAsync())
            account.SecurityStamp = SystemUser.NewSecurityStamp();
        _db.EmployeeRecords.Remove(employee);
        return null;
    }

    private async Task<string?> DeleteTeamAsync(int id, AuditActor actor)
    {
        var team = await _db.ShiftTeams.FirstOrDefaultAsync(x => x.Id == id);
        if (team is null) return NotFound("Team", id);
        Log(actor, "Ekipler", "Ekip Silindi", $"{team.Code} - {team.Name}");
        _db.ShiftTeams.Remove(team);
        return null;
    }

    private async Task<string?> DeleteTaskAsync(int id, AuditActor actor)
    {
        var task = await _db.OperationTaskRecords.FirstOrDefaultAsync(x => x.Id == id);
        if (task is null) return NotFound("Task", id);

        if (task.ShiftClosureId is { } ownerId &&
            await _db.ShiftClosures.Where(c => c.Id == ownerId && c.IsLocked).Select(c => c.ShiftCode).FirstOrDefaultAsync() is { } lockedOwner)
            return $"{task.Code} kilitli {lockedOwner} vardiya kapanışında sayıldı; silmek için önce kapanışın kilidini açın.";

        Log(actor, "Vardiya Görevleri", "Kayıt Silindi", $"{task.Code} - {task.Title}",
            $"Tür: {task.Category} | Hat: {task.LineCode} | Kayıp: {task.ImpactMinutesOrQty}");
        _db.OperationTaskRecords.Remove(task);
        return null;
    }

    private async Task<string?> DeleteLeaveAsync(int id, AuditActor actor)
    {
        var leave = await _db.LeaveRequestRecords.FirstOrDefaultAsync(x => x.Id == id);
        if (leave is null) return NotFound("Leave", id);
        Log(actor, "İzin Yönetimi", "İzin Talebi Silindi", $"{leave.Code} - {leave.EmployeeName} ({leave.LeaveType})",
            $"{leave.StartDate:dd.MM.yyyy}-{leave.EndDate:dd.MM.yyyy} | Durum: {leave.Status}");
        _db.LeaveRequestRecords.Remove(leave);
        return null;
    }

    private async Task<string?> DeleteShiftClosureAsync(int id, AuditActor actor)
    {
        var closure = await _db.ShiftClosures.FirstOrDefaultAsync(x => x.Id == id);
        if (closure is null) return NotFound("ShiftClosure", id);

        // Kapanışlar OEE ve maliyet raporlarına giren kayıtlardır: kilitliyken silinemez, önce gerekçeyle kilidi açılır.
        if (closure.IsLocked)
            return $"{closure.ShiftCode} ({closure.LineCode}) kilitli. Silmek için önce kilidini açın.";

        Log(actor, "Vardiya Kapanış", "Vardiya Kapanışı Silindi", $"{closure.ShiftCode} ({closure.LineCode})",
            $"Üretim: {closure.ProducedUnits}/{closure.PlannedUnits} | Duruş: {closure.DowntimeMinutes}dk | Fire: {closure.ScrapUnits} | OEE: %{closure.OeeScore}");
        _db.ShiftClosures.Remove(closure);
        return null;
    }
}
