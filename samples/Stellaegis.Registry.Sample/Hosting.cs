using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Stellaegis.Access;
using Stellaegis.Identity;
using Stellaegis.Identity.AspNetCore;
using Stellaegis.Issuer;
using Stellaegis.Primitives;
using Stellaegis.Primitives.AspNetCore;

namespace Stellaegis.Registry.Sample;

/// <summary>The frame of the example: one compartment, the company, and the shared space the platform is administered from.</summary>
public static class SampleFrame
{
    public static readonly Compartment Company = Compartment.Parse("acme");

    public static readonly ApplicationFrame Value = ApplicationFrame.SingleCompartment(Company).WithSharedSpace();
}

/// <summary>The policy scheme of the example, which sends a bearer token to the bearer and everything else to the cookie.</summary>
public static class SampleAuthentication
{
    public const string Scheme = "Sample";
}

// ── The applications of this host ────────────────────────────────────────────

/// <summary>
/// The two applications this host serves: the base — accounts, issuer, Access, registry — and the inventory of the company.
/// Every group of routes says which one it belongs to, and each declares itself to the registry by its manifest, which the
/// installation records. An inventory served by a process apart would write its own to a file, and nothing else would change.
/// </summary>
public static class SampleApplications
{
    /// <summary>The base, whose code no application takes.</summary>
    public const string Base = BaseApplication.Code;

    /// <summary>The inventory, whose code is in each of its rights: <c>inventory:items.read</c>.</summary>
    public const string Inventory = "inventory";

    /// <summary>The program people sign in through on their desktop: its identifier starts with the code of the application.</summary>
    public const string DesktopClientId = "inventory_desktop";

    /// <summary>The base over the modules of the base this host mounts, with the five platform roles the package provides, named in French.</summary>
    public static ApplicationManifest BaseManifest(IEnumerable<ModuleDeclaration> modules)
        => BaseApplication.Manifest("1.0.0", modules.Where(module => module.Name != InventoryModule.Name), new Dictionary<string, string>
        {
            [PlatformRoles.SuperAdmin] = "Super-administrateur",
            [PlatformRoles.SecurityManager] = "Responsable de la sécurité",
            [PlatformRoles.CompartmentManager] = "Gestionnaire des compartiments",
            [PlatformRoles.ApplicationManager] = "Gestionnaire des applications",
            [PlatformRoles.Support] = "Assistance",
        });

    /// <summary>The inventory: its module, its roles, what the owner of a compartment does in it, its desktop program.</summary>
    public static ApplicationManifest InventoryManifest { get; } = ApplicationManifest.Of(Inventory, "Inventory", "1.0.0", [InventoryModule.Declaration]) with
    {
        Names = new Dictionary<string, string> { ["en"] = "Inventory", ["fr"] = "Inventaire" },
        Roles = InventoryRoles.Declarations,
        Owner = [InventoryOperations.Read, InventoryOperations.Add],
        Clients = [new(DesktopClientId, "Inventory for desktop", "native")],
    };
}

// ── The application's own module ─────────────────────────────────────────────

/// <summary>
/// The module of the example, compartmented: an inventory of items, held per compartment. It declares its
/// operations, labels its routes with them, and decides nothing — Access does, with the rights the registry gives.
/// </summary>
public sealed class InventoryModule : IStellaegisModule
{
    public static string Name => "inventory";

    public static ModuleDeclaration Declaration { get; } = ModuleDeclaration.Compartmented<InventoryModule>()
        .WithOperations(InventoryOperations.All);
}

/// <summary>The operations of the inventory: what the registry puts in its catalogue, what a role groups, what Access grants.</summary>
public static class InventoryOperations
{
    public static readonly Operation Read = new("items", "read", OperationKind.Read);
    public static readonly Operation Add = new("items", "add", OperationKind.Write);   // a gesture, never a verb of the wire
    public static readonly Operation Purge = new("items", "purge", OperationKind.Delete);
    public static IReadOnlyList<Operation> All { get; } = [Read, Add, Purge];
}

/// <summary>
/// The roles the inventory declares, which the installation records and re-applies: three for the people of a compartment,
/// one for the platform. They hold the operations of the inventory and let their holder assign its roles, by name; the
/// registry records each under the code of the application, <c>inventory_operator</c>, so that another may have its own
/// operator. The operators of the base hold none of this: whoever purges an inventory is given its platform role.
/// </summary>
public static class InventoryRoles
{
    public const string TenantAdministrator = "tenant_administrator";
    public const string ShopManager = "shop_manager";
    public const string Operator = "operator";
    public const string PlatformManager = "platform_manager";

