using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Data;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>A database of an engine for the store tests, installed by the installation of the module.</summary>
public interface IRegistryDatabaseFixture : IAsyncLifetime
{
    /// <summary>The connection string a host is configured with.</summary>
    string AppConnectionString { get; }

    /// <summary>Why the database cannot be used, or <see langword="null"/> when it can.</summary>
    string? Unavailable { get; }

    /// <summary>Skips the calling test when the database cannot be used.</summary>
    void SkipWhenUnavailable();

    /// <summary>Registers the stores of the engine, connecting under the application's role.</summary>
    void AddStores(IServiceCollection services);

    /// <summary>Opens a connection to the test database, under the application's role or the installer's.</summary>
    Task<DbConnection> OpenAsync(bool asApplication, CancellationToken cancellationToken);

    /// <summary>Empties the tables, under the application's role, so that each test starts from nothing.</summary>
    Task ClearAsync(CancellationToken cancellationToken);

    /// <summary>Reads one value under the application's role: what a row keeps, read as the application reads it.</summary>
    Task<T?> ScalarAsApplicationAsync<T>(string sql, CancellationToken cancellationToken);

    /// <summary>Runs a statement under the application's role, as a script or a repair by hand would.</summary>
    Task ExecuteAsApplicationAsync(string sql, CancellationToken cancellationToken);
}

/// <summary>What the schema refuses, whatever the engine says it with.</summary>
public enum Refusal
{
    /// <summary>A value its check refuses.</summary>
    Check,

    /// <summary>A row naming one that does not exist, or one still named elsewhere.</summary>
    MissingKey,

    /// <summary>A required value missing.</summary>
    NotNull,

    /// <summary>A key or a unique value already taken.</summary>
    Duplicate,

    /// <summary>A right the role does not hold.</summary>
    PermissionDenied,
}

/// <summary>
/// The stores against a real engine, under the application's role: what the schema itself guarantees — the keys
/// between the tables —, a role written whole or not at all, the catalogue re-recorded, the readings by role, and
/// the record of the installation closed to the application. Every engine runs the same scenarios; a derived class
/// says how its engine refuses, and checks its own grammars.
/// </summary>
public abstract class RegistryStoreTests(IRegistryDatabaseFixture database) : IAsyncLifetime
{
    /// <summary>Asserts that <paramref name="write"/> fails as the engine says <paramref name="refusal"/>.</summary>
    protected abstract Task AssertRefusedAsync(Func<Task> write, Refusal refusal);

