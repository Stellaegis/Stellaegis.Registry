using Microsoft.Extensions.Logging;
using Stellaegis.Primitives;

namespace Stellaegis.Registry;

/// <summary>
/// Where the effective rights go: the decision point. The registry computes the rights of a subject in a space
/// after every change that touches them, and hands the snapshot to this port, synchronously, in the same operation —
/// deterministically, rather than through an event whose delivery would have to be made reliable. The host
/// implements it with the projection of <c>Stellaegis.Access</c>, whose methods have the same shape, or with an
/// HTTP client of a decision point apart. Without an implementation, <see cref="NullRightsSink"/> drops the
/// snapshots and warns once.
/// </summary>
public interface IRightsSink
{
    /// <summary>Replaces the compartments the person is admitted in; empty removes them all.</summary>
    Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the rights of a person in a compartment, each operation with whether it requires a second factor —
    /// sensitive in itself, as the catalogue says; empty removes them all.
    /// </summary>
    Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the rights of a person in the shared space — what makes them an operator of the platform —, each
    /// requiring a second factor: every operation of the shared space administers; empty removes them all.
    /// </summary>
    Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default);

    /// <summary>Removes every membership and every right granted in the compartment, once it is terminated or suspended.</summary>
    Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Removes every membership and every right of the person, in every space, once they are deactivated.</summary>
    Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default);
}

/// <summary>The compartments a person is admitted in, all of them, among several persons handed at once.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Compartments">The compartments; empty when they are admitted in none.</param>
public sealed record PersonMemberships(string Subject, IReadOnlyCollection<Compartment> Compartments);

/// <summary>The rights of a person in a compartment, all of them, among several persons handed at once.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Compartment">The compartment.</param>
/// <param name="Grants">The rights; empty when they hold none there.</param>
public sealed record PersonGrants(string Subject, Compartment Compartment, IReadOnlyCollection<PermissionGrant> Grants);

/// <summary>
/// A sink that takes the snapshots of several persons at once, <see cref="MaxPersons"/> at most: a change that touches thousands
/// of them, a role or a compartment that resumes, is written by hundreds rather than one by one. The host implements it with the projection of
/// <c>Stellaegis.Access</c> 7.1.0 or later, which takes several too, and declares two events on its bus: the
/// <c>PersonsChangedEvent</c> of Access, to everyone, and <see cref="PersonsRightsChangedEvent"/>. A sink that implements
/// <see cref="IRightsSink"/> alone receives them one by one.
/// </summary>
public interface IBatchRightsSink : IRightsSink
{
    /// <summary>The most snapshots handed at once.</summary>
    const int MaxPersons = 500;

    /// <summary>Replaces the compartments each person is admitted in, all or none; each person comes once.</summary>
    Task ReplaceMembershipsAsync(IReadOnlyCollection<PersonMemberships> snapshots, CancellationToken cancellationToken = default);

    /// <summary>Replaces the rights of each person in the compartment named, all or none; each person comes once per compartment.</summary>
    Task ReplaceUserGrantsAsync(IReadOnlyCollection<PersonGrants> snapshots, CancellationToken cancellationToken = default);
}

/// <summary>
/// A sink that suspends a compartment without removing what is projected in it: no one is admitted there until it resumes, and
/// what the registry projects meanwhile is kept. Suspending and resuming then cost the same whatever the number of members. The
/// host implements it with the projection of <c>Stellaegis.Access</c> 7.1.0 or later. With a sink that does not, a compartment
/// suspended is removed, and its members are projected again when it resumes.
/// </summary>
public interface ISuspendingRightsSink : IRightsSink
{
    /// <summary>Suspends the compartment; nothing when it is suspended.</summary>
    Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Lifts the suspension of the compartment; nothing when it is not suspended.</summary>
    Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the compartment is suspended there. The registry asks before it projects a right in a compartment it holds as
    /// suspended: one that was removed instead, by an earlier version, must receive nothing before it resumes.
    /// </summary>
    Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default);
}

/// <summary>The sink of a host without a decision point: drops every snapshot, and says so once.</summary>
public sealed class NullRightsSink(ILogger<NullRightsSink> logger) : IRightsSink
{
    private int _warned;

