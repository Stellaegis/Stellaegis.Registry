using System.Collections.Concurrent;
using Stellaegis.Primitives;

namespace Stellaegis.Registry.InMemory;

/// <summary>What the in-memory stores hold. One instance per host; the rights are lost with the process.</summary>
public sealed class InMemoryRegistryData
{
    internal ConcurrentDictionary<Compartment, CompartmentRecord> Compartments { get; } = new();

    internal ConcurrentDictionary<string, UserRecord> Users { get; } = new(StringComparer.Ordinal);

    internal ConcurrentDictionary<string, ApplicationRecord> Applications { get; } = new(StringComparer.Ordinal);

    internal ConcurrentDictionary<Permission, CatalogEntry> Catalog { get; } = new();

    internal ConcurrentDictionary<string, Role> Roles { get; } = new(StringComparer.Ordinal);

    internal ConcurrentDictionary<(string Subject, Compartment Compartment), MembershipEntry> Memberships { get; } = new();

    internal ConcurrentDictionary<string, Dictionary<string, Stamp>> Operators { get; } = new(StringComparer.Ordinal);

    internal ConcurrentDictionary<Compartment, OwnershipTransfer> Transfers { get; } = new();

    internal ConcurrentDictionary<Guid, Invitation> Invitations { get; } = new();

    internal ConcurrentDictionary<Guid, PendingAct> Acts { get; } = new();

    // The ownership of a compartment changes under this lock: its owner, its membership and roles, at once.
    internal object OwnershipLock { get; } = new();

    /// <summary>Forgets everything.</summary>
    public void Clear()
    {
        Compartments.Clear();
        Users.Clear();
        Applications.Clear();
        Catalog.Clear();
        Roles.Clear();
        Memberships.Clear();
        Operators.Clear();
        Transfers.Clear();
        Invitations.Clear();
        Acts.Clear();
    }

    internal static IReadOnlyCollection<string> Snapshot(Dictionary<string, Stamp> set)
    {
        lock (set)
            return set.Keys.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A membership: who granted it and when, and the roles with who granted each and when.</summary>
    internal sealed class MembershipEntry(Stamp granted)
    {
        public Stamp Granted { get; } = granted;

        public Dictionary<string, Stamp> Roles { get; } = new(StringComparer.Ordinal);
    }
}

internal sealed class InMemoryCompartmentStore(InMemoryRegistryData data) : ICompartmentStore
{
    public Task<CompartmentRecord?> GetAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Compartments.GetValueOrDefault(compartment));

    public Task<IReadOnlyList<CompartmentRecord>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CompartmentRecord>>(data.Compartments.Values.OrderBy(c => c.Compartment.Value, StringComparer.Ordinal).ToList());

    public Task SaveAsync(CompartmentRecord compartment, CancellationToken cancellationToken = default)
    {
        lock (data.OwnershipLock)
            data.Compartments.AddOrUpdate(compartment.Compartment, compartment with { Owner = null }, (_, existing) => compartment with { Owner = existing.Owner });
        return Task.CompletedTask;
    }

    public Task<bool> SeatOwnerAsync(Compartment compartment, string owner, Stamp granted, CancellationToken cancellationToken = default)
    {
        lock (data.OwnershipLock)
        {
            if (!data.Compartments.TryGetValue(compartment, out var record) || record.Owner is not null)
                return Task.FromResult(false);
            data.Compartments[compartment] = record with { Owner = owner };
            var entry = data.Memberships.GetOrAdd((owner, compartment), _ => new InMemoryRegistryData.MembershipEntry(granted));
            lock (entry.Roles)
                entry.Roles.TryAdd(RegistryRoles.Owner, granted);
            return Task.FromResult(true);
        }
    }