    /// <summary>The declaration of the database of the engine.</summary>
    protected abstract ModuleDatabase Declaration { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TestHost? _host;

    private TestHost Host
    {
        get
        {
            database.SkipWhenUnavailable();
            return _host ??= new TestHost(stores: database.AddStores);
        }
    }

    private ICompartmentStore Compartments => Host.Services.GetRequiredService<ICompartmentStore>();

    private IUserStore Users => Host.Services.GetRequiredService<IUserStore>();

    private ICatalogStore Catalog => Host.Services.GetRequiredService<ICatalogStore>();

    private IApplicationStore Applications => Host.Services.GetRequiredService<IApplicationStore>();

    private IRoleStore Roles => Host.Services.GetRequiredService<IRoleStore>();

    private IMembershipStore Memberships => Host.Services.GetRequiredService<IMembershipStore>();

    private IOperatorStore Operators => Host.Services.GetRequiredService<IOperatorStore>();

    /// <inheritdoc/>
    public async ValueTask InitializeAsync()
    {
        if (database.Unavailable is null)
            await database.ClearAsync(Ct);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _host?.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The trace of the rows the tests seed: written by the installation of the tests, at <see cref="Now"/>.</summary>
    private static readonly Audit Seeded = Audit.CreatedBy(By, Now);

    /// <summary>The trace of the grants the tests seed.</summary>
    private static readonly Stamp Granted = new(Now, By);

    /// <summary>The base, which every operation and every declared role of these tests belongs to.</summary>
    private Task SeedBaseAsync()
        => Applications.SaveAsync(new ApplicationRecord(BaseApplication.Code, new Dictionary<string, string> { ["en"] = "Stellaegis" }, "1.0.0", Seeded), Ct);

    private async Task SeedAsync()
    {
        await SeedBaseAsync();
        await Catalog.SaveAsync([new CatalogEntry(BaseApplication.Code, "inventory", "items.read", OperationKind.Read), new CatalogEntry(BaseApplication.Code, "inventory", "items.write", OperationKind.Write), new CatalogEntry(BaseApplication.Code, "billing", "invoices.read", OperationKind.Read)], Ct);
        await Roles.SaveAsync(new Role("reader", RoleScope.Compartment, RoleCategory.Business, "Reader", Declared: true, [On("items.read"), On("invoices.read")], AssignableRoles.None, Seeded, BaseApplication.Code), Ct);
        await Roles.SaveAsync(new Role("ops", RoleScope.Platform, RoleCategory.Administration, "Operations", Declared: false, [On("items.write")], AssignableRoles.None, Seeded), Ct);
        await Compartments.SaveAsync(new CompartmentRecord(Acme, "Acme SA", CompartmentStatus.Active, Seeded), Ct);
        await Compartments.SaveAsync(new CompartmentRecord(Globex, "Globex", CompartmentStatus.Active, Seeded), Ct);
        await Users.SaveAsync(new UserRecord(Jane, "jane@acme.test", "Jane Admin", UserStatus.Active, Seeded), Ct);
        await Users.SaveAsync(new UserRecord(John, "john@acme.test", "John Doe", UserStatus.Active, Seeded), Ct);
    }

    [Fact]
    public async Task Retiring_operations_takes_them_from_the_roles_then_the_catalogue_and_names_the_roles_touched()
    {
        await SeedAsync();

        Assert.Equal(["ops"], await Catalog.RetireAsync([On("items.write")], Ct));

        Assert.DoesNotContain(await Catalog.ListAsync(Ct), entry => entry.Operation == "items.write");
        Assert.Empty((await Roles.GetAsync("ops", Ct))!.Operations());
        Assert.Equal(["invoices.read", "items.read"], (await Roles.GetAsync("reader", Ct))!.Operations());
        Assert.Empty(await Catalog.RetireAsync([], Ct));
    }

    // ── What the schema guarantees ───────────────────────────────────────────

    [Fact]
    public async Task A_member_role_needs_the_membership_and_goes_with_it()
    {
        await SeedAsync();

        // Assigning a role to someone who is not a member is refused by the schema (the service refuses it before).
        await AssertRefusedAsync(() => Memberships.AssignRoleAsync(Jane, Acme, "reader", Granted, Ct), Refusal.MissingKey);

        await Memberships.AddAsync(Jane, Acme, Granted, Ct);
        await Memberships.AssignRoleAsync(Jane, Acme, "reader", Granted, Ct);
        await Memberships.AssignRoleAsync(Jane, Acme, "reader", new Stamp(Now.AddDays(1), Actor.Job("later")), Ct);   // again: nothing, the first grant stays
        var membership = Assert.Single(await Memberships.ListByUserAsync(Jane, Ct));
        Assert.Equal(["reader"], membership.Roles);
        Assert.Equal(Granted, membership.Granted);
        Assert.Equal("job:tests", await database.ScalarAsApplicationAsync<string>($"select granted_by from reg.member_roles where subject = '{Jane}' and role = 'reader'", Ct));

        await Memberships.RemoveAsync(Jane, Acme, Ct);
        Assert.Empty(await Memberships.ListByUserAsync(Jane, Ct));
        Assert.Empty(await Memberships.ListByRoleAsync("reader", Ct));
    }

    [Fact]
    public async Task A_role_still_held_is_not_deleted()
    {
        await SeedAsync();
        await Memberships.AddAsync(Jane, Acme, Granted, Ct);
        await Memberships.AssignRoleAsync(Jane, Acme, "reader", Granted, Ct);
        await Operators.AssignAsync(John, "ops", Granted, Ct);

        await AssertRefusedAsync(() => Roles.DeleteAsync("reader", Ct), Refusal.MissingKey);
        await AssertRefusedAsync(() => Roles.DeleteAsync("ops", Ct), Refusal.MissingKey);

        await Operators.UnassignAsync(John, "ops", Ct);
        await Roles.DeleteAsync("ops", Ct);
        Assert.Null(await Roles.GetAsync("ops", Ct));
        Assert.Empty(await Operators.ListAsync(Ct));
    }

    [Fact]
    public async Task The_record_of_the_installation_is_closed_to_the_application()
    {
        database.SkipWhenUnavailable();

        await AssertRefusedAsync(() => database.ExecuteAsApplicationAsync(
            $"insert into {Declaration.MigrationsTable} (version, script_name, checksum, applied_by) values (9, 'x', 'x', 'x')", Ct), Refusal.PermissionDenied);
    }

    // ── A role written whole or not at all ───────────────────────────────────

    [Fact]
    public async Task A_role_is_saved_with_its_operations_in_one_transaction()
    {
        await SeedAsync();

        var changed = Seeded.ModifiedBy(Actor.Parse("3f2504e04f8941d39a0c0305e82c3301"), Now.AddHours(1));
        await Roles.SaveAsync(new Role("reader", RoleScope.Compartment, RoleCategory.Business, "Reader of items", Declared: true, [On("items.read"), On("items.read")], AssignableRoles.None, changed, BaseApplication.Code), Ct);
        var role = (await Roles.GetAsync("reader", Ct))!;
        Assert.Equal("Reader of items", role.DisplayName);
        Assert.Equal(["items.read"], role.Operations());
        Assert.Equal(changed, role.Audit);   // the creation kept, the change recorded, both with their actor

        // An operation out of the catalogue fails the save, and the previous operations stay in place.
        await AssertRefusedAsync(() => Roles.SaveAsync(role with { Permissions = [On("items.read"), On("items.ship")] }, Ct), Refusal.MissingKey);
        Assert.Equal(["items.read"], (await Roles.GetAsync("reader", Ct))!.Operations());

        await Roles.SaveAsync(role with { Permissions = [] }, Ct);
        Assert.Empty((await Roles.GetAsync("reader", Ct))!.Operations());
    }

    [Fact]
    public async Task The_roles_are_listed_by_scope_with_their_operations()
    {
        await SeedAsync();

        var all = await Roles.ListAsync(null, Ct);
        Assert.Equal(["ops", "reader"], all.Select(r => r.Name));
        Assert.Equal(["invoices.read", "items.read"], all.Single(r => r.Name == "reader").Operations());
        Assert.True(all.Single(r => r.Name == "reader").Declared);
        Assert.Equal(["ops"], (await Roles.ListAsync(RoleScope.Platform, Ct)).Select(r => r.Name));
        Assert.Null(await Roles.GetAsync("nobody", Ct));
    }

    // ── The catalogue ────────────────────────────────────────────────────────

    [Fact]
    public async Task The_catalogue_is_recorded_again_without_removing_and_with_the_kind_updated()
    {
        await SeedAsync();

        await Catalog.SaveAsync([new CatalogEntry(BaseApplication.Code, "inventory", "items.read", OperationKind.Write), new CatalogEntry(BaseApplication.Code, "inventory", "items.purge", OperationKind.Delete)], Ct);

        var entries = await Catalog.ListAsync(Ct);
        Assert.Equal(["invoices.read", "items.purge", "items.read", "items.write"], entries.Select(e => e.Operation));
        Assert.Equal(OperationKind.Write, entries.Single(e => e.Operation == "items.read").Kind);
        Assert.Equal("billing", entries.Single(e => e.Operation == "invoices.read").Module);

        await Catalog.SaveAsync([], Ct);   // nothing to record: nothing happens
        Assert.Equal(4, (await Catalog.ListAsync(Ct)).Count);
    }

    // ── The readings by role, and the memberships without roles ──────────────

    [Fact]
    public async Task The_holders_of_a_role_are_read_with_every_role_they_hold()
    {
        await SeedAsync();
        await Roles.SaveAsync(new Role("accountant", RoleScope.Compartment, RoleCategory.Business, "Accountant", Declared: false, [On("invoices.read")], AssignableRoles.None, Seeded), Ct);
        await Memberships.AddAsync(Jane, Acme, Granted, Ct);
        await Memberships.AddAsync(Jane, Globex, Granted, Ct);
        await Memberships.AddAsync(John, Globex, Granted, Ct);
        await Memberships.AssignRoleAsync(Jane, Acme, "reader", Granted, Ct);
        await Memberships.AssignRoleAsync(John, Globex, "reader", Granted, Ct);
        await Memberships.AssignRoleAsync(John, Globex, "accountant", Granted, Ct);

        var holders = await Memberships.ListByRoleAsync("reader", Ct);
        Assert.Equal(2, holders.Count);
        Assert.Equal(["reader"], holders.Single(m => m.Subject == Jane).Roles);
        Assert.Equal(["accountant", "reader"], holders.Single(m => m.Subject == John).Roles);

        // A membership without a role is a membership still.
        var janes = await Memberships.ListByUserAsync(Jane, Ct);
        Assert.Equal([Acme, Globex], janes.Select(m => m.Compartment));
        Assert.Empty(janes.Single(m => m.Compartment == Globex).Roles);
        Assert.True(await Memberships.IsMemberAsync(Jane, Globex, Ct));
        Assert.False(await Memberships.IsMemberAsync(John, Acme, Ct));

        Assert.Equal(2, (await Memberships.ListByCompartmentAsync(Globex, Ct)).Count);
        await Memberships.RemoveCompartmentAsync(Globex, Ct);
        Assert.Empty(await Memberships.ListByCompartmentAsync(Globex, Ct));
        Assert.Single(await Memberships.ListByUserAsync(Jane, Ct));
    }

    [Fact]
    public async Task The_operators_are_read_by_role_and_as_a_whole()
    {
        await SeedAsync();
        await Roles.SaveAsync(new Role("super_admin", RoleScope.Platform, RoleCategory.Administration, "Platform administrator", Declared: true, [On("items.read"), On("items.write")], AssignableRoles.None, Seeded, BaseApplication.Code), Ct);
        await Operators.AssignAsync(Jane, "super_admin", Granted, Ct);
        await Operators.AssignAsync(Jane, "ops", Granted, Ct);
        await Operators.AssignAsync(John, "ops", Granted, Ct);
        await Operators.AssignAsync(John, "ops", Granted, Ct);   // again: nothing
        Assert.Equal("job:tests", await database.ScalarAsApplicationAsync<string>($"select granted_by from reg.operator_roles where subject = '{John}'", Ct));

        Assert.Equal(["ops", "super_admin"], await Operators.ListRolesAsync(Jane, Ct));
        Assert.Equal([Jane, John], await Operators.ListByRoleAsync("ops", Ct));
        var all = await Operators.ListAsync(Ct);
        Assert.Equal([Jane, John], all.Select(o => o.Subject));
        Assert.Equal(["ops"], all.Single(o => o.Subject == John).Roles);

        await Operators.UnassignAsync(John, "ops", Ct);
        Assert.Empty(await Operators.ListRolesAsync(John, Ct));
    }

    // ── Compartments and users ───────────────────────────────────────────────

    [Fact]
    public async Task A_compartment_and_a_user_are_saved_whole_and_their_status_replaced()
    {
        await SeedAsync();

        var acme = (await Compartments.GetAsync(Acme, Ct))!;
        Assert.Equal(new CompartmentRecord(Acme, "Acme SA", CompartmentStatus.Active, Seeded), acme);
        var terminated = acme with { DisplayName = "Acme", Status = CompartmentStatus.Terminated, Audit = acme.Audit.ModifiedBy(Actor.Parse(Jane), Now.AddDays(1)) };
        await Compartments.SaveAsync(terminated, Ct);
        Assert.Equal(terminated, await Compartments.GetAsync(Acme, Ct));
        Assert.Equal(Jane, await database.ScalarAsApplicationAsync<string>("select modified_by from reg.compartments where compartment = 'acme'", Ct));
        Assert.Equal("job:tests", await database.ScalarAsApplicationAsync<string>("select created_by from reg.compartments where compartment = 'acme'", Ct));
        Assert.Equal([Acme, Globex], (await Compartments.ListAsync(Ct)).Select(c => c.Compartment));
        Assert.Null(await Compartments.GetAsync(Compartment.Parse("nowhere"), Ct));

        var jane = (await Users.GetAsync(Jane, Ct))!;
        Assert.Equal(new UserRecord(Jane, "jane@acme.test", "Jane Admin", UserStatus.Active, Seeded), jane);
        await Users.SaveAsync(jane with { Email = "jane@globex.test", Status = UserStatus.Deactivated }, Ct);
        var saved = (await Users.GetAsync(Jane, Ct))!;
        Assert.Equal(("jane@globex.test", UserStatus.Deactivated), (saved.Email, saved.Status));
        Assert.Equal([Jane, John], (await Users.ListAsync(Ct)).Select(u => u.Subject));
        Assert.Null(await Users.GetAsync(Guid.NewGuid().ToString("N"), Ct));
    }

    [Fact]
    public async Task A_role_keeps_its_category_and_its_assignable_roles_and_a_role_named_there_is_not_deleted()
    {
        await SeedAsync();
        await Roles.SaveAsync(new Role("clerk", RoleScope.Compartment, RoleCategory.Business, "Clerk", Declared: false, [On("items.read")], AssignableRoles.None, Seeded), Ct);
        var manager = new Role("manager", RoleScope.Compartment, RoleCategory.Administration, "Manager", Declared: false, [On("items.read"), On("items.write")],
            new AssignableRoles(CompartmentRoleSelector.Business, false, ["manager", "clerk"]), Seeded);
        await Roles.SaveAsync(manager, Ct);

        var read = (await Roles.GetAsync("manager", Ct))!;
        Assert.Equal(RoleCategory.Administration, read.Category);
        Assert.Equal(CompartmentRoleSelector.Business, read.Assignable.Compartment);
        Assert.False(read.Assignable.AllPlatform);
        Assert.Equal(["clerk", "manager"], read.Assignable.Roles.Order());
        Assert.Equal(["items.read", "items.write"], read.Operations());   // the operations and the list do not multiply each other

        // A role named in a list is not deleted; the list goes with its role.
        await AssertRefusedAsync(() => Roles.DeleteAsync("clerk", Ct), Refusal.MissingKey);
        await Roles.SaveAsync(manager with { Assignable = AssignableRoles.Every(CompartmentRoleSelector.All) }, Ct);
        Assert.Empty((await Roles.GetAsync("manager", Ct))!.Assignable.Roles);
        await Roles.DeleteAsync("clerk", Ct);

        // The two platform selectors are kept apart, and a change replaces them.
        var security = new Role("security", RoleScope.Platform, RoleCategory.Administration, "Security", Declared: false, [],
            AssignableRoles.None with { LesserPlatform = true }, Seeded);
        await Roles.SaveAsync(security, Ct);
        var lesser = (await Roles.GetAsync("security", Ct))!.Assignable;
        Assert.True(lesser.LesserPlatform && !lesser.AllPlatform);
        await Roles.SaveAsync(security with { Assignable = AssignableRoles.Every(CompartmentRoleSelector.None, allPlatform: true) }, Ct);
        var all = (await Roles.GetAsync("security", Ct))!.Assignable;
        Assert.True(all.AllPlatform && !all.LesserPlatform);
        await Roles.DeleteAsync("manager", Ct);
        Assert.Null(await Roles.GetAsync("clerk", Ct));
    }

    [Fact]
    public async Task The_ownership_is_seated_once_and_transferred_at_once_or_not_at_all()
    {
        await SeedAsync();
        var initech = Compartment.Parse($"initech-{Guid.NewGuid():N}"[..20]);
        await Compartments.SaveAsync(new CompartmentRecord(initech, "Initech", CompartmentStatus.Active, Seeded), Ct);
        await Roles.SaveAsync(new Role(RegistryRoles.Owner, RoleScope.Compartment, RoleCategory.Administration, "Owner", Declared: true, [],
            AssignableRoles.Every(CompartmentRoleSelector.All), Seeded), Ct);

        Assert.True(await Compartments.SeatOwnerAsync(initech, Jane, Granted, Ct));
        Assert.False(await Compartments.SeatOwnerAsync(initech, John, Granted, Ct));
        Assert.Equal(Jane, (await Compartments.GetAsync(initech, Ct))!.Owner);
        await Compartments.SaveAsync(new CompartmentRecord(initech, "Initech SA", CompartmentStatus.Active, Seeded), Ct);
        Assert.Equal(Jane, (await Compartments.GetAsync(initech, Ct))!.Owner);   // a save never writes the owner
        await Memberships.AssignRoleAsync(Jane, initech, "reader", Granted, Ct);
        await Memberships.AddAsync(John, initech, Granted, Ct);

        var transfer = new OwnershipTransfer(initech, Jane, John, ["reader"], Granted, Now.AddDays(7));
        await Compartments.SaveTransferAsync(transfer, Ct);
        var read = (await Compartments.GetTransferAsync(initech, Ct))!;
        Assert.Equal((Jane, John, Now.AddDays(7)), (read.From, read.To, read.ExpiresAt));
        Assert.Equal(["reader"], read.Kept);

        // From a stale owner, nothing is written.
        Assert.False(await Compartments.TransferOwnershipAsync(transfer with { From = John, To = Jane }, [], Granted, Ct));
        Assert.Equal(Jane, (await Compartments.GetAsync(initech, Ct))!.Owner);

        Assert.True(await Compartments.TransferOwnershipAsync(transfer, ["reader"], Granted, Ct));
        Assert.Equal(John, (await Compartments.GetAsync(initech, Ct))!.Owner);
        var members = (await Memberships.ListByCompartmentAsync(initech, Ct)).ToDictionary(m => m.Subject);
        Assert.Equal([RegistryRoles.Owner], members[John].Roles);
        Assert.Empty(members[Jane].Roles);
        Assert.Null(await Compartments.GetTransferAsync(initech, Ct));
    }

    private IInvitationStore InvitationStore => Host.Services.GetRequiredService<IInvitationStore>();

    [Fact]
    public async Task An_invitation_is_kept_by_the_hash_of_its_token_accepted_once_and_purged_when_dead()
    {
        await SeedAsync();
        Invitation Issued(string email, DateTimeOffset expiresAt) => new(Guid.NewGuid(), Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()).PadRight(64, '0'),
            Acme, email, ["reader", "accountant"], false, InvitationDelivery.Hand, Granted, expiresAt);
        var live = Issued("nina@acme.test", Now.AddDays(7));
        await InvitationStore.InsertAsync(live, Ct);

        var read = (await InvitationStore.GetByHashAsync(live.TokenHash, Ct))!;
        Assert.Equal((live.InvitationId, "nina@acme.test", InvitationDelivery.Hand, Now.AddDays(7)), (read.InvitationId, read.Email, read.Delivery, read.ExpiresAt));
        Assert.Equal(["accountant", "reader"], read.Roles.Order(StringComparer.Ordinal));
        Assert.Equal(live.InvitationId, (await InvitationStore.GetAsync(live.InvitationId, Ct))!.InvitationId);

        Assert.True(await InvitationStore.TryAcceptAsync(live.TokenHash, Jane, Now.AddDays(1), Ct));
        Assert.False(await InvitationStore.TryAcceptAsync(live.TokenHash, John, Now.AddDays(1), Ct));
        Assert.False(await InvitationStore.RevokeAsync(live.InvitationId, Granted, Ct));
        Assert.Equal(Jane, (await InvitationStore.GetAsync(live.InvitationId, Ct))!.AcceptedBy);

        var lapsed = Issued("ola@acme.test", Now.AddDays(1));
        await InvitationStore.InsertAsync(lapsed, Ct);
        Assert.False(await InvitationStore.TryAcceptAsync(lapsed.TokenHash, John, Now.AddDays(2), Ct));
        Assert.Equal(1, await InvitationStore.DeleteDeadBeforeAsync(Now.AddDays(40), Ct));
        Assert.Equal([live.InvitationId], (await InvitationStore.ListByCompartmentAsync(Acme, Ct)).Select(i => i.InvitationId));
    }

    private IPendingActStore Acts => Host.Services.GetRequiredService<IPendingActStore>();

    [Fact]
    public async Task A_hand_delivery_is_spent_once_validated_by_its_author_for_its_person_before_it_lapses()
    {
        await SeedAsync();
        var act = new PendingAct(Guid.NewGuid(), PendingActKind.HandDelivery, Jane, null, null, null, null, Granted, Now.AddDays(7));
        await Acts.InsertAsync(act, Ct);
        Assert.Equal((PendingActKind.HandDelivery, Jane), ((await Acts.GetAsync(act.ActId, Ct))!.Kind, (await Acts.GetAsync(act.ActId, Ct))!.Subject));

        Assert.False(await Acts.TryConsumeAsync(act.ActId, PendingActKind.HandDelivery, Jane, By, Now.AddDays(1), Ct));   // not validated yet
        Assert.True(await Acts.MarkValidatedAsync(act.ActId, new Stamp(Now, Actor.Parse("validator")), Ct));
        Assert.False(await Acts.TryConsumeAsync(act.ActId, PendingActKind.HandDelivery, John, By, Now.AddDays(1), Ct));                     // another person
        Assert.False(await Acts.TryConsumeAsync(act.ActId, PendingActKind.HandDelivery, Jane, Actor.Parse("other"), Now.AddDays(1), Ct));  // another author
        Assert.False(await Acts.TryConsumeAsync(act.ActId, PendingActKind.HandDelivery, Jane, By, Now.AddDays(8), Ct));                     // lapsed
        Assert.True(await Acts.TryConsumeAsync(act.ActId, PendingActKind.HandDelivery, Jane, By, Now.AddDays(1), Ct));
        Assert.False(await Acts.TryConsumeAsync(act.ActId, PendingActKind.HandDelivery, Jane, By, Now.AddDays(1), Ct));                     // spent
        Assert.NotNull((await Acts.GetAsync(act.ActId, Ct))!.ConsumedAt);
    }

    [Fact]
    public async Task An_act_waits_with_its_definition_and_closes_once_and_a_rescue_seats_another_owner_at_once()
    {
        await SeedAsync();
        var definition = new RoleDefinition(RoleCategory.Administration, "Manager", [On("items.read")], new AssignableRoles(CompartmentRoleSelector.Business, false, ["reader"]));
        var act = new PendingAct(Guid.NewGuid(), PendingActKind.RoleDefinition, null, "manager", null, RoleScope.Compartment, definition, Granted, Now.AddDays(7));
        await Acts.InsertAsync(act, Ct);

        var read = (await Acts.GetAsync(act.ActId, Ct))!;
        Assert.Equal((PendingActKind.RoleDefinition, "manager", RoleScope.Compartment), (read.Kind, read.Role, read.Scope));
        Assert.Equal((RoleCategory.Administration, "Manager"), (read.Definition!.Category, read.Definition.DisplayName));
        Assert.Equal(CompartmentRoleSelector.Business, read.Definition.Assignable!.Compartment);
        Assert.Equal(["reader"], read.Definition.Assignable.Roles);
        Assert.True(await Acts.MarkValidatedAsync(act.ActId, Granted, Ct));
        Assert.False(await Acts.MarkRejectedAsync(act.ActId, Granted, Ct));
        Assert.NotNull((await Acts.GetAsync(act.ActId, Ct))!.Validated);
        Assert.False(read.Definition.Assignable.LesserPlatform);
        var platform = act with { ActId = Guid.NewGuid(), Role = "security", Scope = RoleScope.Platform, Definition = definition with { Assignable = AssignableRoles.None with { LesserPlatform = true } } };
        await Acts.InsertAsync(platform, Ct);
        Assert.True((await Acts.GetAsync(platform.ActId, Ct))!.Definition!.Assignable!.LesserPlatform);

        var rescue = new PendingAct(Guid.NewGuid(), PendingActKind.OwnershipRescue, John, null, Acme, null, null, Granted, Now.AddDays(7));
        await Acts.InsertAsync(rescue, Ct);
        Assert.Contains(await Acts.ListAsync(Ct), a => a.ActId == rescue.ActId && a.Compartment == Acme);

        await Roles.SaveAsync(new Role(RegistryRoles.Owner, RoleScope.Compartment, RoleCategory.Administration, "Owner", Declared: true, [],
            AssignableRoles.Every(CompartmentRoleSelector.All), Seeded), Ct);
        Assert.True(await Compartments.SeatOwnerAsync(Acme, Jane, Granted, Ct));
        await Memberships.AssignRoleAsync(Jane, Acme, "reader", Granted, Ct);
        Assert.True(await Compartments.RescueOwnershipAsync(Acme, John, Granted, Ct));
        Assert.Equal(John, (await Compartments.GetAsync(Acme, Ct))!.Owner);
        var members = (await Memberships.ListByCompartmentAsync(Acme, Ct)).ToDictionary(m => m.Subject, m => m.Roles);
        Assert.Equal([RegistryRoles.Owner], members[John]);
        Assert.Equal(["reader"], members[Jane]);
        Assert.False(await Compartments.RescueOwnershipAsync(Compartment.Parse("nowhere"), John, Granted, Ct));
    }

    [Fact]
    public async Task The_catalogue_keeps_what_a_module_declares_sensitive_and_what_the_installation_hardened()
    {
        await SeedBaseAsync();
        await Catalog.SaveAsync([new CatalogEntry(BaseApplication.Code, "payroll", "payroll.pay", OperationKind.Write, DeclaredSecondFactor: true), new CatalogEntry(BaseApplication.Code, "payroll", "payroll.read", OperationKind.Read)], Ct);
        // A list written out longer than the 4000 characters of a string parameter: its last operation is not cut.
        Permission[] many = [.. Enumerable.Range(0, 300).Select(i => On($"module{i:000}.operation_{i:000}")), On("payroll.read")];
        await Catalog.HardenAsync(many, Ct);
        await Catalog.SaveAsync([new CatalogEntry(BaseApplication.Code, "payroll", "payroll.read", OperationKind.Read)], Ct);   // a new recording unsets nothing

        var entries = (await Catalog.ListAsync(Ct)).Where(entry => entry.Module == "payroll").ToDictionary(entry => entry.Operation);
        Assert.Equal((true, false, true), (entries["payroll.pay"].DeclaredSecondFactor, entries["payroll.pay"].HardenedSecondFactor, entries["payroll.pay"].RequiresSecondFactor));
        Assert.Equal((false, true, true), (entries["payroll.read"].DeclaredSecondFactor, entries["payroll.read"].HardenedSecondFactor, entries["payroll.read"].RequiresSecondFactor));
    }
}
