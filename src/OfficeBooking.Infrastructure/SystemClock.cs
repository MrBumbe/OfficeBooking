using OfficeBooking.Domain.Common;

namespace OfficeBooking.Infrastructure;

/// <summary>Production <see cref="IClock"/> backed by <see cref="TimeProvider.System"/>.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => TimeProvider.System.GetUtcNow();
}
