using Stellaegis.Primitives;

namespace Stellaegis.Registry.AspNetCore;

/// <summary>A compartment, as the administration routes answer it.</summary>
/// <param name="Compartment">Its name.</param>
/// <param name="DisplayName">What people call it.</param>
/// <param name="Status">Its state: <c>active</c>, <c>suspended</c> or <c>terminated</c>.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="CreatedBy">Who created it.</param>
/// <param name="ModifiedAt">When it was last changed.</param>
/// <param name="ModifiedBy">Who last changed it.</param>
/// <param name="Owner">The subject of its owner, or <see langword="null"/> while none was seated.</param>
public sealed record CompartmentSummary(string Compartment, string DisplayName, string Status, DateTimeOffset CreatedAt, string CreatedBy, DateTimeOffset ModifiedAt, string ModifiedBy, string? Owner)
{
    internal static CompartmentSummary Of(CompartmentRecord record)
        => new(record.Compartment.Value, record.DisplayName, Statuses.Of(record.Status),
            record.Audit.Created.At, record.Audit.Created.By.Value, record.Audit.Modified.At, record.Audit.Modified.By.Value, record.Owner);
}

/// <summary>The body of the creation of a compartment.</summary>
/// <param name="Compartment">Its name, in the grammar of a compartment.</param>
/// <param name="DisplayName">What people call it.</param>
/// <param name="Owner">The subject of its first owner, seated with it; none when absent, for a later designation.</param>
public sealed record CreateCompartmentRequest(string Compartment, string DisplayName, string? Owner = null);

/// <summary>A transfer of ownership waiting for its recipient, as the routes answer it.</summary>
/// <param name="Compartment">The compartment.</param>
/// <param name="From">The owner who proposed it.</param>
/// <param name="To">The member who would become the owner.</param>
/// <param name="Kept">The roles the outgoing owner keeps.</param>
/// <param name="ProposedAt">When it was proposed.</param>
/// <param name="ExpiresAt">When it lapses, unanswered.</param>
public sealed record TransferSummary(string Compartment, string From, string To, string[] Kept, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt)
{
    internal static TransferSummary Of(OwnershipTransfer transfer)
        => new(transfer.Compartment.Value, transfer.From, transfer.To, transfer.Kept.ToArray(), transfer.Proposed.At, transfer.ExpiresAt);
}

/// <summary>An application that shares the base, as the routes answer it.</summary>
/// <param name="Application">Its code, in every right it gives.</param>
/// <param name="Names">What people call it, by language.</param>
/// <param name="Version">The version installed.</param>
/// <param name="ModifiedAt">When its manifest was last installed with a change.</param>
public sealed record ApplicationSummary(string Application, IReadOnlyDictionary<string, string> Names, string Version, DateTimeOffset ModifiedAt)
{
    internal static ApplicationSummary Of(ApplicationRecord record) => new(record.Code, record.Names, record.Version, record.Audit.Modified.At);
}

/// <summary>An operation in an application, as the routes read and write it: what a role holds.</summary>
/// <param name="Application">The code of the application, <c>invoicing</c>.</param>
/// <param name="Operation">The identity of the operation, <c>documents.read</c>.</param>
public sealed record PermissionBody(string Application, string Operation)
{
    internal static PermissionBody Of(Permission permission) => new(permission.Application, permission.Operation);

    internal static bool TryRead(PermissionBody?[] bodies, out List<Permission> permissions)
    {
        permissions = [];
        foreach (var body in bodies)
        {
            if (!Permission.TryOf(body?.Application, body?.Operation, out var permission))
                return false;
            permissions.Add(permission);
        }
        return true;
    }
}

/// <summary>What an act proposes a role to be, for whoever validates it to read.</summary>
/// <param name="Scope">Where it is held: <c>compartment</c> or <c>platform</c>.</param>
/// <param name="Category">What it is for: <c>administration</c> or <c>business</c>.</param>
/// <param name="DisplayName">What people would call it.</param>
/// <param name="Operations">The operations it would hold.</param>
/// <param name="Assignable">The roles it would let its holder assign.</param>
public sealed record ProposedRole(string Scope, string Category, string DisplayName, PermissionBody[] Operations, AssignableRolesBody Assignable);

/// <summary>What an act proposes an operator to be invited with.</summary>
/// <param name="Email">The address invited.</param>
/// <param name="Roles">The platform roles it gives.</param>
/// <param name="Delivery"><c>email</c>, or <c>hand</c>: its author collects the link once it is validated.</param>
public sealed record ProposedInvitation(string Email, string[] Roles, string Delivery);

