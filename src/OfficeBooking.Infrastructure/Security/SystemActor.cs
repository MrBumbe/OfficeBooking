using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Infrastructure.Security;

/// <summary>Default <see cref="ICurrentActor"/> until user identity exists (T06): every change is made by <c>system</c>.</summary>
public sealed class SystemActor : ICurrentActor
{
    public Guid? UserId => null;

    public string Name => ICurrentActor.SystemName;
}