    public static IReadOnlyList<RoleDeclaration> Declarations { get; } =
    [
        new(TenantAdministrator, RoleScope.Compartment, RoleCategory.Administration, "Administrateur du compartiment",
            [InventoryOperations.Read, InventoryOperations.Add], AssignableRoles.Of(ShopManager, Operator)),
        new(ShopManager, RoleScope.Compartment, RoleCategory.Business, "Chef d'atelier",
            [InventoryOperations.Read, InventoryOperations.Add], AssignableRoles.Of(Operator)),
        new(Operator, RoleScope.Compartment, RoleCategory.Business, "Opérateur", [InventoryOperations.Read]),
        new(PlatformManager, RoleScope.Platform, RoleCategory.Administration, "Gestionnaire de l'inventaire", [InventoryOperations.Purge]),
    ];
}

/// <summary>The items, in memory, per compartment: enough for the decisions to be seen.</summary>
public sealed class Inventory
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<Item>> _items = new();

    public IReadOnlyList<Item> List(Compartment compartment)
        => _items.TryGetValue(compartment.Value, out var items) ? [.. items] : [];

    public Item Add(Compartment compartment, string name, Actor by)
    {
        var item = new Item(Guid.NewGuid().ToString("N"), name, by.Value, by.Via?.Value);
        _items.GetOrAdd(compartment.Value, _ => new ConcurrentQueue<Item>()).Enqueue(item);
        return item;
    }

    public int Purge(Compartment compartment)
        => _items.TryRemove(compartment.Value, out var items) ? items.Count : 0;

    public sealed record Item(string Id, string Name, string AddedBy, string? Via);
}

/// <summary>What a request adds to the inventory.</summary>
public sealed record NewItem(string Name);

/// <summary>The routes of the inventory, each under its operation.</summary>
public static class InventoryEndpoints
{
    /// <summary>The routes in the compartment: read and write, decided for the actor of the request in its space.</summary>
    public static RouteGroupBuilder MapInventoryEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/items")
            .BelongsTo<InventoryModule>()
            .RequireRequestContext()
            .LoadsNoResource();

        group.MapGet("/", (IRequestContext context, Inventory inventory) =>
                context.Space?.Compartment is { } compartment
                    ? Results.Ok(new
                    {
                        actor = context.Actor.Value,
                        via = context.Actor.Via?.Value,
                        space = context.Space.ToSegment(),
                        items = inventory.List(compartment),
                    })
                    : Results.NotFound())
            .WithMetadata(InventoryOperations.Read);

        group.MapPost("/", (NewItem item, IRequestContext context, Inventory inventory) =>
                context.Space?.Compartment is { } compartment && !string.IsNullOrWhiteSpace(item?.Name)
                    ? Results.Created($"/api/items/{compartment.Value}", inventory.Add(compartment, item.Name, context.Actor))
                    : Results.BadRequest())
            .WithMetadata(InventoryOperations.Add);

        return group;
    }

    /// <summary>
    /// The administration route, which acts on a compartment named in its path: purging it. The compartment is the
    /// object of the route, not the space of the decision — Access decides it in the shared space, for the operators
    /// of the platform; a member of the compartment holding <c>items.purge</c> there does not purge it.
    /// </summary>
    public static RouteGroupBuilder MapInventoryAdminEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/inventory")
            .BelongsTo<InventoryModule>()
            .RequireRequestContext()
            .ActsOnSpaces()
            .LoadsNoResource();

        group.MapDelete("/compartments/{compartment}", (Compartment compartment, IRequestContext context, Inventory inventory) =>
                Results.Ok(new { purged = inventory.Purge(compartment), compartment = compartment.Value, actor = context.Actor.Value }))
            .WithMetadata(InventoryOperations.Purge);

        return group;
    }
}

// ── What the host brings to compose the four packages ────────────────────────

/// <summary>Reads the actor of a request from the claims of the token this host accepts.</summary>
public static class Callers
{
    /// <summary>
    /// A person by <c>sub</c>, or a client by <c>client_id</c>: the default source of Primitives reads <c>sub</c> and
    /// <c>NameIdentifier</c> only, and would fail the request of a client on a compartmented route.
    /// </summary>
    public static Actor? PersonOrClient(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return null;
        var value = http.User.FindFirst("sub")?.Value ?? http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? http.User.FindFirst("client_id")?.Value;
        return value is null ? null : Actor.Parse(value);
    }
}