/// <summary>An act waiting for its validation, or closed, as the routes answer it.</summary>
/// <param name="ActId">Its identity, to validate or reject it by.</param>
/// <param name="Kind"><c>platform_role</c>, <c>role_definition</c>, <c>ownership_rescue</c>, <c>hand_delivery</c> or <c>operator_invitation</c>.</param>
/// <param name="Subject">The user it concerns, or <see langword="null"/>.</param>
/// <param name="Role">The role it assigns or defines, or <see langword="null"/>.</param>
/// <param name="Compartment">The compartment it rescues, or <see langword="null"/>.</param>
/// <param name="ProposedAt">When it was proposed.</param>
/// <param name="ProposedBy">Its author.</param>
/// <param name="ExpiresAt">When it lapses, unvalidated.</param>
/// <param name="ValidatedBy">Who validated it, or <see langword="null"/>.</param>
/// <param name="RejectedBy">Who rejected it, or <see langword="null"/>.</param>
/// <param name="ConsumedAt">When its author spent it once validated, or <see langword="null"/>.</param>
/// <param name="Definition">The role it proposes, or <see langword="null"/>.</param>
/// <param name="Invitation">The invitation it proposes, or <see langword="null"/>.</param>
/// <param name="MayValidateAlone">
/// Whether the caller, its author, may validate it themselves once signed in again, nobody else being able to
/// (<see cref="IValidations.MayValidateAloneAsync"/>); <see langword="null"/> when the route does not say: the list alone does.
/// </param>
public sealed record PendingActSummary(
    Guid ActId, string Kind, string? Subject, string? Role, string? Compartment, DateTimeOffset ProposedAt, string ProposedBy,
    DateTimeOffset ExpiresAt, string? ValidatedBy, string? RejectedBy, DateTimeOffset? ConsumedAt, ProposedRole? Definition, ProposedInvitation? Invitation,
    bool? MayValidateAlone = null)
{
    internal static PendingActSummary Of(PendingAct act)
        => new(act.ActId, act.Kind switch
            {
                PendingActKind.PlatformRole => "platform_role",
                PendingActKind.RoleDefinition => "role_definition",
                PendingActKind.OwnershipRescue => "ownership_rescue",
                PendingActKind.OperatorInvitation => "operator_invitation",
                _ => "hand_delivery",
            }, act.Subject, act.Role, act.Compartment?.Value, act.Proposed.At, act.Proposed.By.Value, act.ExpiresAt,
            act.Validated?.By.Value, act.Rejected?.By.Value, act.ConsumedAt,
            act.Definition is { } definition
                ? new ProposedRole(Statuses.Of(act.Scope!.Value), Statuses.Of(definition.Category), definition.DisplayName,
                    definition.Permissions.Select(PermissionBody.Of).ToArray(), AssignableRolesBody.Of(definition.Assignable ?? AssignableRoles.None))
                : null,
            act.Invitation is { } invitation
                ? new ProposedInvitation(invitation.Email, invitation.Roles.ToArray(), invitation.Delivery.ToString().ToLowerInvariant())
                : null);
}

/// <summary>The body of a proposal of transfer.</summary>
/// <param name="To">The subject of the member who would become the owner.</param>
/// <param name="Keep">The roles the outgoing owner keeps; every role they hold when absent.</param>
public sealed record ProposeTransferRequest(string To, string[]? Keep = null);

/// <summary>The body of the renaming of a compartment.</summary>
/// <param name="DisplayName">What people call it from now on.</param>
public sealed record RenameCompartmentRequest(string DisplayName);

/// <summary>A user, as the administration routes answer them.</summary>
/// <param name="Subject">Their <c>sub</c>.</param>
/// <param name="Email">Their e-mail.</param>
/// <param name="DisplayName">What people call them.</param>
/// <param name="Status">Their state: <c>active</c> or <c>deactivated</c>.</param>
/// <param name="CreatedAt">When they were recorded.</param>
/// <param name="CreatedBy">Who recorded them: themselves, when they registered.</param>
/// <param name="ModifiedAt">When they were last changed.</param>
/// <param name="ModifiedBy">Who last changed them.</param>
public sealed record UserSummary(string Subject, string Email, string DisplayName, string Status, DateTimeOffset CreatedAt, string CreatedBy, DateTimeOffset ModifiedAt, string ModifiedBy)
{
    internal static UserSummary Of(UserRecord record)
        => new(record.Subject, record.Email, record.DisplayName, Statuses.Of(record.Status),
            record.Audit.Created.At, record.Audit.Created.By.Value, record.Audit.Modified.At, record.Audit.Modified.By.Value);
}

/// <summary>An operation of the catalogue, as the administration routes answer it.</summary>
/// <param name="Application">The application that mounts the module.</param>
/// <param name="Module">The module that declares it.</param>
/// <param name="Operation">Its identity, <c>target.name</c>.</param>
/// <param name="Kind">What it does to the data: <c>read</c>, <c>write</c> or <c>delete</c>.</param>
/// <param name="RequiresSecondFactor">Whether exercising it in a compartment requires a second factor.</param>
public sealed record CatalogEntrySummary(string Application, string Module, string Operation, string Kind, bool RequiresSecondFactor)
{
    internal static CatalogEntrySummary Of(CatalogEntry entry)
        => new(entry.Application, entry.Module, entry.Operation, entry.Kind.ToString().ToLowerInvariant(), entry.RequiresSecondFactor);
}