    /// <inheritdoc/>
    public Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default) => Drop();

    /// <inheritdoc/>
    public Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default) => Drop();

    /// <inheritdoc/>
    public Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default) => Drop();

    /// <inheritdoc/>
    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default) => Drop();

    /// <inheritdoc/>
    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default) => Drop();

    private Task Drop()
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
            logger.LogWarning("No rights sink is registered: the effective rights the registry computes go nowhere. Register one with AddStellaegisRightsSink<T>(), on the projection of Stellaegis.Access.");
        return Task.CompletedTask;
    }
}

/// <summary>A sink that keeps every call, for the tests of a host to read what the registry projected.</summary>
public sealed class RecordingRightsSink : IRightsSink
{
    private readonly List<RightsSinkCall> _calls = [];

    /// <summary>Every call, in order.</summary>
    public IReadOnlyList<RightsSinkCall> Calls
    {
        get
        {
            lock (_calls)
                return [.. _calls];
        }
    }

    /// <summary>The last call of a kind, or <see langword="null"/>.</summary>
    public RightsSinkCall? Last(RightsSinkCallKind kind) => Calls.LastOrDefault(call => call.Kind == kind);

    /// <summary>Forgets every call.</summary>
    public void Clear()
    {
        lock (_calls)
            _calls.Clear();
    }

    /// <inheritdoc/>
    public Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
        => Record(new RightsSinkCall(RightsSinkCallKind.ReplaceMemberships, subject, null, [.. compartments.Select(c => c.Value)]));

    /// <inheritdoc/>
    public Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
        => Record(RightsSinkCall.Of(RightsSinkCallKind.ReplaceUserGrants, subject, compartment, grants));

    /// <inheritdoc/>
    public Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
        => Record(RightsSinkCall.Of(RightsSinkCallKind.ReplaceAdminGrants, subject, null, grants));

    /// <inheritdoc/>
    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => Record(new RightsSinkCall(RightsSinkCallKind.RemoveCompartment, null, compartment, []));

    /// <inheritdoc/>
    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default)
        => Record(new RightsSinkCall(RightsSinkCallKind.RemoveSubject, subject, null, []));

    private Task Record(RightsSinkCall call)
    {
        lock (_calls)
            _calls.Add(call);
        return Task.CompletedTask;
    }
}

/// <summary>What a <see cref="RecordingRightsSink"/> received.</summary>
/// <param name="Kind">Which method.</param>
/// <param name="Subject">The subject, when the method names one.</param>
/// <param name="Compartment">The compartment, when the method names one.</param>
/// <param name="Values">The compartments or the permissions handed, as strings — <c>invoicing:documents.read</c> —, in the order given.</param>
/// <param name="SecondFactor">Of the permissions handed, those requiring a second factor, in the order given.</param>
public sealed record RightsSinkCall(RightsSinkCallKind Kind, string? Subject, Compartment? Compartment, IReadOnlyList<string> Values, IReadOnlyList<string>? SecondFactor = null)
{
    internal static RightsSinkCall Of(RightsSinkCallKind kind, string subject, Compartment? compartment, IReadOnlyCollection<PermissionGrant> grants)
        => new(kind, subject, compartment, [.. grants.Select(grant => grant.Permission.ToString())], [.. grants.Where(grant => grant.RequiresSecondFactor).Select(grant => grant.Permission.ToString())]);

    /// <summary>Two calls are equal when their kind, subject, compartment and values, in order, are.</summary>
    public bool Equals(RightsSinkCall? other)
        => other is not null && Kind == other.Kind && Subject == other.Subject && Compartment == other.Compartment && Values.SequenceEqual(other.Values, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, Subject, Compartment, Values.Count);

    /// <inheritdoc/>
    public override string ToString() => $"{Kind}({Subject}, {Compartment}, [{string.Join(", ", Values)}])";
}

/// <summary>The five methods of <see cref="IRightsSink"/>.</summary>
public enum RightsSinkCallKind
{
    /// <summary><see cref="IRightsSink.ReplaceMembershipsAsync"/>.</summary>
    ReplaceMemberships,

