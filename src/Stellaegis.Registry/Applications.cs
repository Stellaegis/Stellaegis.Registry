using Stellaegis.Primitives;

namespace Stellaegis.Registry;

/// <summary>An application recorded on the base.</summary>
/// <param name="Code">Its code, in every right it gives.</param>
/// <param name="Names">What people call it, by language.</param>
/// <param name="Version">The version installed.</param>
/// <param name="Audit">Who installed it first, and who last changed it, and when.</param>
public sealed record ApplicationRecord(string Code, IReadOnlyDictionary<string, string> Names, string Version, Audit Audit);

/// <summary>What installing a manifest changes, for the installation to show before it applies it.</summary>
/// <param name="Application">The code of the application.</param>
/// <param name="From">The version in place, or <see langword="null"/> for a first installation.</param>
/// <param name="To">The version of the manifest.</param>
public sealed record ApplicationChange(string Application, string? From, string To)
{
    /// <summary>The operations added to the catalogue.</summary>
    public IReadOnlyList<string> AddedOperations { get; init; } = [];

    /// <summary>The operations it no longer declares: they leave the catalogue, and every role that holds them.</summary>
    public IReadOnlyList<string> RemovedOperations { get; init; } = [];

    /// <summary>The operations whose module, kind or second factor changes.</summary>
    public IReadOnlyList<string> ChangedOperations { get; init; } = [];

    /// <summary>The roles created.</summary>
    public IReadOnlyList<string> AddedRoles { get; init; } = [];

    /// <summary>The roles whose holders see their rights change: those it defines again, the owner's, and those made by hand that lose an operation or whose operation changes.</summary>
    public IReadOnlyList<string> ChangedRoles { get; init; } = [];

    /// <summary>The roles it no longer declares: they stay with their holders, and an administrator may delete them.</summary>
    public IReadOnlyList<string> ReleasedRoles { get; init; } = [];

    /// <summary>How many people hold a role of <see cref="ChangedRoles"/>.</summary>
    public int People { get; init; }

    /// <summary>How many people hold each role of <see cref="ChangedRoles"/> and of <see cref="ReleasedRoles"/>; one who holds it in several compartments counts once.</summary>
    public IReadOnlyDictionary<string, int> Holders { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// What each role loses, for those that lose something, held by someone or not: an operation no longer declared, one its
    /// new definition leaves out, one an administrator had added to a declared role by hand — another application's included.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Permission>> LostPermissions { get; init; } = new Dictionary<string, IReadOnlyList<Permission>>();

    /// <summary>
    /// Whether a role that someone holds loses an operation: what an installation asks about before it applies the manifest.
    /// Says nothing of a list of assignable roles that shrinks, which <see cref="ChangedRoles"/> reports.
    /// </summary>
    public bool TakesRights => LostPermissions.Keys.Any(role => Holders.GetValueOrDefault(role) > 0);

    /// <summary>Whether what people call it changes.</summary>
    public bool Renamed { get; init; }

    /// <summary>Whether the manifest is already in place.</summary>
    public bool IsEmpty => From == To && !Renamed && AddedOperations.Count + RemovedOperations.Count + ChangedOperations.Count
        + AddedRoles.Count + ChangedRoles.Count + ReleasedRoles.Count == 0;
}

/// <summary>The applications. An adapter implements it, on the table <c>reg.applications</c>.</summary>
public interface IApplicationStore
{
    /// <summary>Every application, by code.</summary>
    Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Inserts the application, or replaces its names, its version and its last change.</summary>
    Task SaveAsync(ApplicationRecord application, CancellationToken cancellationToken = default);
}

/// <summary>
/// The applications that share the base. Each declares what it is (<see cref="ApplicationManifest"/>) and the installation
/// records it: its operations in the catalogue, its roles, what it gives the owner of a compartment. An application reaches
/// its own only: another's operations and roles are left as they are, and two applications that mount the same module hold
/// its operations apart.
/// </summary>
public interface IApplications
{
    /// <summary>What <see cref="InstallAsync"/> would change, or why it would refuse; writes nothing.</summary>
    Task<Result<ApplicationChange>> CompareAsync(ApplicationManifest manifest, bool allowOlder = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the manifest, and recomputes the rights of whoever a change reaches. Applied again, it changes nothing. An act
    /// of the installation, a job (<see cref="RegistryErrors.CatalogInstallationOnly"/>).
    /// </summary>
    /// <param name="manifest">What the application declares.</param>
    /// <param name="actor">The installation.</param>
    /// <param name="allowOlder">Whether a version older than the one in place is taken, on an explicit demand; refused otherwise (<see cref="RegistryErrors.ManifestOlder"/>).</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <remarks>
    /// Its writes are not one transaction. Interrupted, it is run again; <see cref="IRightsProjection.ProjectAllAsync"/> then
    /// gives the decision point what the interruption kept from it.
    /// </remarks>
    Task<Result<ApplicationChange>> InstallAsync(ApplicationManifest manifest, Actor actor, bool allowOlder = false, CancellationToken cancellationToken = default);

    /// <summary>Every application, by code.</summary>
    Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default);
}

/// <summary>The whole of the rights, handed again to the decision point.</summary>
public interface IRightsProjection
{
    /// <summary>
    /// Computes the rights of every user and hands them to the <see cref="IRightsSink"/>: for a decision point that starts
    /// empty, or was restored — Access 7.0.0 removes the rights its tables held —, and at the end of an installation. Answers
    /// how many users.
    /// </summary>
    Task<int> ProjectAllAsync(CancellationToken cancellationToken = default);
}

internal sealed class Applications(
    IApplicationStore store,
    ICatalogStore catalog,
    IRoleStore roles,
    Roles roleService,
    RightsProjector projector,
    IEventPublisher publisher,
    TimeProvider time) : IApplications
{
    // What an installation writes, worked out before the first write: a refusal leaves everything in place.
    private sealed record Plan(
        ApplicationRecord? Current, ApplicationChange Change, IReadOnlyList<CatalogEntry> Entries, IReadOnlyList<Permission> Retired,
        IReadOnlyList<(string Name, RoleScope Scope, RoleDefinition Definition, Role? Existing)> Declared, IReadOnlyList<Role> Released,
        IReadOnlyList<Permission>? Owner, Role? ExistingOwner);

    public Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default) => store.ListAsync(cancellationToken);