    public Task<OwnershipTransfer?> GetTransferAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Transfers.GetValueOrDefault(compartment));

    public Task SaveTransferAsync(OwnershipTransfer transfer, CancellationToken cancellationToken = default)
    {
        data.Transfers[transfer.Compartment] = transfer;
        return Task.CompletedTask;
    }

    public Task DeleteTransferAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        data.Transfers.TryRemove(compartment, out _);
        return Task.CompletedTask;
    }

    public Task<bool> TransferOwnershipAsync(OwnershipTransfer transfer, IReadOnlyCollection<string> dropped, Stamp granted, CancellationToken cancellationToken = default)
    {
        lock (data.OwnershipLock)
        {
            if (!data.Compartments.TryGetValue(transfer.Compartment, out var record) || record.Owner != transfer.From
                || !data.Memberships.TryGetValue((transfer.To, transfer.Compartment), out var incoming))
                return Task.FromResult(false);
            data.Compartments[transfer.Compartment] = record with { Owner = transfer.To };
            lock (incoming.Roles)
                incoming.Roles.TryAdd(RegistryRoles.Owner, granted);
            if (data.Memberships.TryGetValue((transfer.From, transfer.Compartment), out var outgoing))
                lock (outgoing.Roles)
                {
                    outgoing.Roles.Remove(RegistryRoles.Owner);
                    foreach (var role in dropped)
                        outgoing.Roles.Remove(role);
                }
            data.Transfers.TryRemove(transfer.Compartment, out _);
            return Task.FromResult(true);
        }
    }

    public Task<bool> RescueOwnershipAsync(Compartment compartment, string owner, Stamp granted, CancellationToken cancellationToken = default)
    {
        lock (data.OwnershipLock)
        {
            if (!data.Compartments.TryGetValue(compartment, out var record))
                return Task.FromResult(false);
            if (record.Owner is { } previous && previous != owner && data.Memberships.TryGetValue((previous, compartment), out var outgoing))
                lock (outgoing.Roles)
                    outgoing.Roles.Remove(RegistryRoles.Owner);
            data.Compartments[compartment] = record with { Owner = owner };
            var incoming = data.Memberships.GetOrAdd((owner, compartment), _ => new InMemoryRegistryData.MembershipEntry(granted));
            lock (incoming.Roles)
                incoming.Roles.TryAdd(RegistryRoles.Owner, granted);
            data.Transfers.TryRemove(compartment, out _);
            return Task.FromResult(true);
        }
    }
}

