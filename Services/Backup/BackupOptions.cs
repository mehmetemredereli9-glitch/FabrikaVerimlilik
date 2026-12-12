namespace FabrikaVerimlilik.Services.Backup;

/// <summary>"Backup" ayarları. Klasör ayrıdır: <c>Storage:BackupDirectory</c>.</summary>
public sealed class BackupOptions
{
    public const string Section = "Backup";

    /// <summary>Kurtarma noktası hedefi: en yeni yedek bundan eski olamaz.</summary>
    public const int RpoMinutes = 15;

    /// <summary>Kurtarma süresi hedefi.</summary>
    public const int RtoMinutes = 60;

    public bool Enabled { get; set; }
    public int IntervalMinutes { get; set; } = RpoMinutes;
    public int RetentionHourly { get; set; } = 24;
    public int RetentionDaily { get; set; } = 14;
    public string? EncryptionKey { get; set; }
    public string? RemoteDirectory { get; set; }

    public static BackupOptions From(IConfiguration configuration) =>
        configuration.GetSection(Section).Get<BackupOptions>() ?? new BackupOptions();

    /// <summary>Otomatik yedek çalışsın mı? Herkese açık demoda ayar ne derse desin kapalıdır.</summary>
    public static bool AutomaticEnabled(IConfiguration configuration) =>
        From(configuration).Enabled && !configuration.GetValue<bool>("Demo:QuickLogin");
}
