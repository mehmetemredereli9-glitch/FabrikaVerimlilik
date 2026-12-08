using System.Security.Claims;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Mvc;

namespace FabrikaVerimlilik.Controllers.Api;

/// <summary>Oturum açmış kullanıcı. İstemcinin hangi uç noktaları kullanabileceğini rolünden anlaması için.</summary>
[ApiController]
[Route(ApiConventions.RoutePrefix + "/me")]
[Tags("Oturum")]
public sealed class MeApiController : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<CurrentUserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<CurrentUserDto> Get()
    {
        var role = User.IsInRole(AppRoles.Admin) ? AppRoles.Admin
                 : User.IsInRole(AppRoles.Engineer) ? AppRoles.Engineer
                 : AppRoles.Worker;

        return new CurrentUserDto(
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,   // kullanıcı adı
            User.Identity?.Name ?? string.Empty,                               // ad soyad
            role,
            User.FindFirstValue(AppClaims.RoleTitle) ?? role,
            User.FindFirstValue(AppClaims.Sicil));
    }
}