/// <summary>A role with its operations, as the administration routes answer it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Scope">Where it is held: <c>compartment</c> or <c>platform</c>.</param>
/// <param name="DisplayName">What people call it.</param>
/// <param name="Declared">Whether an application declares it — then it cannot be deleted.</param>
/// <param name="Application">The application that declares it, or declared it; <see langword="null"/> for a role made by hand and for the role of the owner.</param>
/// <param name="Operations">Its operations, each in its application.</param>
/// <param name="Category">What it is for: <c>administration</c> or <c>business</c>.</param>
/// <param name="Assignable">The roles it lets its holder assign.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="CreatedBy">Who created it: the installation, for a declared role.</param>
/// <param name="ModifiedAt">When it was last changed.</param>
/// <param name="ModifiedBy">Who last changed it.</param>
public sealed record RoleSummary(
    string Name, string Scope, string DisplayName, bool Declared, string? Application, PermissionBody[] Operations, string Category, AssignableRolesBody Assignable,
    DateTimeOffset CreatedAt, string CreatedBy, DateTimeOffset ModifiedAt, string ModifiedBy)
{
    internal static RoleSummary Of(Role role)
        => new(role.Name, Statuses.Of(role.Scope), role.DisplayName, role.Declared, role.Application, role.Permissions.Select(PermissionBody.Of).ToArray(),
            Statuses.Of(role.Category), AssignableRolesBody.Of(role.Assignable),
            role.Audit.Created.At, role.Audit.Created.By.Value, role.Audit.Modified.At, role.Audit.Modified.By.Value);
}

/// <summary>The roles a role lets its holder assign, as the routes read and write them.</summary>
/// <param name="Compartment">The compartment roles covered as a whole, those created later included: <c>none</c>, <c>business</c> or <c>all</c>.</param>
/// <param name="Platform">Whether every platform role is covered; a platform role only.</param>
/// <param name="Roles">The roles named one by one.</param>
public sealed record AssignableRolesBody(string Compartment, bool Platform, string[] Roles)
{
    /// <summary>Whether every platform role is covered but those that cover them all; a platform role only. False when absent.</summary>
    public bool LesserPlatform { get; init; }

    internal static AssignableRolesBody Of(AssignableRoles assignable)
        => new(Statuses.Of(assignable.Compartment), assignable.AllPlatform, assignable.Roles.ToArray()) { LesserPlatform = assignable.LesserPlatform };

    internal bool TryRead(out AssignableRoles assignable)
    {
        assignable = AssignableRoles.None;
        if (!Statuses.TryParse(Compartment, out CompartmentRoleSelector compartment) || Roles is null || Roles.Any(role => !RegistryRules.IsRoleName(role)))
            return false;
        assignable = new AssignableRoles(compartment, Platform, Roles.Distinct(StringComparer.Ordinal).ToList()) { LesserPlatform = LesserPlatform };
        return true;
    }
}

/// <summary>The body of the creation of a role.</summary>
/// <param name="Name">Its name, an identifier.</param>
/// <param name="Scope">Where it is held: <c>compartment</c> or <c>platform</c>.</param>
/// <param name="Category">What it is for: <c>administration</c> or <c>business</c>.</param>
/// <param name="DisplayName">What people call it.</param>
/// <param name="Operations">Its operations, each in its application and in the catalogue.</param>
/// <param name="Assignable">The roles it lets its holder assign; none when absent.</param>
public sealed record CreateRoleRequest(
    string Name, string Scope, string Category, string DisplayName, PermissionBody[] Operations,
    AssignableRolesBody? Assignable = null);

/// <summary>The body of the change of a role: its definition, replaced as a whole.</summary>
/// <param name="Category">What it is for: <c>administration</c> or <c>business</c>.</param>
/// <param name="DisplayName">What people call it from now on.</param>
/// <param name="Operations">Its operations, each in its application and in the catalogue.</param>
/// <param name="Assignable">The roles it lets its holder assign; none when absent.</param>
public sealed record UpdateRoleRequest(
    string Category, string DisplayName, PermissionBody[] Operations,
    AssignableRolesBody? Assignable = null);

