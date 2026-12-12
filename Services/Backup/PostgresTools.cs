using System.Diagnostics;
using Npgsql;

namespace FabrikaVerimlilik.Services.Backup;

/// <summary>PostgreSQL'in kendi araçları (pg_dump / pg_restore). Yoksa PostgreSQL yedeği alınmaz.</summary>
public static class PostgresTools
{
    public const string Missing = "pg_dump PATH'te bulunamadı: PostgreSQL yedeği ALINMIYOR. PostgreSQL istemci araçlarını kurun.";

    public static string? Find(string tool)
    {
        var file = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, file))
            .FirstOrDefault(File.Exists);
    }

    public static Task DumpAsync(string pgDump, string connectionString, string target, CancellationToken ct)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        // Şifre komut satırına yazılmaz (işlem listesinde görünürdü); ortam değişkeniyle verilir.
        return RunAsync(pgDump,
            ["-Fc", "-h", connection.Host!, "-p", connection.Port.ToString(), "-U", connection.Username!,
             "-d", connection.Database!, "-w", "-f", target],
            connection.Password, connection.SslMode.ToString(), ct);
    }

    /// <summary>Arşivin okunabildiğini gösterir; gerçek bir geri yükleme DEĞİLDİR.</summary>
    public static Task ListAsync(string pgRestore, string dump, CancellationToken ct) =>
        RunAsync(pgRestore, ["--list", dump], null, null, ct);

    private static async Task RunAsync(string file, string[] arguments, string? password, string? sslMode, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(password))
            start.Environment["PGPASSWORD"] = password;
        if (sslMode is not null)
            start.Environment["PGSSLMODE"] = sslMode switch
            {
                "VerifyCA" => "verify-ca",
                "VerifyFull" => "verify-full",
                _ => sslMode.ToLowerInvariant()
            };

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        await output;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(file)} hata kodu {process.ExitCode}: {(await error).Trim()}");
    }
}