/// <summary>
/// Where the effective rights the registry computes go: the projection of Access, in the same process. One class, a line or
/// two per method — the ports have the same shape on purpose; each right carries whether its operation requires a second
/// factor, which Access asks the session for. It takes several persons at once, for a role thousands hold, and suspends a
/// compartment without removing its rights. A host whose decision point runs apart implements the same methods on the
/// projection routes of Access.
/// </summary>
public sealed class AccessRightsSink(IAccessProjection projection) : IBatchRightsSink, ISuspendingRightsSink
{
    public Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
        => projection.ReplaceMembershipsAsync(subject, compartments, cancellationToken);

    public Task ReplaceMembershipsAsync(IReadOnlyCollection<PersonMemberships> snapshots, CancellationToken cancellationToken = default)
        => projection.ReplaceMembershipsAsync([.. snapshots.Select(person => new MembershipSnapshot(person.Subject, person.Compartments))], cancellationToken);

    public Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
        => projection.ReplaceUserGrantsAsync(subject, compartment, Granted(grants), cancellationToken);

    public Task ReplaceUserGrantsAsync(IReadOnlyCollection<PersonGrants> snapshots, CancellationToken cancellationToken = default)
        => projection.ReplaceUserGrantsAsync([.. snapshots.Select(person => new UserGrantSnapshot(person.Subject, person.Compartment, Granted(person.Grants)))], cancellationToken);

    public Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<PermissionGrant> grants, CancellationToken cancellationToken = default)
        => projection.ReplaceAdminGrantsAsync(subject, Granted(grants), cancellationToken);

    public Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => projection.SuspendCompartmentAsync(compartment, cancellationToken);

    public Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => projection.ResumeCompartmentAsync(compartment, cancellationToken);

    public Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => projection.IsCompartmentSuspendedAsync(compartment, cancellationToken);

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => projection.RemoveCompartmentAsync(compartment, cancellationToken);

    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default)
        => projection.RemoveSubjectAsync(AccessSubject.Person(subject), cancellationToken);

    private static List<AccessGrant> Granted(IReadOnlyCollection<PermissionGrant> grants)
        => [.. grants.Select(grant => new AccessGrant(grant.Permission, grant.RequiresSecondFactor))];
}

/// <summary>
/// The mailer of the example: what the pages ask to send goes to the log, where a developer reads the code or
/// the link. A real host implements <see cref="IIdentityMailer"/> on its messaging, with its own wording.
/// </summary>
public sealed class LoggingMailer(ILogger<LoggingMailer> logger) : IIdentityMailer
{
    public Task SendVerificationCodeAsync(string email, string code, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: your verification code is {Code}, valid for {Lifetime}", email, code, lifetime);
        return Task.CompletedTask;
    }

    public Task SendLoginCodeAsync(string email, string code, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: your login code is {Code}, valid for {Lifetime}", email, code, lifetime);
        return Task.CompletedTask;
    }

    public Task SendPasswordResetLinkAsync(string email, Uri link, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: reset your password at {Link}, valid for {Lifetime}", email, link, lifetime);
        return Task.CompletedTask;
    }

    public Task SendActivationLinkAsync(string email, Uri link, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: activate your account at {Link}, valid for {Lifetime}", email, link, lifetime);
        return Task.CompletedTask;
    }

    public Task SendAccountAlreadyExistsAsync(string email, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: someone tried to register this address, which has an account already", email);
        return Task.CompletedTask;
    }

    public Task SendEmailChangedAsync(string previousEmail, string newEmail, Uri revertLink, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: your address became {NewEmail}; not you? undo it at {Link}, valid for {Lifetime}", previousEmail, newEmail, revertLink, lifetime);
        return Task.CompletedTask;
    }

    public Task SendEmailChangeApprovalAsync(string previousEmail, string newEmail, Uri approvalLink, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: approve the change of your address to {NewEmail} at {Link}, valid for {Lifetime}", previousEmail, newEmail, approvalLink, lifetime);
        return Task.CompletedTask;
    }

