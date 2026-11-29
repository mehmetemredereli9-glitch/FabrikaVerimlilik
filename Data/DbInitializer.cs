using FabrikaVerimlilik.Models;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Data;

public static class DbInitializer
{
    public static async Task SeedAsync(AppDbContext context)
    {
        await context.Database.MigrateAsync();

        if (!await context.Shifts.AnyAsync())
        {
            context.Shifts.AddRange(
                new Shift { Name = "1. Vardiya (08:00-16:00)", PlannedMinutes = 480 },
                new Shift { Name = "2. Vardiya (16:00-00:00)", PlannedMinutes = 480 },
                new Shift { Name = "3. Vardiya (00:00-08:00)", PlannedMinutes = 480 }
            );
            await context.SaveChangesAsync();
        }

        if (!await context.ProductionLines.AnyAsync())
        {
            context.ProductionLines.AddRange(
                new ProductionLine { Code = "HAT-01", Name = "Montaj Hattı 1" },
                new ProductionLine { Code = "HAT-02", Name = "Montaj Hattı 2" },
                new ProductionLine { Code = "PAK-01", Name = "Paketleme Hattı 1" }
            );
            await context.SaveChangesAsync();
        }

        if (!await context.Products.AnyAsync())
        {
            context.Products.AddRange(
                new Product { Code = "URN-101", Name = "Standart Gövde A1" },
                new Product { Code = "URN-102", Name = "Kompakt Gövde B2" }
            );
            await context.SaveChangesAsync();
        }

        if (!await context.ReasonCodes.AnyAsync())
        {
            context.ReasonCodes.AddRange(
                new ReasonCode { Code = "DUR-01", Name = "Kalıp / Ürün Değişimi" },
                new ReasonCode { Code = "DUR-02", Name = "Mekanik Arıza" },
                new ReasonCode { Code = "DUR-03", Name = "Malzeme Bekleme" },
                new ReasonCode { Code = "FIR-01", Name = "Sensör / Ölçü Sapması" }
            );
            await context.SaveChangesAsync();
        }

        if (!await context.ShiftRuns.AnyAsync())
        {
            var firstShift = await context.Shifts.OrderBy(s => s.Id).FirstAsync();
            var firstLine = await context.ProductionLines.OrderBy(l => l.Id).FirstAsync();
            var firstProduct = await context.Products.OrderBy(p => p.Id).FirstAsync();

            context.ShiftRuns.Add(new ShiftRun
            {
                RunDate = DateOnly.FromDateTime(DateTime.Today),
                ShiftId = firstShift.Id,
                ProductionLineId = firstLine.Id,
                ProductId = firstProduct.Id,
                TargetQuantity = 500,
                ProducedQuantity = 0,
                ScrapQuantity = 0
            });
            await context.SaveChangesAsync();
        }
    }
}