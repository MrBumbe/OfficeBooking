using OfficeBooking.Application.Common.Logging;

namespace OfficeBooking.Infrastructure.Logging;

/// <summary>Default <see cref="ICorrelationContext"/> outside the web host: no correlation id.</summary>
public sealed class NoCorrelationContext : ICorrelationContext
{
    public string? CorrelationId => null;
}
