using Stellaegis.Primitives;

namespace Stellaegis.Registry;

/// <summary>
/// The base itself, an application like the others: the accounts, the issuer, Access, the registry, the messages. Its
/// operations are granted in it, <c>stellaegis:users.read</c>, and its routes are mounted under it,
/// <c>app.MapGroup("/api/admin").OfApplication(BaseApplication.Code)</c>.
/// </summary>
public static class BaseApplication
{
    /// <summary>The code of the base, <c>stellaegis</c>, which no other application takes.</summary>
    public const string Code = "stellaegis";

    /// <summary>
    /// What the installation declares for the base: the modules of the base its host mounts, and the platform roles of
    /// <see cref="PlatformRoles"/>. A host that wants other roles replaces them, <c>with { Roles = … }</c>.
    /// </summary>
    /// <param name="version">The version of the host of the base.</param>
    /// <param name="modules">The modules of the base, and of the base only: those of an application go in its own manifest.</param>
    /// <param name="roleNames">What people call the platform roles, by role name; in English when absent.</param>
    public static ApplicationManifest Manifest(string version, IEnumerable<ModuleDeclaration> modules, IReadOnlyDictionary<string, string>? roleNames = null)
    {
        var declared = Guard.NotNull(modules).ToList();
        return ApplicationManifest.Of(Code, "Stellaegis", version, declared) with { Roles = PlatformRoles.For(declared, roleNames) };
    }

    internal static Permission Permission(Operation operation) => Primitives.Permission.Of(Code, operation);
}

/// <summary>
/// The platform roles this package provides: five, each listing its operations one by one, so that an operation added
/// to the catalogue enters none of them by itself. None holds an operation meant for a machine — <c>grants.read</c>,
/// <c>grants.write</c>, <c>decisions.read</c>, <c>secrets.*</c>, <c>events.*</c>: <c>grants.write</c> writes rights into
/// Access without the registry, and so without a validation. None holds what an application does either.
/// </summary>
public static class PlatformRoles
{
    /// <summary>Everything the four others do, what cannot be undone, and every role to assign.</summary>
    public const string SuperAdmin = "super_admin";

    /// <summary>The accounts, the sessions, the operators, the acts to validate.</summary>
    public const string SecurityManager = "security_manager";

    /// <summary>The compartments, their owner, their members.</summary>
    public const string CompartmentManager = "compartment_manager";

    /// <summary>The roles and what they hold, the catalogue; the clients of the issuer, read.</summary>
    public const string ApplicationManager = "application_manager";

    /// <summary>Everything, read.</summary>
    public const string Support = "support";

    private static readonly string[] SecurityOperations =
    [
        "users.read", "users.create", "users.block", "users.recover", "security.read", "tokens.read", "tokens.revoke",
        "directory.read", "directory.deactivate", "operators.read", "operators.grant", "operators.revoke",
        "validations.decide", "roles.read", "catalog.read", "memberships.read", "compartments.read",
    ];

    private static readonly string[] CompartmentOperations =
    [
        "compartments.read", "compartments.create", "compartments.rename", "compartments.suspend",
        "memberships.read", "memberships.add", "memberships.remove", "memberships.grant", "memberships.revoke",
        "invitations.send", "invitations.cancel", "ownership.designate", "users.read", "directory.read", "roles.read",
    ];

    private static readonly string[] ApplicationOperations =
    [
        "roles.read", "roles.create", "roles.define", "roles.delete", "catalog.read", "clients.read", "scopes.read",
        "operators.read", "memberships.read",
    ];

    private static readonly string[] SupportOperations =
    [
        "users.read", "security.read", "tokens.read", "directory.read", "compartments.read", "memberships.read",
        "operators.read", "roles.read", "catalog.read", "clients.read", "scopes.read", "messaging.read",
    ];

    private static readonly string[] SuperAdminOnlyOperations =
    [
        "users.delete", "messaging.write", "clients.write", "clients.delete", "scopes.write", "scopes.delete",
        "compartments.terminate", "ownership.rescue",
    ];

    /// <summary>The operations of a role, whatever modules a host mounts.</summary>
    public static IReadOnlyList<string> OperationsOf(string role) => role switch
    {
        SuperAdmin => [.. SecurityOperations.Concat(CompartmentOperations).Concat(ApplicationOperations).Concat(SupportOperations).Concat(SuperAdminOnlyOperations).Distinct(StringComparer.Ordinal)],
        SecurityManager => SecurityOperations,
        CompartmentManager => CompartmentOperations,
        ApplicationManager => ApplicationOperations,
        Support => SupportOperations,
        _ => throw new ArgumentException($"'{role}' is not a platform role of this package.", nameof(role)),
    };

    /// <summary>
    /// The five roles over <paramref name="modules"/>: an operation of a module the host does not mount — a base without
    /// the messages, or without the issuer — is left out.
    /// </summary>
    /// <remarks>
    /// Nobody reaches higher than themselves: blocking a person takes being able to assign each of their roles. The security
    /// manager is given every platform role here but <see cref="SuperAdmin"/>, by name; a platform role an application or an
    /// administrator adds is the super administrator's to assign.
    /// </remarks>
    public static IReadOnlyList<RoleDeclaration> For(IEnumerable<ModuleDeclaration> modules, IReadOnlyDictionary<string, string>? names = null)
    {
        var declared = Guard.NotNull(modules).SelectMany(module => module.Operations)
            .DistinctBy(operation => operation.Identity, StringComparer.Ordinal)
            .ToDictionary(operation => operation.Identity, StringComparer.Ordinal);
        return
        [
            Role(SuperAdmin, "Super administrator", AssignableRoles.Every(CompartmentRoleSelector.All, allPlatform: true)),
            Role(SecurityManager, "Security manager", new AssignableRoles(CompartmentRoleSelector.All, false, [SecurityManager, CompartmentManager, ApplicationManager, Support])),
            Role(CompartmentManager, "Compartment manager", AssignableRoles.Every(CompartmentRoleSelector.All)),
            Role(ApplicationManager, "Application manager", null),
            Role(Support, "Support", null),
        ];

        RoleDeclaration Role(string name, string displayName, AssignableRoles? assignable)
            => new(name, RoleScope.Platform, RoleCategory.Administration, names?.GetValueOrDefault(name) ?? displayName,
                [.. OperationsOf(name).Where(declared.ContainsKey).Select(identity => declared[identity])], assignable);
    }
}
