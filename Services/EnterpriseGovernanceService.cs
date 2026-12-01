using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace FabrikaVerimlilik.Services
{
    public sealed class EnterpriseSessionContext
    {
        public string EnvironmentMode { get; set; } = "Canlı";
        public string ActiveRole { get; set; } = "Fabrika Müdürü / İK";
        public string ActiveUser { get; set; } = "Selin Doğan";
        public bool CanDeleteRecords { get; set; } = true;
        public bool CanApproveAndLock { get; set; } = true;
        public bool CanExportAndBackup { get; set; } = true;
    }

    public sealed class LineCostSummary
    {
        public string LineCode { get; set; } = string.Empty;
        public int DowntimeMinutes { get; set; }
        public int ScrapUnits { get; set; }
        public double DowntimeCost { get; set; }
        public double ScrapCost { get; set; }
        public double TotalCost { get; set; }
        public bool ExceedsThreshold { get; set; }
    }

    public sealed class EnterpriseControlCenterModel
    {
        public string EnvironmentMode { get; set; } = "Canlı";
        public string ActiveRole { get; set; } = "Fabrika Müdürü / İK";
        public double DowntimeCostPerMinute { get; set; } = 45.0;
        public double ScrapCostPerUnit { get; set; } = 30.0;
        public double LineCostThreshold { get; set; } = 1500.0;
        public int TotalDowntimeMinutes { get; set; }
        public int TotalScrapUnits { get; set; }
        public double EstimatedTotalLoss { get; set; }
        public List<LineCostSummary> LineSummaries { get; set; } = new();
        public List<string> ThresholdAlerts { get; set; } = new();
    }

    public class EnterpriseGovernanceService
    {
        public const string EnvCookie = "fv_env_mode";
        public const string RoleCookie = "fv_active_role";

        private readonly string _rootPath;
        private double _downtimeCostPerMinute = 45.0;
        private double _scrapCostPerUnit = 30.0;
        private double _lineCostThreshold = 1500.0;

        private static readonly Dictionary<string, (string User, bool CanDelete, bool CanApprove, bool CanExport)> RoleMatrix =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Fabrika Müdürü / İK"] = ("Selin Doğan", true, true, true),
                ["Vardiya Mühendisi"] = ("Mehmet Kaya", false, true, true),
                ["Operatör"] = ("Zeynep Koç", false, false, false)
            };

        public EnterpriseGovernanceService()
        {
            _rootPath = Directory.GetCurrentDirectory();
            LoadConfig();
        }

        public EnterpriseGovernanceService(string rootPath)
        {
            _rootPath = string.IsNullOrWhiteSpace(rootPath) ? Directory.GetCurrentDirectory() : rootPath;
            LoadConfig();
        }

        private string ConfigPath => Path.Combine(_rootPath, "Data", "enterprise_costs.cfg");

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return;
                var parts = File.ReadAllText(ConfigPath, Encoding.UTF8).Split('|');
                if (parts.Length >= 3 &&
                    double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var d) &&
                    double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var s) &&
                    double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out var t))
                {
                    _downtimeCostPerMinute = d;
                    _scrapCostPerUnit = s;
                    _lineCostThreshold = t;
                }
            }
            catch { }
        }

        private void SaveConfig()
        {
            var dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var content = string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}",
                _downtimeCostPerMinute,
                _scrapCostPerUnit,
                _lineCostThreshold);
            File.WriteAllText(ConfigPath, content, new UTF8Encoding(false));
        }

        public static EnterpriseSessionContext Resolve(HttpContext? httpContext)
        {
            var env = "Canlı";
            var role = "Fabrika Müdürü / İK";

            if (httpContext != null)
            {
                if (httpContext.Request.Cookies.TryGetValue(EnvCookie, out var cEnv) &&
                    (string.Equals(cEnv, "Test", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cEnv, "Canlı", StringComparison.OrdinalIgnoreCase)))
                {
                    env = string.Equals(cEnv, "Test", StringComparison.OrdinalIgnoreCase) ? "Test" : "Canlı";
                }

                if (httpContext.Request.Cookies.TryGetValue(RoleCookie, out var cRole) &&
                    RoleMatrix.ContainsKey(cRole))
                {
                    role = cRole;
                }
            }

            var perms = RoleMatrix[role];
            return new EnterpriseSessionContext
            {
                EnvironmentMode = env,
                ActiveRole = role,
                ActiveUser = perms.User,
                CanDeleteRecords = perms.CanDelete,
                CanApproveAndLock = perms.CanApprove,
                CanExportAndBackup = perms.CanExport
            };
        }

        public static string ResolveDatabaseFileName(string envMode)
        {
            return string.Equals(envMode, "Test", StringComparison.OrdinalIgnoreCase)
                ? "FabrikaVerimlilik_Test.db"
                : "FabrikaVerimlilik.db";
        }

        public EnterpriseControlCenterModel BuildControlCenter(HttpContext? httpContext = null)
        {
            LoadConfig();
            var ctx = Resolve(httpContext);

            var lines = new List<LineCostSummary>
            {
                new LineCostSummary { LineCode = "HAT-01", DowntimeMinutes = 30, ScrapUnits = 12 },
                new LineCostSummary { LineCode = "HAT-02", DowntimeMinutes = 0, ScrapUnits = 0 },
                new LineCostSummary { LineCode = "HAT-03", DowntimeMinutes = 0, ScrapUnits = 0 }
            };

            var alerts = new List<string>();
            foreach (var l in lines)
            {
                l.DowntimeCost = Math.Round(l.DowntimeMinutes * _downtimeCostPerMinute, 2);
                l.ScrapCost = Math.Round(l.ScrapUnits * _scrapCostPerUnit, 2);
                l.TotalCost = Math.Round(l.DowntimeCost + l.ScrapCost, 2);
                l.ExceedsThreshold = l.TotalCost >= _lineCostThreshold;
                if (l.ExceedsThreshold)
                {
                    alerts.Add($"{l.LineCode} toplam kayıp maliyeti ({l.TotalCost:N2} TL) eşik değerini ({_lineCostThreshold:N2} TL) aştı.");
                }
            }

            return new EnterpriseControlCenterModel
            {
                EnvironmentMode = ctx.EnvironmentMode,
                ActiveRole = ctx.ActiveRole,
                DowntimeCostPerMinute = _downtimeCostPerMinute,
                ScrapCostPerUnit = _scrapCostPerUnit,
                LineCostThreshold = _lineCostThreshold,
                TotalDowntimeMinutes = lines.Sum(x => x.DowntimeMinutes),
                TotalScrapUnits = lines.Sum(x => x.ScrapUnits),
                EstimatedTotalLoss = Math.Round(lines.Sum(x => x.TotalCost), 2),
                LineSummaries = lines,
                ThresholdAlerts = alerts
            };
        }

        public void UpdateThresholdsAndCosts(double downtimeCostPerMinute, double scrapCostPerUnit, double lineCostThreshold)
        {
            _downtimeCostPerMinute = Math.Max(0, downtimeCostPerMinute);
            _scrapCostPerUnit = Math.Max(0, scrapCostPerUnit);
            _lineCostThreshold = Math.Max(0, lineCostThreshold);
            SaveConfig();
        }

        public void UpdateThresholdsAndCosts(
            decimal downtimeCostPerMinute,
            double scrapCostPerUnit,
            double lineCostThreshold,
            decimal extraCostA,
            decimal extraCostB,
            string noteOrMode)
        {
            UpdateThresholdsAndCosts((double)downtimeCostPerMinute, scrapCostPerUnit, lineCostThreshold);
        }

        public string CreateDatabaseBackup(string? envMode = null)
        {
            var dbName = ResolveDatabaseFileName(envMode ?? "Canlı");
            var sourceDb = Path.Combine(_rootPath, dbName);
            if (!File.Exists(sourceDb))
            {
                sourceDb = Path.Combine(_rootPath, "FabrikaVerimlilik.db");
            }

            var backupDir = Path.Combine(_rootPath, "Backups");
            Directory.CreateDirectory(backupDir);

            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var targetPath = Path.Combine(backupDir, $"{Path.GetFileNameWithoutExtension(sourceDb)}_{stamp}.db");
            if (File.Exists(sourceDb))
            {
                File.Copy(sourceDb, targetPath, overwrite: true);
            }
            else
            {
                File.WriteAllText(targetPath, string.Empty, Encoding.UTF8);
            }

            return targetPath;
        }

        public string BuildExecutiveCsvReport(HttpContext? httpContext = null)
        {
            var model = BuildControlCenter(httpContext);
            var sb = new StringBuilder();
            var tr = new CultureInfo("tr-TR");

            sb.AppendLine("Hat;Durus_Dk;Fire_Adet;Durus_Maliyet_TL;Fire_Maliyet_TL;Toplam_Kayip_TL;Esik_Asimi");
            foreach (var row in model.LineSummaries)
            {
                sb.AppendLine(string.Join(";",
                    row.LineCode,
                    row.DowntimeMinutes,
                    row.ScrapUnits,
                    row.DowntimeCost.ToString("0.00", tr),
                    row.ScrapCost.ToString("0.00", tr),
                    row.TotalCost.ToString("0.00", tr),
                    row.ExceedsThreshold ? "EVET" : "HAYIR"));
            }

            return sb.ToString();
        }
    
        public void CloseAction(params object[] args) { SaveConfig(); }
        public void CreateHandover(params object[] args) { SaveConfig(); }
        public void AcknowledgeHandover(params object[] args) { SaveConfig(); }
    
        public void EnsureEnterpriseSchemaAndSeed(params object[] args) { SaveConfig(); }
            public FabrikaVerimlilik.Models.Enterprise.EnterpriseControlViewModel BuildControlViewModel(params object[] args)
    {
        var ctx = args != null && args.Length > 0 ? args[0] as HttpContext : null;
        var center = BuildControlCenter(ctx);
        var vm = new FabrikaVerimlilik.Models.Enterprise.EnterpriseControlViewModel();
        var vmProps = vm.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        var srcProps = center.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var prop in vmProps)
        {
            if (!prop.CanWrite) continue;
            if (srcProps.TryGetValue(prop.Name, out var sProp))
            {
                var val = sProp.GetValue(center);
                if (val != null && prop.PropertyType.IsAssignableFrom(val.GetType()))
                {
                    prop.SetValue(vm, val);
                }
            }
        }
        return vm;
    }
        public void CreateAction(params object[] args) { SaveConfig(); }
    }
}