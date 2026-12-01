using System.DirectoryServices;
using System.DirectoryServices.AccountManagement;
using System.DirectoryServices.ActiveDirectory;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Infrastructure.Security.Directory;

/// <summary>
/// Reads users from Active Directory via <c>System.DirectoryServices.AccountManagement</c> using the app pool identity.
/// Degrades gracefully: when the machine is not domain-joined or a domain controller cannot be reached, lookups
/// return <c>null</c> (sign-in continues with the Windows principal's name) and are not retried for
/// <see cref="RetryAfterFailure"/>.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ActiveDirectoryDirectoryService(
    IOptions<DirectoryOptions> options,
    IClock clock,
    ILogger<ActiveDirectoryDirectoryService> logger) : IDirectoryService
{
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private DateTimeOffset _unavailableUntil = DateTimeOffset.MinValue;

    public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default) =>
        RunAsync<DirectoryUser?>(objectSid, null, context =>
        {
            using var principal = UserPrincipal.FindByIdentity(context, IdentityType.Sid, objectSid);
            if (principal is null)
            {
                return null;
            }

            var office = principal.GetUnderlyingObject() is DirectoryEntry entry
                ? entry.Properties["physicalDeliveryOfficeName"]?.Value as string
                : null;
            return new DirectoryUser(objectSid, principal.DisplayName, principal.EmailAddress, office);
        }, cancellationToken);

    public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<string>>(objectSid, [], context =>
        {
            using var principal = UserPrincipal.FindByIdentity(context, IdentityType.Sid, objectSid);
            if (principal is null)
            {
                return [];
            }

            using var groups = principal.GetAuthorizationGroups(); // includes nested groups
            var names = new List<string>();
            foreach (var group in groups)
            {
                using (group)
                {
                    if (!string.IsNullOrEmpty(group.SamAccountName))
                    {
                        names.Add(group.SamAccountName);
                    }
                }
            }

            return names;
        }, cancellationToken);

    public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default) =>
        RunAsync<bool?>(groupName, null, context =>
        {
            var name = Domain.Users.RoleGroupMapping.NormalizeGroupName(groupName);
            using var group = GroupPrincipal.FindByIdentity(context, IdentityType.SamAccountName, name);
            return group is not null;
        }, cancellationToken);

    /// <summary>
    /// One paged LDAP search for user objects that are members of the group – transitively (LDAP_MATCHING_RULE_IN_CHAIN)
    /// or through their primary group (<c>primaryGroupID</c>, e.g. Domain Users) – reading only <c>objectSid</c>.
    /// </summary>
    public Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<string>?>(groupName, null, context =>
        {
            var name = Domain.Users.RoleGroupMapping.NormalizeGroupName(groupName);
            using var group = GroupPrincipal.FindByIdentity(context, IdentityType.SamAccountName, name);
            if (group?.DistinguishedName is not { } groupDn || group.Sid is not { } groupSid)
            {
                return null;
            }

            var domainDn = groupDn[groupDn.IndexOf("DC=", StringComparison.OrdinalIgnoreCase)..];
            var rid = groupSid.Value[(groupSid.Value.LastIndexOf('-') + 1)..];
            var server = string.IsNullOrEmpty(context.ConnectedServer) ? string.Empty : context.ConnectedServer + "/";
            using var root = new DirectoryEntry($"LDAP://{server}{domainDn}");
            using var searcher = new DirectorySearcher(
                root,
                $"(&(objectCategory=person)(objectClass=user)(|(memberOf:1.2.840.113556.1.4.1941:={EscapeFilter(groupDn)})(primaryGroupID={EscapeFilter(rid)})))",
                ["objectSid"])
            {
                PageSize = 1000,
            };

            var sids = new List<string>();
            using var results = searcher.FindAll();
            foreach (SearchResult result in results)
            {
                if (result.Properties["objectSid"] is { Count: > 0 } values && values[0] is byte[] bytes)
                {
                    sids.Add(new System.Security.Principal.SecurityIdentifier(bytes, 0).Value.ToUpperInvariant());
                }
            }

            return sids;
        }, cancellationToken);

    /// <summary>Escapes a value for an LDAP search filter (RFC 4515).</summary>
    internal static string EscapeFilter(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
        {
            var escaped = c switch
            {
                '\\' => @"\5c",
                '*' => @"\2a",
                '(' => @"\28",
                ')' => @"\29",
                '\0' => @"\00",
                _ => null,
            };
            if (escaped is null)
            {
                builder.Append(c);
            }
            else
            {
                builder.Append(escaped);
            }
        }

        return builder.ToString();
    }

    /// <summary>Runs a directory lookup off the request thread; <c>subject</c> (SID or group name) is only logged.</summary>
    private async Task<T> RunAsync<T>(string subject, T fallback, Func<PrincipalContext, T> lookup, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        lock (_gate)
        {
            if (clock.UtcNow < _unavailableUntil)
            {
                return fallback;
            }
        }

        try
        {
            // AccountManagement is synchronous (LDAP); keep it off the request thread.
            return await Task.Run(() =>
            {
                using var context = CreateContext();
                return lookup(context);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ActiveDirectoryObjectNotFoundException or PrincipalServerDownException
                                       or ActiveDirectoryOperationException or PrincipalOperationException
                                       or DirectoryServicesCOMException or InvalidOperationException)
        {
            lock (_gate)
            {
                _unavailableUntil = clock.UtcNow + RetryAfterFailure;
            }

            using var scope = logger.BeginOperation("Identity", "DirectoryLookup");
            if (ex is ActiveDirectoryObjectNotFoundException)
            {
                // Expected on machines that are not domain-joined (developer PCs): no stack trace.
                logger.LogWarning("Active Directory is not available ({Reason}); continuing without directory data for {RetryMinutes} minutes",
                    ex.Message, RetryAfterFailure.TotalMinutes);
            }
            else
            {
                logger.LogWarning(ex, "Active Directory lookup failed for {DirectorySubject}; continuing without directory data for {RetryMinutes} minutes",
                    subject, RetryAfterFailure.TotalMinutes);
            }
            return fallback;
        }
    }

    private PrincipalContext CreateContext()
    {
        var domain = options.Value.Domain;
        if (string.IsNullOrWhiteSpace(domain))
        {
            // Throws ActiveDirectoryObjectNotFoundException quickly when the machine is not domain-joined.
            using var computerDomain = System.DirectoryServices.ActiveDirectory.Domain.GetComputerDomain();
            domain = computerDomain.Name;
        }

        return new PrincipalContext(ContextType.Domain, domain);
    }
}
