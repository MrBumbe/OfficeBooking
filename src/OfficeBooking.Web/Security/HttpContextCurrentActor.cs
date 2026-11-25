using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Web.Security;

/// <summary>
/// <see cref="ICurrentActor"/> for web requests: the signed-in, provisioned user. Outside a request (startup, background
/// work) or for unauthenticated requests it reports <see cref="ICurrentActor.SystemName"/>.
/// </summary>
public sealed class HttpContextCurrentActor(IHttpContextAccessor accessor) : ICurrentActor
{
    public Guid? UserId => accessor.HttpContext?.User.GetUserId();

    public string Name
    {
        get
        {
            var user = accessor.HttpContext?.User;
            return user?.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? name : ICurrentActor.SystemName;
        }
    }
}
