using System.Net.Mime;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>Shared routing and user resolution.</summary>
[ApiController]
[Authorize]
[Route("BetterJellify")]
[Produces(MediaTypeNames.Application.Json)]
public abstract class BetterJellifyControllerBase : ControllerBase
{
    private readonly IUserManager _userManager;
    private readonly IAuthorizationContext _authorizationContext;

    protected BetterJellifyControllerBase(IUserManager userManager, IAuthorizationContext authorizationContext)
    {
        _userManager = userManager;
        _authorizationContext = authorizationContext;
    }

    // Callers may only look up as themselves, unless they are an administrator or use an API key.
    protected async Task<(User? User, ActionResult? Error)> ResolveUser(Guid? userId)
    {
        var auth = await _authorizationContext.GetAuthorizationInfo(HttpContext).ConfigureAwait(false);
        var requested = userId is null || userId.Value.Equals(Guid.Empty) ? auth.UserId : userId.Value;

        if (requested.Equals(Guid.Empty))
        {
            return (null, BadRequest("userId is required when using an API key"));
        }

        if (!requested.Equals(auth.UserId)
            && !auth.IsApiKey
            && auth.User?.HasPermission(PermissionKind.IsAdministrator) != true)
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden));
        }

        var user = _userManager.GetUserById(requested);
        return user is null ? (null, NotFound("User not found")) : (user, null);
    }
}