    public Task SendAccountLockedAsync(string email, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("MAIL to {Email}: your account is locked after failed attempts, until {Until}", email, until);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The bus of the example: a single process, so an event is handed to its subscribers straight away. This is where
/// the host wires the four packages together, as the doctrine asks of a host — a module subscribes to nothing, it
/// offers explicit operations the host calls:
/// <list type="bullet">
///   <item>an account registered in Identity is recorded in the registry's directory, by the person themselves;</item>
///   <item>a name or an address changed in Identity is copied into the directory, where a member is looked for;</item>
///   <item>an account blocked is deactivated in the registry — which withdraws its rights from Access through the
///   sink —, refused by the admission at once, and every token the issuer gave it is revoked;</item>
///   <item>an account unblocked is reactivated and admitted again;</item>
///   <item>whatever renews the security stamp of the account — a password, an address, a second factor, a block —
///   revokes every token the issuer gave it: the refresh tokens are refused by the stamp already, and the access
///   tokens are cut at once rather than at their expiration.</item>
/// </list>
/// A host with several processes registers the bus of <c>Stellaegis.Backplane</c> instead, and subscribes the same way.
/// </summary>
public sealed class SampleEventPublisher(BlockedAccounts accounts, IServiceScopeFactory scopes, ILogger<SampleEventPublisher> logger) : IEventPublisher
{
    /// <summary>The actor the host records the facts of Identity under, in the registry.</summary>
    private static readonly Actor Identity = Actor.Job("identity");

    public async Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default) where TEvent : IEvent
    {
        switch (@event)
        {
            case UserRegisteredEvent registered:
                using (var scope = scopes.CreateScope())
                {
                    var subject = registered.UserUniqueId.ToString("N");
                    var recorded = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
                        .RecordAsync(subject, registered.Email, registered.DisplayName, Actor.Parse(subject), cancellationToken);
                    logger.LogInformation("Account {Subject} registered: recorded in the directory ({Outcome})", subject, recorded.IsSuccess ? "ok" : recorded.Error);
                }
                break;
            case UserBlockedEvent blocked:
                accounts.Block(blocked.UserUniqueId);
                using (var scope = scopes.CreateScope())
                {
                    var subject = blocked.UserUniqueId.ToString("N");
                    await scope.ServiceProvider.GetRequiredService<IUserDirectory>().DeactivateAsync(subject, Identity, cancellationToken);
                    var revoked = await scope.ServiceProvider.GetRequiredService<ITokenRevoker>().RevokeSubjectAsync(subject, cancellationToken);
                    logger.LogInformation("Account {Subject} blocked: deactivated in the directory, {Count} token(s) revoked", subject, revoked);
                }
                break;
            case UserUnblockedEvent unblocked:
                accounts.Unblock(unblocked.UserUniqueId);
                using (var scope = scopes.CreateScope())
                    await scope.ServiceProvider.GetRequiredService<IUserDirectory>().ReactivateAsync(unblocked.UserUniqueId.ToString("N"), Identity, cancellationToken);
                break;
            case UserProfileChangedEvent changed:
                using (var scope = scopes.CreateScope())
                    await CopyAsync(scope.ServiceProvider, changed.UserUniqueId, cancellationToken);
                break;
            case UserSecurityStampRenewedEvent renewed:
                using (var scope = scopes.CreateScope())
                {
                    // Whatever the reason: a link that undoes a change of address resets the password too, and says so.
                    await CopyAsync(scope.ServiceProvider, renewed.UserUniqueId, cancellationToken);
                    var subject = renewed.UserUniqueId.ToString("N");
                    var revoked = await scope.ServiceProvider.GetRequiredService<ITokenRevoker>().RevokeSubjectAsync(subject, cancellationToken);
                    logger.LogInformation("Security stamp of {Subject} renewed ({Reason}): {Count} token(s) revoked", subject, renewed.Reason, revoked);
                }
                break;
        }
        logger.LogInformation("Event {Event}", @event);
    }

    /// <summary>
    /// Brings the name and the address the directory holds up to those of the account. The account is read rather than the
    /// event: none carries a new address, and one that arrives late would write an old name.
    /// </summary>
    private async Task CopyAsync(IServiceProvider services, Guid account, CancellationToken cancellationToken)
    {
        var directory = services.GetRequiredService<IUserDirectory>();
        var subject = account.ToString("N");
        var known = await directory.GetAsync(subject, cancellationToken);
        if (known.IsFailure || await services.GetRequiredService<IAuthUserStore>().GetByUniqueIdAsync(account, cancellationToken) is not { } user)
            return;
        if (known.Value.Email == user.Email && known.Value.DisplayName == user.DisplayName)
            return;
        await directory.RecordAsync(subject, user.Email, user.DisplayName, Identity, cancellationToken);
        logger.LogInformation("Account {Subject}: name and address copied into the directory", subject);
    }
}

/// <summary>
/// The scheme a request is authenticated by: the bearer for a bearer token and for every call of the API — so that
/// an API call without a token is answered 401, not sent to the login page —, the cookie for everything else, a
/// person on the pages or the browser of the native flow on <c>/connect/authorize</c>.
/// </summary>
public static class SampleSchemes
{
    public static string Select(HttpContext context)
        => context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments("/api")
            ? JwtBearerDefaults.AuthenticationScheme
            : IdentityCookie.Scheme;
}
