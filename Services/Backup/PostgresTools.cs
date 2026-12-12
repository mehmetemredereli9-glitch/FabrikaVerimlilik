using System.Data;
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

    /// <summary>
    /// Yedeği alır ve tablo başına satır sayısını döner. İkisi AYNI anlık görüntüden okunur (pg_export_snapshot):
    /// yedek sırasında yazılan kayıtlar sayıları tutarsız yapmaz.
    /// </summary>
    public static async Task<SortedDictionary<string, long>> DumpWithRowCountsAsync(string pgDump,
        string connectionString, string target, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using var command = new NpgsqlCommand("SELECT pg_export_snapshot()", connection, transaction);
        var snapshot = (string)(await command.ExecuteScalarAsync(ct))!;

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        await RunAsync(pgDump, [.. Arguments(builder, builder.Database!), "-Fc", "--snapshot=" + snapshot, "-f", target], builder, ct);
        return await CountRowsAsync(connection, ct);
    }

    /// <summary>
    /// Yedeği aynı sunucuda geçici bir veritabanına gerçekten geri yükler, satırları sayar ve veritabanını siler.
    /// Bağlantı kullanıcısının CREATEDB yetkisi olmalıdır.
    /// </summary>
    public static async Task<SortedDictionary<string, long>> RestoreToTemporaryAsync(string pgRestore,
        string connectionString, string dump, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        var name = $"fv_geri_test_{Guid.NewGuid():N}";
        await ExecuteAsync(builder.ConnectionString, $"CREATE DATABASE {name}", ct);
        try
        {
            await RunAsync(pgRestore,
                [.. Arguments(builder, name), "--no-owner", "--no-privileges", "--exit-on-error", dump], builder, ct);
            await using var restored = new NpgsqlConnection(
                new NpgsqlConnectionStringBuilder(builder.ConnectionString) { Database = name }.ConnectionString);
            await restored.OpenAsync(ct);
            return await CountRowsAsync(restored, ct);
        }
        finally
        {
            // Test iptal edilse de geçici veritabanı sunucuda kalmasın.
            await ExecuteAsync(builder.ConnectionString, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)", CancellationToken.None);
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<SortedDictionary<string, long>> CountRowsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT format('%I.%I', schemaname, tablename) FROM pg_tables " +
                              "WHERE schemaname NOT IN ('pg_catalog', 'information_schema')";
        var tables = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                tables.Add(reader.GetString(0));
        }

        var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            // Ad, sunucunun kendi format('%I') kaçışından gelir.
            command.CommandText = "SELECT COUNT(*) FROM " + table;
            // Anahtar tırnaksız tutulur: public."SystemUsers" => public.SystemUsers.
            rows[table.Replace("\"", "")] = (long)(await command.ExecuteScalarAsync(ct))!;
        }
        return rows;
    }

    private static string[] Arguments(NpgsqlConnectionStringBuilder connection, string database) =>
        ["-h", connection.Host!, "-p", connection.Port.ToString(), "-U", connection.Username!, "-d", database, "-w"];

    private static async Task RunAsync(string file, string[] arguments, NpgsqlConnectionStringBuilder connection,
        CancellationToken ct)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // Şifre komut satırına yazılmaz (işlem listesinde görünürdü); ortam değişkeniyle verilir.
        if (!string.IsNullOrEmpty(connection.Password))
            start.Environment["PGPASSWORD"] = connection.Password;
        start.Environment["PGSSLMODE"] = connection.SslMode switch
        {
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            var mode => mode.ToString().ToLowerInvariant()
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