    public async Task<Result<ApplicationChange>> CompareAsync(ApplicationManifest manifest, bool allowOlder = false, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(manifest, allowOlder, cancellationToken).ConfigureAwait(false);
        return plan.IsSuccess ? Result.Success(plan.Value.Change) : Result.Failure<ApplicationChange>(plan.Error!);
    }

    public async Task<Result<ApplicationChange>> InstallAsync(ApplicationManifest manifest, Actor actor, bool allowOlder = false, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        if (!AssignmentRules.IsJob(actor))
            return Result.Failure<ApplicationChange>(RegistryErrors.CatalogInstallationOnly());
        var planned = await PlanAsync(manifest, allowOlder, cancellationToken).ConfigureAwait(false);
        if (planned.IsFailure)
            return Result.Failure<ApplicationChange>(planned.Error!);
        var plan = planned.Value;
        if (plan.Change.IsEmpty)
            return Result.Success(plan.Change);

        var now = time.GetUtcNow();
        await store.SaveAsync(new ApplicationRecord(manifest.Code, manifest.Names, manifest.Version,
            plan.Current?.Audit.ModifiedBy(actor, now) ?? Audit.CreatedBy(actor, now)), cancellationToken).ConfigureAwait(false);
        await catalog.SaveAsync(plan.Entries, cancellationToken).ConfigureAwait(false);

        // Two passes: a role may name in its assignable list one declared after it, which the store refuses until that one
        // exists. The first writes each with the names that exist already; the second, the full lists.
        var known = (await roles.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(role => role.Name).ToHashSet(StringComparer.Ordinal);
        var written = plan.Declared
            .Select(declared => Roles.Build(declared.Name, declared.Scope, declared.Definition, declared: true,
                declared.Existing?.Audit.ModifiedBy(actor, now) ?? Audit.CreatedBy(actor, now), manifest.Code))
            .ToList();
        foreach (var role in written)
        {
            known.Add(role.Name);
            await roles.SaveAsync(role with { Assignable = role.Assignable with { Roles = role.Assignable.Roles.Where(known.Contains).ToList() } }, cancellationToken).ConfigureAwait(false);
        }
        foreach (var role in written.Where(role => role.Assignable.Roles.Count > 0))
            await roles.SaveAsync(role, cancellationToken).ConfigureAwait(false);

        // The role of the owner is every application's: this one replaces its own operations there, and no other's.
        if (plan.Owner is { } permissions)
        {
            var owner = plan.ExistingOwner is { } existing
                ? existing with { Permissions = permissions, Audit = existing.Audit.ModifiedBy(actor, now) }
                : Roles.Build(RegistryRoles.Owner, RoleScope.Compartment, RegistryRoles.OwnerDefinition(null) with { Permissions = permissions }, declared: true, Audit.CreatedBy(actor, now), application: null);
            await roles.SaveAsync(owner, cancellationToken).ConfigureAwait(false);
            written.Add(owner);
        }
        foreach (var role in plan.Released)
        {
            var released = role with { Declared = false, Audit = role.Audit.ModifiedBy(actor, now) };
            await roles.SaveAsync(released, cancellationToken).ConfigureAwait(false);
            written.Add(released);
        }
        if (plan.Retired.Count > 0)
            await catalog.RetireAsync(plan.Retired, cancellationToken).ConfigureAwait(false);

        await projector.ProjectHoldersAsync(plan.Change.ChangedRoles, cancellationToken).ConfigureAwait(false);
        foreach (var name in written.Select(role => role.Name).Union(plan.Change.ChangedRoles, StringComparer.Ordinal))
            await publisher.PublishAsync(new RoleChangedEvent { OccurredAt = now, Role = name, Exists = true, By = actor }, cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new ApplicationInstalledEvent { OccurredAt = now, Application = manifest.Code, Version = manifest.Version, By = actor }, cancellationToken).ConfigureAwait(false);
        return Result.Success(plan.Change);
    }

    private async Task<Result<Plan>> PlanAsync(ApplicationManifest manifest, bool allowOlder, CancellationToken cancellationToken)
    {
        Guard.NotNull(manifest);
        if (manifest.FindError() is { } error)
            return Result.Failure<Plan>(RegistryErrors.ManifestInvalid(error));
        var current = (await store.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(application => application.Code == manifest.Code);
        if (!allowOlder && current is not null && ApplicationVersion.TryParse(current.Version, out var inPlace)
            && ApplicationVersion.TryParse(manifest.Version, out var proposed) && proposed.CompareTo(inPlace) < 0)
            return Result.Failure<Plan>(RegistryErrors.ManifestOlder(manifest.Code, manifest.Version, current.Version));

        // The catalogue of the application, and of it alone.
        var entries = manifest.Modules
            .SelectMany(module => module.Operations.Select(operation => new CatalogEntry(manifest.Code, module.Name, operation.Identity, operation.Kind, operation.RequiresSecondFactor)))
            .ToList();
        var before = (await catalog.ListAsync(cancellationToken).ConfigureAwait(false)).Where(entry => entry.Application == manifest.Code)
            .ToDictionary(entry => entry.Operation, StringComparer.Ordinal);
        var after = entries.ToDictionary(entry => entry.Operation, StringComparer.Ordinal);
        var retired = before.Values.Where(entry => !after.ContainsKey(entry.Operation)).Select(entry => entry.Permission).ToList();
        var changed = entries.Where(entry => before.TryGetValue(entry.Operation, out var known)
            && known != entry with { HardenedSecondFactor = known.HardenedSecondFactor }).ToList();

        // Its roles.
        var all = (await roles.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).ToDictionary(role => role.Name, StringComparer.Ordinal);
        var declaring = manifest.Roles.ToDictionary(role => manifest.RoleNameOf(role.Name), role => role.Scope, StringComparer.Ordinal);
        var declared = new List<(string Name, RoleScope Scope, RoleDefinition Definition, Role? Existing)>();
        foreach (var role in manifest.Roles)
        {
            var name = manifest.RoleNameOf(role.Name);
            var existing = all.GetValueOrDefault(name);
            // Made by hand, or another's: never taken over.
            if (existing is not null && existing.Application != manifest.Code)
                return Result.Failure<Plan>(RegistryErrors.RoleNotDeclared(name));
            if (existing is not null && existing.Scope != role.Scope)
                return Result.Failure<Plan>(RegistryErrors.RoleScopeMismatch(name, existing.Scope));
            var definition = Roles.Normalize(name, role.Scope, new RoleDefinition(role.Category, role.DisplayName,
                role.Operations.Select(operation => Permission.Of(manifest.Code, operation)).ToList(),
                role.Assignable is { } assignable ? assignable with { Roles = assignable.Roles.Select(manifest.RoleNameOf).ToList() } : null));
            if (await roleService.ValidateAssignableAsync(name, role.Scope, definition.Assignable!, declaring, cancellationToken).ConfigureAwait(false) is { } invalid)
                return Result.Failure<Plan>(invalid);
            if (existing is not { Declared: true } || !Roles.Same(existing, definition))
                declared.Add((name, role.Scope, definition, existing));
        }
        var released = all.Values.Where(role => role.Declared && role.Application == manifest.Code && !declaring.ContainsKey(role.Name))
            .OrderBy(role => role.Name, StringComparer.Ordinal).ToList();

        var owner = all.GetValueOrDefault(RegistryRoles.Owner);
        var given = manifest.Owner.Select(operation => Permission.Of(manifest.Code, operation)).Distinct().ToList();
        var ownerChanges = !given.ToHashSet().SetEquals((owner?.Permissions ?? []).Where(permission => permission.Application == manifest.Code));

        // Whoever holds a role redefined, a role that loses an operation, or one whose operation starts or stops requiring a
        // second factor.
        var shaken = retired.Concat(changed
            .Where(entry => before[entry.Operation].RequiresSecondFactor != (entry.DeclaredSecondFactor || before[entry.Operation].HardenedSecondFactor))
            .Select(entry => entry.Permission)).ToHashSet();
        var touched = declared.Where(role => role.Existing is not null).Select(role => role.Name)
            .Concat(ownerChanges && owner is not null ? [RegistryRoles.Owner] : [])
            .Concat(all.Values.Where(role => role.Permissions.Any(shaken.Contains)).Select(role => role.Name))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        // What each of them holds next, against what it holds now.
        IReadOnlyList<Permission>? ownerNext = ownerChanges ? [.. (owner?.Permissions ?? []).Where(permission => permission.Application != manifest.Code), .. given] : null;
        var redefined = declared.ToDictionary(role => role.Name, role => role.Definition.Permissions, StringComparer.Ordinal);
        if (ownerNext is not null)
            redefined[RegistryRoles.Owner] = ownerNext;
        var gone = retired.ToHashSet();
        var lost = new Dictionary<string, IReadOnlyList<Permission>>(StringComparer.Ordinal);
        foreach (var name in touched)
        {
            var next = redefined.GetValueOrDefault(name, all[name].Permissions).ToHashSet();
            var less = all[name].Permissions.Where(permission => gone.Contains(permission) || !next.Contains(permission))
                .OrderBy(permission => permission.ToString(), StringComparer.Ordinal).ToList();
            if (less.Count > 0)
                lost[name] = less;
        }
        var holders = await projector.HoldersByRoleAsync(touched.Union(released.Select(role => role.Name), StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);

        var change = new ApplicationChange(manifest.Code, current?.Version, manifest.Version)
        {
            AddedOperations = [.. after.Keys.Where(operation => !before.ContainsKey(operation)).Order(StringComparer.Ordinal)],
            RemovedOperations = [.. retired.Select(permission => permission.Operation).Order(StringComparer.Ordinal)],
            ChangedOperations = [.. changed.Select(entry => entry.Operation).Order(StringComparer.Ordinal)],
            AddedRoles = [.. declared.Where(role => role.Existing is null).Select(role => role.Name)
                .Concat(ownerChanges && owner is null ? [RegistryRoles.Owner] : []).Order(StringComparer.Ordinal)],
            ChangedRoles = touched,
            ReleasedRoles = [.. released.Select(role => role.Name)],
            People = touched.SelectMany(name => holders[name]).Distinct(StringComparer.Ordinal).Count(),
            Holders = holders.ToDictionary(role => role.Key, role => role.Value.Count, StringComparer.Ordinal),
            LostPermissions = lost,
            Renamed = current is not null && !(current.Names.Count == manifest.Names.Count && manifest.Names.All(name => current.Names.TryGetValue(name.Key, out var called) && called == name.Value)),
        };
        return Result.Success(new Plan(current, change, entries, retired, declared, released, ownerNext, owner));
    }
}