/// <summary>A member of a compartment with their roles there, as the administration routes answer them.</summary>
/// <param name="Subject">The member.</param>
/// <param name="Compartment">The compartment.</param>
/// <param name="Roles">The names of their compartment roles there.</param>
/// <param name="GrantedAt">When they were admitted in the compartment.</param>
/// <param name="GrantedBy">Who admitted them.</param>
public sealed record MemberSummary(string Subject, string Compartment, string[] Roles, DateTimeOffset GrantedAt, string GrantedBy)
{
    internal static MemberSummary Of(Membership membership)
        => new(membership.Subject, membership.Compartment.Value, membership.Roles.ToArray(), membership.Granted.At, membership.Granted.By.Value);
}

/// <summary>A page of the compartments, as the routes of the search answer it.</summary>
/// <param name="Compartments">The compartments of the page.</param>
/// <param name="TotalCount">How many there are in all, whatever the search, when the first page was read.</param>
/// <param name="ContinuationToken">What to ask the next page with, or <see langword="null"/> when this one is the last.</param>
public sealed record CompartmentPage(CompartmentSummary[] Compartments, int TotalCount, string? ContinuationToken)
{
    internal static CompartmentPage Of(SearchPage<CompartmentRecord> page) => new(page.Items.Select(CompartmentSummary.Of).ToArray(), page.TotalCount, page.ContinuationToken);
}

/// <summary>A page of the users, as the routes of the search answer it.</summary>
/// <param name="Users">The users of the page.</param>
/// <param name="TotalCount">How many there are in all, whatever the search, when the first page was read.</param>
/// <param name="ContinuationToken">What to ask the next page with, or <see langword="null"/> when this one is the last.</param>
public sealed record UserPage(UserSummary[] Users, int TotalCount, string? ContinuationToken)
{
    internal static UserPage Of(SearchPage<UserRecord> page) => new(page.Items.Select(UserSummary.Of).ToArray(), page.TotalCount, page.ContinuationToken);
}

/// <summary>A page of the members of a compartment, as the routes of the search answer it.</summary>
/// <param name="Members">The members of the page.</param>
/// <param name="TotalCount">How many members the compartment has, whatever the search, when the first page was read.</param>
/// <param name="ContinuationToken">What to ask the next page with, or <see langword="null"/> when this one is the last.</param>
public sealed record MemberPage(MemberEntry[] Members, int TotalCount, string? ContinuationToken)
{
    internal static MemberPage Of(SearchPage<MemberRecord> page) => new(page.Items.Select(MemberEntry.Of).ToArray(), page.TotalCount, page.ContinuationToken);
}

/// <summary>A member of a compartment, with who they are.</summary>
/// <param name="Subject">The member.</param>
/// <param name="Email">Their e-mail.</param>
/// <param name="DisplayName">What people call them.</param>
/// <param name="Status">Their state: <c>active</c>, or <c>deactivated</c>, holding no right.</param>
/// <param name="Roles">The names of their roles in the compartment.</param>
/// <param name="GrantedAt">When they were admitted in the compartment.</param>
/// <param name="GrantedBy">Who admitted them.</param>
public sealed record MemberEntry(string Subject, string Email, string DisplayName, string Status, string[] Roles, DateTimeOffset GrantedAt, string GrantedBy)
{
    internal static MemberEntry Of(MemberRecord member)
        => new(member.User.Subject, member.User.Email, member.User.DisplayName, Statuses.Of(member.User.Status),
            member.Membership.Roles.ToArray(), member.Membership.Granted.At, member.Membership.Granted.By.Value);
}

/// <summary>The body of the reading of compartments by their names.</summary>
/// <param name="Compartments">The names, <see cref="IRegistrySearch.MaxTake"/> at most.</param>
public sealed record LookupCompartmentsRequest(string[] Compartments);

/// <summary>An operator of the platform with their roles, as the administration routes answer them.</summary>
/// <param name="Subject">The operator.</param>
/// <param name="Roles">The names of their platform roles.</param>
public sealed record OperatorSummary(string Subject, string[] Roles);

/// <summary>The states and scopes on the wire: lowercase words, never the numbers of the enums.</summary>
internal static class Statuses
{
    public static string Of(CompartmentStatus status) => status.ToString().ToLowerInvariant();

    public static string Of(UserStatus status) => status.ToString().ToLowerInvariant();

    public static string Of(RoleScope scope) => scope.ToString().ToLowerInvariant();

    public static bool TryParseScope(string? value, out RoleScope scope)
        => TryParse(value, out scope);

    public static string Of(RoleCategory category) => category.ToString().ToLowerInvariant();

    public static string Of(CompartmentRoleSelector selector) => selector.ToString().ToLowerInvariant();

    // A name only, as the routes write it: never a number, which Enum.TryParse would take.
    public static bool TryParse<T>(string? value, out T parsed) where T : struct, Enum
    {
        parsed = default;
        return value is not null && value.Length > 0 && char.IsLetter(value[0])
               && Enum.TryParse(value, ignoreCase: true, out parsed) && Enum.IsDefined(parsed);
    }
}