    /// <summary><see cref="IRightsSink.ReplaceUserGrantsAsync"/>.</summary>
    ReplaceUserGrants,

    /// <summary><see cref="IRightsSink.ReplaceAdminGrantsAsync"/>.</summary>
    ReplaceAdminGrants,

    /// <summary><see cref="IRightsSink.RemoveCompartmentAsync"/>.</summary>
    RemoveCompartment,

    /// <summary><see cref="IRightsSink.RemoveSubjectAsync"/>.</summary>
    RemoveSubject,
}

/// <summary>
/// Computes the effective rights and hands them to the sink. A person holds, in a compartment, the union of the
/// operations of their compartment roles there — if they are a member, the compartment is active and they are; on
/// the platform, the union of the operations of their platform roles — if they are active. Every change calls the
/// one of these that it touches; a role changed recomputes every holder.
/// </summary>
internal sealed class RightsProjector(
    IUserStore users,
    ICompartmentStore compartments,
    IRoleStore roles,
    ICatalogStore catalog,
    IMembershipStore memberships,
    IOperatorStore operators,
    IRightsSink sink,
    IEventPublisher publisher,
    TimeProvider time) : IRightsProjection
{
    /// <summary>The compartments the person is admitted in: those they are a member of and that count, none when deactivated.</summary>
    public async Task ProjectMembershipsAsync(string subject, CancellationToken ct)
    {
        var admitted = new List<Compartment>();
        if (await IsActiveAsync(subject, ct).ConfigureAwait(false))
        {
            foreach (var membership in await memberships.ListByUserAsync(subject, ct).ConfigureAwait(false))
            {
                var compartment = await compartments.GetAsync(membership.Compartment, ct).ConfigureAwait(false);
                if (await CountsAsync(compartment, ct).ConfigureAwait(false))
                    admitted.Add(membership.Compartment);
            }
        }
        await sink.ReplaceMembershipsAsync(subject, admitted, ct).ConfigureAwait(false);
    }

    /// <summary>The rights of the person in the compartment, and the event that says they changed.</summary>
    public async Task ProjectUserGrantsAsync(string subject, Compartment compartment, CancellationToken ct)
    {
        var permissions = new HashSet<Permission>();
        var record = await compartments.GetAsync(compartment, ct).ConfigureAwait(false);
        if (await CountsAsync(record, ct).ConfigureAwait(false) && await IsActiveAsync(subject, ct).ConfigureAwait(false))
        {
            var membership = (await memberships.ListByUserAsync(subject, ct).ConfigureAwait(false)).FirstOrDefault(m => m.Compartment == compartment);
            if (membership is not null)
                await UnionAsync(permissions, membership.Roles, ct).ConfigureAwait(false);
        }
        // The requirement of a second factor is the operation's, as the catalogue says, whichever role grants it.
        var sensitive = (await catalog.ListAsync(ct).ConfigureAwait(false)).Where(entry => entry.RequiresSecondFactor).Select(entry => entry.Permission).ToHashSet();
        await sink.ReplaceUserGrantsAsync(subject, compartment, Grants(permissions, sensitive.Contains), ct).ConfigureAwait(false);
        await publisher.PublishAsync(new RightsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = subject, Compartment = compartment }, ct).ConfigureAwait(false);
    }

    /// <summary>The rights of the person on the platform, and the event that says they changed.</summary>
    public async Task ProjectAdminGrantsAsync(string subject, CancellationToken ct)
    {
        var permissions = new HashSet<Permission>();
        if (await IsActiveAsync(subject, ct).ConfigureAwait(false))
            await UnionAsync(permissions, await operators.ListRolesAsync(subject, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        // Every operation of the shared space requires a second factor: there, every operation administers.
        await sink.ReplaceAdminGrantsAsync(subject, Grants(permissions, _ => true), ct).ConfigureAwait(false);
        await publisher.PublishAsync(new RightsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = subject, Compartment = null }, ct).ConfigureAwait(false);
    }

    /// <summary>Everything of the person: their memberships, their rights in each compartment, on the platform.</summary>
    public async Task ProjectSubjectAsync(string subject, CancellationToken ct)
    {
        await ProjectMembershipsAsync(subject, ct).ConfigureAwait(false);
        foreach (var membership in await memberships.ListByUserAsync(subject, ct).ConfigureAwait(false))
            await ProjectUserGrantsAsync(subject, membership.Compartment, ct).ConfigureAwait(false);
        await ProjectAdminGrantsAsync(subject, ct).ConfigureAwait(false);
    }

    /// <summary>Every holder of the role, in its scope.</summary>
    public async Task ProjectRoleHoldersAsync(Role role, CancellationToken ct)
    {
        if (role.Scope == RoleScope.Compartment)
        {
            var holders = await memberships.ListByRoleAsync(role.Name, ct).ConfigureAwait(false);
            await ProjectPersonsAsync(holders.Select(membership => (membership.Subject, membership.Compartment)), withMemberships: false, ct).ConfigureAwait(false);
        }
        else
        {
            foreach (var subject in await operators.ListByRoleAsync(role.Name, ct).ConfigureAwait(false))
                await ProjectAdminGrantsAsync(subject, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every holder of any of the roles, once each: a person who holds several is computed once per space.</summary>
    public async Task ProjectHoldersAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var (members, administrators) = await HoldersAsync(names, ct).ConfigureAwait(false);
        await ProjectPersonsAsync(members, withMemberships: false, ct).ConfigureAwait(false);
        foreach (var subject in administrators)
            await ProjectAdminGrantsAsync(subject, ct).ConfigureAwait(false);
    }

    /// <summary>Who holds each of the roles, anywhere, once each.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlySet<string>>> HoldersByRoleAsync(IEnumerable<string> names, CancellationToken ct)
    {
        var holders = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var (members, administrators) = await HoldersAsync([name], ct).ConfigureAwait(false);
            holders[name] = members.Select(member => member.Subject).Union(administrators, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        }
        return holders;
    }

    /// <inheritdoc/>
    public async Task<int> ProjectAllAsync(CancellationToken cancellationToken = default)
    {
        // The suspensions first, so that a right written in a suspended compartment never opens it.
        if (sink is ISuspendingRightsSink suspending)
        {
            foreach (var record in await compartments.ListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (record.Status == CompartmentStatus.Suspended)
                    await suspending.SuspendCompartmentAsync(record.Compartment, cancellationToken).ConfigureAwait(false);
                else if (record.Status == CompartmentStatus.Active)
                    await suspending.ResumeCompartmentAsync(record.Compartment, cancellationToken).ConfigureAwait(false);
            }
        }
        var all = await users.ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var user in all)
        {
            if (user.Status == UserStatus.Active)
                await ProjectSubjectAsync(user.Subject, cancellationToken).ConfigureAwait(false);
            else
                await RemoveSubjectAsync(user.Subject, cancellationToken).ConfigureAwait(false);
        }
        return all.Count;
    }

    private async Task<(HashSet<(string Subject, Compartment Compartment)> Members, HashSet<string> Administrators)> HoldersAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var members = new HashSet<(string, Compartment)>();
        var administrators = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            members.UnionWith((await memberships.ListByRoleAsync(name, ct).ConfigureAwait(false)).Select(membership => (membership.Subject, membership.Compartment)));
            administrators.UnionWith(await operators.ListByRoleAsync(name, ct).ConfigureAwait(false));
        }
        return (members, administrators);
    }

    /// <summary>Whether the sink closes a compartment without removing what it holds.</summary>
    public bool Suspends => sink is ISuspendingRightsSink;

    /// <summary>
    /// The compartment admits no one until it resumes, and keeps what is projected in it. Only a sink that suspends takes it, and
    /// before the registry records the suspension: what is projected in between counts in both states.
    /// </summary>
    public async Task SuspendCompartmentAsync(Compartment compartment, CancellationToken ct)
    {
        await ((ISuspendingRightsSink)sink).SuspendCompartmentAsync(compartment, ct).ConfigureAwait(false);
        await PublishMembersAsync(compartment, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The compartment resumes, once the registry has recorded it: its rights count again when the sink kept them, and every
    /// member is projected otherwise.
    /// </summary>
    public async Task ResumeCompartmentAsync(Compartment compartment, CancellationToken ct)
    {
        if (sink is ISuspendingRightsSink suspending && await suspending.IsCompartmentSuspendedAsync(compartment, ct).ConfigureAwait(false))
        {
            await suspending.ResumeCompartmentAsync(compartment, ct).ConfigureAwait(false);
            await PublishMembersAsync(compartment, ct).ConfigureAwait(false);
            return;
        }
        var members = await memberships.ListByCompartmentAsync(compartment, ct).ConfigureAwait(false);
        await ProjectPersonsAsync(members.Select(membership => (membership.Subject, compartment)), withMemberships: true, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The rights of each person in the compartment beside them, and the compartments they are admitted in when asked:
    /// read and handed some hundreds at a time. Each batch reads everything it stands on anew, the roles included: what
    /// another gesture changes meanwhile is overwritten by at most the batch under way.
    /// </summary>
    private async Task ProjectPersonsAsync(IEnumerable<(string Subject, Compartment Compartment)> persons, bool withMemberships, CancellationToken ct)
    {
        // By person: those of one person come in one batch, or in batches that follow.
        foreach (var batch in persons.OrderBy(person => person.Subject, StringComparer.Ordinal).Chunk(IBatchRightsSink.MaxPersons))
        {
            var subjects = batch.Select(person => person.Subject).Distinct(StringComparer.Ordinal).ToList();
            var held = (await memberships.ListByUsersAsync(subjects, ct).ConfigureAwait(false)).ToLookup(membership => membership.Subject, StringComparer.Ordinal);
            var active = (await users.ListAsync(subjects, ct).ConfigureAwait(false)).Where(user => user.Status == UserStatus.Active).Select(user => user.Subject).ToHashSet(StringComparer.Ordinal);
            var named = batch.Select(person => person.Compartment);
            if (withMemberships)
                named = named.Concat(held.SelectMany(group => group).Select(membership => membership.Compartment));
            var open = new HashSet<Compartment>();
            foreach (var record in await compartments.ListAsync(named.ToHashSet(), ct).ConfigureAwait(false))
            {
                if (await CountsAsync(record, ct).ConfigureAwait(false))
                    open.Add(record.Compartment);
            }
            var permissions = (await roles.ListAsync(RoleScope.Compartment, ct).ConfigureAwait(false)).ToDictionary(role => role.Name, role => role.Permissions, StringComparer.Ordinal);
            var sensitive = (await catalog.ListAsync(ct).ConfigureAwait(false)).Where(entry => entry.RequiresSecondFactor).Select(entry => entry.Permission).ToHashSet();

            if (withMemberships)
            {
                await SendAsync([.. subjects.Select(subject => new PersonMemberships(subject,
                    active.Contains(subject) ? [.. held[subject].Select(membership => membership.Compartment).Where(open.Contains)] : []))], ct).ConfigureAwait(false);
            }

            // Thousands of holders share a few sets of roles: the rights of each set are computed once.
            var bySet = new Dictionary<string, IReadOnlyCollection<PermissionGrant>>(StringComparer.Ordinal);
            var grants = new List<PersonGrants>(batch.Length);
            foreach (var (subject, compartment) in batch)
            {
                var names = active.Contains(subject) && open.Contains(compartment)
                    ? held[subject].FirstOrDefault(membership => membership.Compartment == compartment)?.Roles ?? []
                    : [];
                var key = string.Join(' ', names.Order(StringComparer.Ordinal));   // a role name holds no space
                if (!bySet.TryGetValue(key, out var rights))
                    bySet[key] = rights = Grants([.. names.SelectMany(name => permissions.TryGetValue(name, out var of) ? of : [])], sensitive.Contains);
                grants.Add(new PersonGrants(subject, compartment, rights));
            }
            await SendAsync(grants, ct).ConfigureAwait(false);
            await PublishChangedAsync(batch, ct).ConfigureAwait(false);
        }
    }

    private async Task SendAsync(List<PersonMemberships> snapshots, CancellationToken ct)
    {
        if (sink is IBatchRightsSink several)
        {
            await several.ReplaceMembershipsAsync(snapshots, ct).ConfigureAwait(false);
            return;
        }
        foreach (var snapshot in snapshots)
            await sink.ReplaceMembershipsAsync(snapshot.Subject, snapshot.Compartments, ct).ConfigureAwait(false);
    }

    private async Task SendAsync(List<PersonGrants> snapshots, CancellationToken ct)
    {
        if (sink is IBatchRightsSink several)
        {
            await several.ReplaceUserGrantsAsync(snapshots, ct).ConfigureAwait(false);
            return;
        }
        foreach (var snapshot in snapshots)
            await sink.ReplaceUserGrantsAsync(snapshot.Subject, snapshot.Compartment, snapshot.Grants, ct).ConfigureAwait(false);
    }

    // An event a person would overflow the queue of a bus, and take with it those the caches of decisions wait for.
    private async Task PublishChangedAsync(IEnumerable<(string Subject, Compartment Compartment)> persons, CancellationToken ct)
    {
        if (sink is IBatchRightsSink)
        {
            foreach (var some in persons.Select(person => person.Subject).Distinct(StringComparer.Ordinal).Chunk(PersonsRightsChangedEvent.MaxSubjects))
                await publisher.PublishAsync(new PersonsRightsChangedEvent { OccurredAt = time.GetUtcNow(), Subjects = some }, ct).ConfigureAwait(false);
            return;
        }
        foreach (var (subject, compartment) in persons)
            await publisher.PublishAsync(new RightsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = subject, Compartment = compartment }, ct).ConfigureAwait(false);
    }

    /// <summary>The compartment is suspended or terminated: nothing granted in it any more.</summary>
    public async Task RemoveCompartmentAsync(Compartment compartment, CancellationToken ct)
    {
        await sink.RemoveCompartmentAsync(compartment, ct).ConfigureAwait(false);
        await PublishMembersAsync(compartment, ct).ConfigureAwait(false);
    }

    private async Task PublishMembersAsync(Compartment compartment, CancellationToken ct)
    {
        var members = await memberships.ListByCompartmentAsync(compartment, ct).ConfigureAwait(false);
        await PublishChangedAsync(members.Select(membership => (membership.Subject, compartment)), ct).ConfigureAwait(false);
    }

    /// <summary>The person is deactivated: nothing granted to them any more, anywhere.</summary>
    public async Task RemoveSubjectAsync(string subject, CancellationToken ct)
    {
        await sink.RemoveSubjectAsync(subject, ct).ConfigureAwait(false);
        await publisher.PublishAsync(new RightsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = subject, Compartment = null }, ct).ConfigureAwait(false);
    }

    // What a compartment suspended at the sink receives counts once it resumes, and opens nothing before.
    private async Task<bool> CountsAsync(CompartmentRecord? record, CancellationToken ct) => record?.Status switch
    {
        CompartmentStatus.Active => true,
        CompartmentStatus.Suspended => sink is ISuspendingRightsSink suspending && await suspending.IsCompartmentSuspendedAsync(record.Compartment, ct).ConfigureAwait(false),
        _ => false,
    };

    private async Task<bool> IsActiveAsync(string subject, CancellationToken ct)
        => await users.GetAsync(subject, ct).ConfigureAwait(false) is { Status: UserStatus.Active };

    private static List<PermissionGrant> Grants(HashSet<Permission> permissions, Func<Permission, bool> requiresSecondFactor)
        => [.. permissions.OrderBy(permission => permission.ToString(), StringComparer.Ordinal).Select(permission => new PermissionGrant(permission, requiresSecondFactor(permission)))];

    private async Task UnionAsync(HashSet<Permission> permissions, IEnumerable<string> roleNames, CancellationToken ct)
    {
        foreach (var name in roleNames)
        {
            var role = await roles.GetAsync(name, ct).ConfigureAwait(false);
            if (role is not null)
                permissions.UnionWith(role.Permissions);
        }
    }
}
