using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>
/// Several applications on one base: each installs its manifest, reaches its own operations and roles, and leaves those of
/// the others as they are. The scenarios run on the stores in memory and on each engine.
/// </summary>
public abstract class ApplicationsTestsBase
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected abstract TestHost CreateHost();

    /// <summary>A shop: the inventory module, a clerk, a keeper who assigns the clerks, what its owner does.</summary>
    private static ApplicationManifest Shop(string version = "1.0.0") => ApplicationManifest.Of("shop", "Shop", version, [Inventory]) with
    {
        Roles =
        [
            new("clerk", RoleScope.Compartment, RoleCategory.Business, "Clerk", [ItemsRead]),
            new("keeper", RoleScope.Compartment, RoleCategory.Administration, "Keeper", [ItemsRead, ItemsWrite], AssignableRoles.Of("clerk")),
        ],
        Owner = [ItemsRead, ItemsWrite],
    };

    /// <summary>A depot, which mounts the same module and names a role the same.</summary>
    private static ApplicationManifest Depot(string version = "1.0.0") => ApplicationManifest.Of("depot", "Depot", version, [Inventory]) with
    {
        Roles = [new("clerk", RoleScope.Compartment, RoleCategory.Business, "Depot clerk", [ItemsRead, ItemsPurge])],
        Owner = [ItemsPurge],
    };

    private static readonly ModuleDeclaration WithoutPurge = ModuleDeclaration.Compartmented<InventoryModuleAgain>().WithOperations(ItemsRead, ItemsWrite);

    private async Task<TestHost> SharedAsync()
    {
        var host = CreateHost();
        Assert.True((await host.InstallAsync(BaseApplication.Manifest("8.0.0", [RegistryModule.Declaration]), Ct)).IsSuccess);
        Assert.True((await host.InstallAsync(Shop(), Ct)).IsSuccess);
        Assert.True((await host.InstallAsync(Depot(), Ct)).IsSuccess);
        Assert.True((await host.Compartments.CreateAsync(Acme, "Acme SA", By, Ct)).IsSuccess);
        foreach (var (subject, email) in new[] { (Jane, "jane@acme.test"), (John, "john@acme.test") })
        {
            Assert.True((await host.Users.RecordAsync(subject, email, email, By, Ct)).IsSuccess);
            Assert.True((await host.Memberships.AddAsync(subject, Acme, By, Ct)).IsSuccess);
        }
        host.Sink.Clear();
        host.Events.Events.Clear();
        return host;
    }

    private static IReadOnlyList<string> GrantsOf(TestHost host, string subject)
        => host.Sink.Calls.Last(call => call.Kind == RightsSinkCallKind.ReplaceUserGrants && call.Subject == subject).Values;

    [Fact]
    public async Task Two_applications_that_mount_the_same_module_hold_its_operations_and_their_roles_apart()
    {
        using var host = await SharedAsync();

        Assert.Equal(["depot", "shop", "stellaegis"], (await host.Applications.ListAsync(Ct)).Select(application => application.Code));
        Assert.Equal(["depot", "shop"], (await host.Catalog.ListAsync(Ct)).Where(entry => entry.Operation == "items.read").Select(entry => entry.Application));
        var roles = (await host.Roles.ListAsync(RoleScope.Compartment, Ct)).ToDictionary(role => role.Name);
        Assert.Equal(("shop", "Clerk"), (roles["shop_clerk"].Application, roles["shop_clerk"].DisplayName));
        Assert.Equal(("depot", "Depot clerk"), (roles["depot_clerk"].Application, roles["depot_clerk"].DisplayName));
        Assert.Equal(["shop_clerk"], roles["shop_keeper"].Assignable.Roles);

        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "shop_clerk", By, Ct)).IsSuccess);
        Assert.Equal(["shop:items.read"], GrantsOf(host, Jane));
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "depot_clerk", By, Ct)).IsSuccess);
        Assert.Equal(["depot:items.purge", "depot:items.read", "shop:items.read"], GrantsOf(host, Jane));

        // The depot drops an operation; the shop's, of the same name, stays.
        Assert.True((await host.InstallAsync(Depot("1.1.0") with { Modules = [DeclaredModule.Of(WithoutPurge)], Roles = [new("clerk", RoleScope.Compartment, RoleCategory.Business, "Depot clerk", [ItemsRead])], Owner = [] }, Ct)).IsSuccess);
        Assert.Equal(["depot:items.read", "shop:items.read"], GrantsOf(host, Jane));
        Assert.Equal(["shop"], (await host.Catalog.ListAsync(Ct)).Where(entry => entry.Operation == "items.purge").Select(entry => entry.Application));
    }

    [Fact]
    public async Task What_a_version_changes_is_said_before_it_is_applied_and_applied_once()
    {
        using var host = await SharedAsync();
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "shop_clerk", By, Ct)).IsSuccess);
        Assert.True((await host.Roles.CreateAsync("cleaner", RoleScope.Compartment, new RoleDefinition(RoleCategory.Business, "Cleaner", [Permission.Of("shop", ItemsPurge), Permission.Of("depot", ItemsPurge)]), By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AssignRoleAsync(John, Acme, "cleaner", By, Ct)).IsSuccess);
        host.Sink.Clear();
        host.Events.Events.Clear();

        // The shop drops the purge, gives its clerk the writing, and no longer has a keeper.
        var next = Shop("2.0.0") with
        {
            Modules = [DeclaredModule.Of(WithoutPurge)],
            Roles = [new("clerk", RoleScope.Compartment, RoleCategory.Business, "Clerk", [ItemsRead, ItemsWrite]), new("viewer", RoleScope.Compartment, RoleCategory.Business, "Viewer", [ItemsRead])],
        };
        var announced = (await host.Applications.CompareAsync(next, cancellationToken: Ct)).Value;
        Assert.Equal(("shop", "1.0.0", "2.0.0", 2), (announced.Application, announced.From, announced.To, announced.People));
        Assert.Equal(["items.purge"], announced.RemovedOperations);
        Assert.Empty(announced.AddedOperations);
        Assert.Equal(["shop_viewer"], announced.AddedRoles);
        Assert.Equal(["cleaner", "shop_clerk"], announced.ChangedRoles);
        Assert.Equal(["shop_keeper"], announced.ReleasedRoles);
        Assert.Equal(["cleaner"], announced.LostPermissions.Keys);   // the clerk gains only, the keeper keeps all it holds
        Assert.Equal([Permission.Of("shop", ItemsPurge)], announced.LostPermissions["cleaner"]);
        Assert.Equal([("cleaner", 1), ("shop_clerk", 1), ("shop_keeper", 0)], announced.Holders.OrderBy(role => role.Key, StringComparer.Ordinal).Select(role => (role.Key, role.Value)));
        Assert.True(announced.TakesRights);
        Assert.Empty(host.Sink.Calls);
        Assert.Equal("1.0.0", (await host.Applications.ListAsync(Ct)).Single(application => application.Code == "shop").Version);

        var applied = (await host.InstallAsync(next, Ct)).Value;
        Assert.Equivalent(announced, applied, strict: true);
        Assert.Equal(["shop:items.read", "shop:items.write"], GrantsOf(host, Jane));
        Assert.Equal(["depot:items.purge"], GrantsOf(host, John));
        Assert.Single(host.Events.Events, e => e is ApplicationInstalledEvent { Application: "shop", Version: "2.0.0" });

        host.Sink.Clear();
        host.Events.Events.Clear();
        Assert.True((await host.InstallAsync(next, Ct)).Value.IsEmpty);
        Assert.Empty(host.Sink.Calls);
        Assert.Empty(host.Events.Events);
    }

    [Fact]
    public async Task What_a_version_takes_is_said_role_by_role_with_the_people_who_hold_it()
    {
        using var host = await SharedAsync();
        Assert.True((await host.Compartments.CreateAsync(Globex, "Globex", By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AddAsync(Jane, Globex, By, Ct)).IsSuccess);
        foreach (var compartment in new[] { Acme, Globex })
            Assert.True((await host.Memberships.AssignRoleAsync(Jane, compartment, "shop_clerk", By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AssignRoleAsync(John, Acme, "shop_keeper", By, Ct)).IsSuccess);

        // A role that gains takes nothing from anyone.
        var wider = Shop("1.1.0") with { Roles = [Shop().Roles[0] with { Operations = [ItemsRead, ItemsWrite] }, Shop().Roles[1]] };
        var gained = (await host.Applications.CompareAsync(wider, cancellationToken: Ct)).Value;
        Assert.Equal(["shop_clerk"], gained.ChangedRoles);
        Assert.Empty(gained.LostPermissions);
        Assert.False(gained.TakesRights);

        // A role no longer declared takes nothing either, and says who keeps it.
        var released = (await host.Applications.CompareAsync(Shop("1.1.0") with { Roles = [Shop().Roles[0]] }, cancellationToken: Ct)).Value;
        Assert.Equal(1, released.Holders["shop_keeper"]);
        Assert.False(released.TakesRights);

        // Neither does an operation taken from the owner of a compartment while no compartment has one.
        var unheld = (await host.Applications.CompareAsync(Shop("1.1.0") with { Owner = [ItemsRead] }, cancellationToken: Ct)).Value;
        Assert.Equal([Permission.Of("shop", ItemsWrite)], unheld.LostPermissions[RegistryRoles.Owner]);
        Assert.Equal(0, unheld.Holders[RegistryRoles.Owner]);
        Assert.False(unheld.TakesRights);
        Assert.True((await host.Compartments.CreateAsync(Compartment.Parse("initech"), "Initech", John, By, Ct)).IsSuccess);
        Assert.True((await host.Applications.CompareAsync(Shop("1.1.0") with { Owner = [ItemsRead] }, cancellationToken: Ct)).Value.TakesRights);

        // A role widened by hand is put back by the same version: what the administrator had added is lost, another
        // application's included. Jane holds it in two compartments, and counts once.
        Assert.True((await host.Roles.UpdateAsync("shop_clerk", new RoleDefinition(RoleCategory.Business, "Clerk", [Permission.Of("shop", ItemsRead), Permission.Of("shop", ItemsWrite), Permission.Of("depot", ItemsRead)]), By, Ct)).IsSuccess);
        var back = (await host.Applications.CompareAsync(Shop(), cancellationToken: Ct)).Value;
        Assert.Equal([Permission.Of("depot", ItemsRead), Permission.Of("shop", ItemsWrite)], back.LostPermissions["shop_clerk"]);
        Assert.Equal((1, 1), (back.Holders["shop_clerk"], back.People));
        Assert.True(back.TakesRights);

        // A role released in the version that drops an operation it holds loses it all the same.
        var dropped = (await host.Applications.CompareAsync(Shop("2.0.0") with
        {
            Modules = [DeclaredModule.Of(ModuleDeclaration.Compartmented<InventoryModuleAgain>().WithOperations(ItemsRead))],
            Roles = [Shop().Roles[0]],
            Owner = [ItemsRead],
        }, cancellationToken: Ct)).Value;
        Assert.Equal([Permission.Of("shop", ItemsWrite)], dropped.LostPermissions["shop_keeper"]);
        Assert.Equal((1, true), (dropped.Holders["shop_keeper"], dropped.TakesRights));
    }

    [Fact]
    public async Task A_role_no_longer_declared_keeps_its_holders_may_be_deleted_and_is_taken_back_when_declared_again()
    {
        using var host = await SharedAsync();
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "shop_keeper", By, Ct)).IsSuccess);
        var withoutKeeper = Shop("1.1.0") with { Roles = [Shop().Roles[0]] };

        Assert.True((await host.InstallAsync(withoutKeeper, Ct)).IsSuccess);
        var keeper = (await host.Roles.GetAsync("shop_keeper", Ct)).Value;
        Assert.Equal((false, "shop"), (keeper.Declared, keeper.Application));
        Assert.Equal(["items.read", "items.write"], keeper.Operations());
        Assert.Equal(["shop_keeper"], (await host.Memberships.ListByUserAsync(Jane, Ct)).Single().Roles);

        Assert.True((await host.InstallAsync(Shop("1.2.0"), Ct)).IsSuccess);
        Assert.True((await host.Roles.GetAsync("shop_keeper", Ct)).Value.Declared);
        Assert.Equal(RegistryErrors.RoleDeclaredCode, (await host.Roles.DeleteAsync("shop_keeper", By, Ct)).Error!.Code);

        Assert.True((await host.InstallAsync(withoutKeeper with { Version = "1.3.0" }, Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.RoleInUseCode, (await host.Roles.DeleteAsync("shop_keeper", By, Ct)).Error!.Code);
        Assert.True((await host.Memberships.UnassignRoleAsync(Jane, Acme, "shop_keeper", By, Ct)).IsSuccess);
        Assert.True((await host.Roles.DeleteAsync("shop_keeper", By, Ct)).IsSuccess);
    }

    [Fact]
    public async Task The_owner_of_a_compartment_holds_what_each_application_gives_and_a_version_replaces_its_own_part()
    {
        using var host = await SharedAsync();
        Assert.True((await host.Compartments.CreateAsync(Globex, "Globex", Jane, By, Ct)).IsSuccess);
        Assert.Equal(["depot:items.purge", "shop:items.read", "shop:items.write"], GrantsOf(host, Jane));

        var change = (await host.InstallAsync(Shop("1.1.0") with { Owner = [ItemsRead] }, Ct)).Value;

        Assert.Equal([RegistryRoles.Owner], change.ChangedRoles);
        Assert.Equal(["depot:items.purge", "shop:items.read"], GrantsOf(host, Jane));
        var owner = (await host.Roles.GetAsync(RegistryRoles.Owner, Ct)).Value;
        Assert.Equal((true, null, RoleCategory.Administration), (owner.Declared, owner.Application, owner.Category));
    }

    [Fact]
    public async Task An_older_version_is_taken_on_demand_only_and_a_manifest_refused_writes_nothing()
    {
        using var host = await SharedAsync();
        Assert.True((await host.InstallAsync(Shop("2.0.0-preview.2"), Ct)).IsSuccess);

        Assert.Equal(RegistryErrors.ManifestOlderCode, (await host.InstallAsync(Shop("2.0.0-preview.1"), Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.ManifestOlderCode, (await host.Applications.CompareAsync(Shop(), cancellationToken: Ct)).Error!.Code);
        Assert.True((await host.Applications.InstallAsync(Shop(), By, allowOlder: true, Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.CatalogInstallationOnlyCode, (await host.Applications.InstallAsync(Shop("3.0.0"), Actor.Parse(Jane), cancellationToken: Ct)).Error!.Code);

        // A role made by hand is never taken over, and nothing of the manifest that names it is kept.
        Assert.True((await host.Roles.CreateAsync("shop_viewer", RoleScope.Compartment, new RoleDefinition(RoleCategory.Business, "Mine", []), By, Ct)).IsSuccess);
        host.Events.Events.Clear();
        var colliding = Shop("3.0.0") with { Modules = [DeclaredModule.Of(WithoutPurge)], Roles = [new("viewer", RoleScope.Compartment, RoleCategory.Business, "Viewer", [ItemsRead])] };
        Assert.Equal(RegistryErrors.RoleNotDeclaredCode, (await host.InstallAsync(colliding, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.ManifestInvalidCode, (await host.InstallAsync(Shop("3.0.0") with { Owner = [InvoicesRead] }, Ct)).Error!.Code);
        Assert.Empty(host.Events.Events);
        Assert.Equal("1.0.0", (await host.Applications.ListAsync(Ct)).Single(application => application.Code == "shop").Version);
        Assert.Contains(await host.Catalog.ListAsync(Ct), entry => entry is { Application: "shop", Operation: "items.purge" });
        Assert.True((await host.Roles.GetAsync("shop_keeper", Ct)).Value.Declared);
    }

    [Fact]
    public async Task The_rights_of_everyone_are_handed_again_to_a_decision_point_that_starts_empty()
    {
        using var host = await SharedAsync();
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "shop_clerk", By, Ct)).IsSuccess);
        Assert.True((await host.Operators.AssignAsync(John, PlatformRoles.Support, By, Ct)).IsSuccess);
        host.Sink.Clear();

        Assert.Equal(2, await host.Services.GetRequiredService<IRightsProjection>().ProjectAllAsync(Ct));

        Assert.Equal(["shop:items.read"], GrantsOf(host, Jane));
        Assert.Contains("stellaegis:operators.read", host.Sink.Calls.Last(call => call.Kind == RightsSinkCallKind.ReplaceAdminGrants && call.Subject == John).Values);
        Assert.Equal(2, host.Sink.Calls.Count(call => call.Kind == RightsSinkCallKind.ReplaceMemberships));
    }
}

/// <summary>The applications on the stores in memory (<see cref="ApplicationsTestsBase"/>).</summary>
public sealed class ApplicationsTests : ApplicationsTestsBase
{
    private protected override TestHost CreateHost() => new();
}

/// <summary>The applications on PostgreSQL (<see cref="ApplicationsTestsBase"/>), under the application's role.</summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlApplicationsTests(PostgreSqlFixture database) : ApplicationsTestsBase, IAsyncLifetime
{
    private protected override TestHost CreateHost()
    {
        database.SkipWhenUnavailable();
        return new TestHost(stores: database.AddStores);
    }

    /// <inheritdoc/>
    public async ValueTask InitializeAsync()
    {
        if (database.Unavailable is null)
            await database.ClearAsync(Ct);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The applications on SQL Server (<see cref="ApplicationsTestsBase"/>), under the application's role.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SqlServerApplicationsTests(SqlServerFixture database) : ApplicationsTestsBase, IAsyncLifetime
{
    private protected override TestHost CreateHost()
    {
        database.SkipWhenUnavailable();
        return new TestHost(stores: database.AddStores);
    }

    /// <inheritdoc/>
    public async ValueTask InitializeAsync()
    {
        if (database.Unavailable is null)
            await database.ClearAsync(Ct);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
