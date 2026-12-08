namespace FabrikaVerimlilik.Models.Entities;

public class AuditLogRecord
{
    public int Id { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string UserName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 denetim zinciri: bu kaydın alanları + bir önceki kaydın özeti (bkz. AuditChain).
    /// AppDbContext.SaveChanges içinde otomatik hesaplanır; elle atanmaz.
    /// </summary>
    public string ChainHash { get; set; } = string.Empty;
}