using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers;

/// <summary>
/// Controller'larda "şimdi" de servislerle aynı saat sağlayıcıdan (DI'daki <see cref="TimeProvider"/>) okunur;
/// uçtan uca testler saati FakeTimeProvider ile sabitleyebilir (ör. gece yarısı vardiya varsayılanı).
/// </summary>
public static class ControllerClock
{
    public static TimeProvider Clock(this ControllerBase controller) =>
        controller.HttpContext?.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
}