internal sealed class InMemoryUserStore(InMemoryRegistryData data) : IUserStore
{
    public Task<UserRecord?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Users.Values.FirstOrDefault(user => string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase)));

    public Task<UserRecord?> GetAsync(string subject, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Users.GetValueOrDefault(subject));

    public Task<IReadOnlyList<UserRecord>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<UserRecord>>(data.Users.Values.OrderBy(u => u.Subject, StringComparer.Ordinal).ToList());

    public Task SaveAsync(UserRecord user, CancellationToken cancellationToken = default)
    {
        data.Users[user.Subject] = user;
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryApplicationStore(InMemoryRegistryData data) : IApplicationStore
{
    public Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ApplicationRecord>>(data.Applications.Values.OrderBy(application => application.Code, StringComparer.Ordinal).ToList());

    public Task SaveAsync(ApplicationRecord application, CancellationToken cancellationToken = default)
    {
        data.Applications[application.Code] = application;
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryCatalogStore(InMemoryRegistryData data) : ICatalogStore
{
    public Task<IReadOnlyList<CatalogEntry>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CatalogEntry>>(data.Catalog.Values.OrderBy(e => e.Application, StringComparer.Ordinal).ThenBy(e => e.Module, StringComparer.Ordinal).ThenBy(e => e.Operation, StringComparer.Ordinal).ToList());

    public Task SaveAsync(IReadOnlyCollection<CatalogEntry> entries, CancellationToken cancellationToken = default)
    {
        // A recording never unsets what the installation hardened.
        foreach (var entry in entries)
            data.Catalog.AddOrUpdate(entry.Permission, entry with { HardenedSecondFactor = false }, (_, existing) => entry with { HardenedSecondFactor = existing.HardenedSecondFactor });
        return Task.CompletedTask;
    }

    public Task HardenAsync(IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken = default)
    {
        foreach (var permission in permissions)
            if (data.Catalog.TryGetValue(permission, out var entry))
                data.Catalog[permission] = entry with { HardenedSecondFactor = true };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> RetireAsync(IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken = default)
    {
        var retired = permissions.ToHashSet();
        var touched = new List<string>();
        foreach (var (name, role) in data.Roles)
        {
            if (!role.Permissions.Any(retired.Contains))
                continue;
            data.Roles[name] = role with { Permissions = role.Permissions.Where(permission => !retired.Contains(permission)).ToList() };
            touched.Add(name);
        }
        foreach (var permission in retired)
            data.Catalog.TryRemove(permission, out _);
        return Task.FromResult<IReadOnlyList<string>>(touched.Order(StringComparer.Ordinal).ToList());
    }
}

internal sealed class InMemoryRoleStore(InMemoryRegistryData data) : IRoleStore
{
    public Task<Role?> GetAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Roles.GetValueOrDefault(name));

    public Task<IReadOnlyList<Role>> ListAsync(RoleScope? scope = null, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Role>>(data.Roles.Values.Where(r => scope is null || r.Scope == scope).OrderBy(r => r.Name, StringComparer.Ordinal).ToList());

    public Task SaveAsync(Role role, CancellationToken cancellationToken = default)
    {
        data.Roles[role.Name] = role with { Permissions = role.Permissions.OrderBy(permission => permission.ToString(), StringComparer.Ordinal).ToList() };
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        data.Roles.TryRemove(name, out _);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryMembershipStore(InMemoryRegistryData data) : IMembershipStore
{
    public Task<bool> IsMemberAsync(string subject, Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Memberships.ContainsKey((subject, compartment)));

    public Task<IReadOnlyList<Membership>> ListByUserAsync(string subject, CancellationToken cancellationToken = default)
        => Task.FromResult(List(pair => pair.Key.Subject == subject));

    public Task<IReadOnlyList<Membership>> ListByCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(List(pair => pair.Key.Compartment == compartment));

    public Task<IReadOnlyList<Membership>> ListByRoleAsync(string role, CancellationToken cancellationToken = default)
        => Task.FromResult(List(pair => { lock (pair.Value.Roles) return pair.Value.Roles.ContainsKey(role); }));

    public Task AddAsync(string subject, Compartment compartment, Stamp granted, CancellationToken cancellationToken = default)
    {
        data.Memberships.TryAdd((subject, compartment), new InMemoryRegistryData.MembershipEntry(granted));
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string subject, Compartment compartment, CancellationToken cancellationToken = default)
    {
        data.Memberships.TryRemove((subject, compartment), out _);
        return Task.CompletedTask;
    }

    public Task AssignRoleAsync(string subject, Compartment compartment, string role, Stamp granted, CancellationToken cancellationToken = default)
    {
        if (data.Memberships.TryGetValue((subject, compartment), out var entry))
            lock (entry.Roles)
                entry.Roles.TryAdd(role, granted);
        return Task.CompletedTask;
    }

    public Task UnassignRoleAsync(string subject, Compartment compartment, string role, CancellationToken cancellationToken = default)
    {
        if (data.Memberships.TryGetValue((subject, compartment), out var entry))
            lock (entry.Roles)
                entry.Roles.Remove(role);
        return Task.CompletedTask;
    }

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        foreach (var key in data.Memberships.Keys.Where(k => k.Compartment == compartment).ToList())
            data.Memberships.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    private IReadOnlyList<Membership> List(Func<KeyValuePair<(string Subject, Compartment Compartment), InMemoryRegistryData.MembershipEntry>, bool> where)
        => data.Memberships
            .Where(where)
            .OrderBy(pair => pair.Key.Subject, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Compartment.Value, StringComparer.Ordinal)
            .Select(pair => new Membership(pair.Key.Subject, pair.Key.Compartment, InMemoryRegistryData.Snapshot(pair.Value.Roles), pair.Value.Granted))
            .ToList();
}

internal sealed class InMemoryOperatorStore(InMemoryRegistryData data) : IOperatorStore
{
    public Task<IReadOnlyList<string>> ListRolesAsync(string subject, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(data.Operators.TryGetValue(subject, out var set) ? [.. InMemoryRegistryData.Snapshot(set)] : []);

    public Task<IReadOnlyList<(string Subject, IReadOnlyCollection<string> Roles)>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<(string, IReadOnlyCollection<string>)>>(data.Operators
            .Where(pair => { lock (pair.Value) return pair.Value.Count > 0; })
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (pair.Key, InMemoryRegistryData.Snapshot(pair.Value)))
            .ToList());

    public Task<IReadOnlyList<string>> ListByRoleAsync(string role, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(data.Operators
            .Where(pair => { lock (pair.Value) return pair.Value.ContainsKey(role); })
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToList());

    public Task AssignAsync(string subject, string role, Stamp granted, CancellationToken cancellationToken = default)
    {
        var set = data.Operators.GetOrAdd(subject, _ => new Dictionary<string, Stamp>(StringComparer.Ordinal));
        lock (set)
            set.TryAdd(role, granted);
        return Task.CompletedTask;
    }

    public Task UnassignAsync(string subject, string role, CancellationToken cancellationToken = default)
    {
        if (data.Operators.TryGetValue(subject, out var set))
            lock (set)
                set.Remove(role);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryInvitationStore(InMemoryRegistryData data) : IInvitationStore
{
    public Task InsertAsync(Invitation invitation, CancellationToken cancellationToken = default)
    {
        data.Invitations[invitation.InvitationId] = invitation;
        return Task.CompletedTask;
    }

    public Task<Invitation?> GetAsync(Guid invitationId, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Invitations.GetValueOrDefault(invitationId));

    public Task<Invitation?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Invitations.Values.FirstOrDefault(invitation => invitation.TokenHash == tokenHash));

    public Task<IReadOnlyList<Invitation>> ListByCompartmentAsync(Compartment? compartment, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Invitation>>(data.Invitations.Values.Where(invitation => invitation.Compartment == compartment)
            .OrderByDescending(invitation => invitation.Issued.At).ToList());

    public Task<bool> RevokeAsync(Guid invitationId, Stamp revoked, CancellationToken cancellationToken = default)
    {
        lock (data.Invitations)
        {
            if (!data.Invitations.TryGetValue(invitationId, out var invitation) || invitation.AcceptedAt is not null || invitation.Revoked is not null)
                return Task.FromResult(false);
            data.Invitations[invitationId] = invitation with { Revoked = revoked };
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryAcceptAsync(string tokenHash, string subject, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        lock (data.Invitations)
        {
            var invitation = data.Invitations.Values.FirstOrDefault(candidate => candidate.TokenHash == tokenHash);
            if (invitation is null || !invitation.IsPendingAt(at))
                return Task.FromResult(false);
            data.Invitations[invitation.InvitationId] = invitation with { AcceptedAt = at, AcceptedBy = subject };
            return Task.FromResult(true);
        }
    }

    public Task<int> DeleteDeadBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        lock (data.Invitations)
        {
            var dead = data.Invitations.Values
                .Where(invitation => invitation.AcceptedAt is null && (invitation.ExpiresAt < before || invitation.Revoked?.At < before))
                .Select(invitation => invitation.InvitationId).ToList();
            foreach (var id in dead)
                data.Invitations.TryRemove(id, out _);
            return Task.FromResult(dead.Count);
        }
    }
}

internal sealed class InMemoryPendingActStore(InMemoryRegistryData data) : IPendingActStore
{
    public Task<bool> TryConsumeAsync(Guid actId, PendingActKind kind, string? subject, Actor proposedBy, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        lock (data.Acts)
        {
            if (!data.Acts.TryGetValue(actId, out var act) || act.Kind != kind || act.Subject != subject
                || act.Proposed.By != proposedBy || act.Validated is null || act.ConsumedAt is not null || now >= act.ExpiresAt)
                return Task.FromResult(false);
            data.Acts[actId] = act with { ConsumedAt = now };
            return Task.FromResult(true);
        }
    }

    public Task InsertAsync(PendingAct act, CancellationToken cancellationToken = default)
    {
        data.Acts[act.ActId] = act;
        return Task.CompletedTask;
    }

    public Task<PendingAct?> GetAsync(Guid actId, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Acts.GetValueOrDefault(actId));

    public Task<IReadOnlyList<PendingAct>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<PendingAct>>(data.Acts.Values.OrderByDescending(act => act.Proposed.At).ToList());

    public Task<int> DeleteInvitationsBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        lock (data.Acts)
        {
            var dead = data.Acts.Values.Where(act => act.Kind == PendingActKind.OperatorInvitation && act.ExpiresAt < before).Select(act => act.ActId).ToList();
            foreach (var id in dead)
                data.Acts.TryRemove(id, out _);
            return Task.FromResult(dead.Count);
        }
    }

    public Task<bool> MarkValidatedAsync(Guid actId, Stamp validated, CancellationToken cancellationToken = default)
        => Close(actId, act => act with { Validated = validated });

    public Task<bool> MarkRejectedAsync(Guid actId, Stamp rejected, CancellationToken cancellationToken = default)
        => Close(actId, act => act with { Rejected = rejected });

    private Task<bool> Close(Guid actId, Func<PendingAct, PendingAct> close)
    {
        lock (data.Acts)
        {
            if (!data.Acts.TryGetValue(actId, out var act) || act.Validated is not null || act.Rejected is not null)
                return Task.FromResult(false);
            data.Acts[actId] = close(act);
            return Task.FromResult(true);
        }
    }
}
