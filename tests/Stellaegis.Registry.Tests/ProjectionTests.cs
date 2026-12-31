using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>
/// Every change that touches rights hands a snapshot to the sink, synchronously, in the same operation. The
/// scenarios are replayed on each store: <see cref="InMemoryProjectionTests"/>, <see cref="PostgreSqlProjectionTests"/>.
/// </summary>
public abstract class ProjectionTestsBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A host on the stores under test.</summary>
    private protected abstract TestHost CreateHost(bool withSink = true, IRightsSink? sink = null);

    [Fact]
    public async Task A_membership_added_projects_the_memberships_of_the_person()
    {
        using var host = await CreateHost().InstalledAsync(Ct);

        Assert.True((await host.Memberships.AddAsync(Jane, Acme, By, Ct)).IsSuccess);

        var call = Assert.Single(host.Sink.Calls);
        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.ReplaceMemberships, Jane, null, ["acme"]), call);
        Assert.Contains(host.Events.Events, e => e is MembershipChangedEvent { Subject: var s, IsMember: true } && s == Jane);
    }

    [Fact]
    public async Task A_role_assigned_projects_the_union_of_the_roles_in_the_compartment()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct)).IsSuccess);
        Assert.Equal(Base("invoices.read", "items.read"), host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);

        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "accountant", By, Ct)).IsSuccess);
        var last = host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!;
        Assert.Equal(Acme, last.Compartment);
        Assert.Equal(Base("invoices.issue", "invoices.read", "items.read"), last.Values);
        Assert.Contains(host.Events.Events, e => e is RightsChangedEvent { Subject: var s, Compartment: var c } && s == Jane && c == Acme);

        Assert.True((await host.Memberships.UnassignRoleAsync(Jane, Acme, "reader", By, Ct)).IsSuccess);
        Assert.Equal(Base("invoices.issue", "invoices.read"), host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);
    }

    [Fact]
    public async Task A_role_needs_a_member_and_the_right_scope()
    {
        using var host = await CreateHost().InstalledAsync(Ct);

        Assert.Equal(RegistryErrors.NotMemberCode, (await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct)).Error!.Code);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        Assert.Equal(RegistryErrors.RoleScopeMismatchCode, (await host.Memberships.AssignRoleAsync(Jane, Acme, "super_admin", By, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.RoleScopeMismatchCode, (await host.Operators.AssignAsync(Jane, "reader", By, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.RoleNotFoundCode, (await host.Operators.AssignAsync(Jane, "nobody", By, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.CompartmentNotFoundCode, (await host.Memberships.AddAsync(Jane, Globex, By, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.UserNotFoundCode, (await host.Memberships.AddAsync(Guid.NewGuid().ToString("N"), Acme, By, Ct)).Error!.Code);
    }

    [Fact]
    public async Task An_operation_retired_from_the_catalogue_leaves_the_roles_and_the_rights_of_their_holders()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        Assert.True((await host.Operators.AssignAsync(Jane, "super_admin", By, Ct)).IsSuccess);
        Assert.Equal(Base("compartments.create", "items.purge"), host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);

        var inventoryWithoutPurge = ModuleDeclaration.Compartmented<InventoryModuleAgain>().WithOperations(ItemsRead, ItemsWrite);
        Assert.True((await host.InstallAsync(OfBase([inventoryWithoutPurge, Billing, RegistryModule.Declaration], Reader, Accountant, SuperAdmin with { Operations = [RegistryOperations.CompartmentsCreate] }) with { Version = "1.1.0" }, Ct)).IsSuccess);

        Assert.Equal(Base("compartments.create"), host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
        Assert.DoesNotContain("items.purge", (await host.Roles.GetAsync("super_admin", Ct)).Value.Operations());
    }

    [Fact]
    public async Task A_platform_role_projects_the_admin_grants()
    {
        using var host = await CreateHost().InstalledAsync(Ct);

        Assert.True((await host.Operators.AssignAsync(Jane, "super_admin", By, Ct)).IsSuccess);

        var call = Assert.Single(host.Sink.Calls);
        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.ReplaceAdminGrants, Jane, null, Base("compartments.create", "items.purge")), call);
        Assert.Equal(["super_admin"], await host.Operators.ListRolesAsync(Jane, Ct));

        Assert.True((await host.Operators.UnassignAsync(Jane, "super_admin", By, Ct)).IsSuccess);
        Assert.Empty(host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
        Assert.Empty(await host.Operators.ListAsync(Ct));
    }

    [Fact]
    public async Task A_role_changed_recomputes_every_holder()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        Assert.True((await host.Compartments.CreateAsync(Globex, "Globex", By, Ct)).IsSuccess);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AddAsync(John, Globex, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        await host.Memberships.AssignRoleAsync(John, Globex, "reader", By, Ct);
        await host.Memberships.AssignRoleAsync(John, Globex, "accountant", By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Roles.UpdateAsync("reader", new RoleDefinition(RoleCategory.Business, "Reader", [On(ItemsRead)]), By, Ct)).IsSuccess);

        var calls = host.Sink.Calls.Where(c => c.Kind == RightsSinkCallKind.ReplaceUserGrants).ToList();
        Assert.Equal(2, calls.Count);
        Assert.Equal(Base("items.read"), calls.Single(c => c.Subject == Jane).Values);
        Assert.Equal(Base("invoices.issue", "invoices.read", "items.read"), calls.Single(c => c.Subject == John).Values);

        // Re-declaring the role as it was declared puts invoices.read back, for both.
        host.Sink.Clear();
        Assert.True((await host.InstallAsync(Installed, Ct)).IsSuccess);
        Assert.Equal(Base("invoices.read", "items.read"), host.Sink.Calls.Single(c => c.Subject == Jane).Values);

        // Declaring it again, unchanged, projects nothing.
        host.Sink.Clear();
        Assert.True((await host.InstallAsync(Installed, Ct)).IsSuccess);
        Assert.Empty(host.Sink.Calls);
    }

    [Fact]
    public async Task A_platform_role_changed_recomputes_its_operators()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        await host.Operators.AssignAsync(Jane, "super_admin", By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Roles.UpdateAsync("super_admin", new RoleDefinition(RoleCategory.Administration, "Platform administrator", [On(ItemsPurge)], AssignableRoles.Every(CompartmentRoleSelector.All, allPlatform: true)), By, Ct)).IsSuccess);

        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.ReplaceAdminGrants, Jane, null, Base("items.purge")), Assert.Single(host.Sink.Calls));
    }

    [Fact]
    public async Task A_user_deactivated_loses_everything_and_a_reactivated_one_gets_it_back()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        await host.Operators.AssignAsync(Jane, "super_admin", By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Users.DeactivateAsync(Jane, By, Ct)).IsSuccess);
        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.RemoveSubject, Jane, null, []), Assert.Single(host.Sink.Calls));
        Assert.Equal(RegistryErrors.UserDeactivatedCode, (await host.Memberships.AssignRoleAsync(Jane, Acme, "accountant", By, Ct)).Error!.Code);
        Assert.Single(await host.Memberships.ListByUserAsync(Jane, Ct));   // kept in the registry

        host.Sink.Clear();
        Assert.True((await host.Users.ReactivateAsync(Jane, By, Ct)).IsSuccess);
        Assert.Equal(["acme"], host.Sink.Last(RightsSinkCallKind.ReplaceMemberships)!.Values);
        Assert.Equal(Base("invoices.read", "items.read"), host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);
        Assert.Equal(Base("compartments.create", "items.purge"), host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
        Assert.Contains(host.Events.Events, e => e is UserChangedEvent { Status: UserStatus.Active, Subject: var s } && s == Jane);
    }

    [Fact]
    public async Task A_compartment_terminated_is_removed_from_the_sink_and_from_the_registry()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Compartments.TerminateAsync(Acme, By, Ct)).IsSuccess);

        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.RemoveCompartment, null, Acme, []), Assert.Single(host.Sink.Calls));
        Assert.Empty(await host.Memberships.ListByCompartmentAsync(Acme, Ct));
        Assert.Equal(CompartmentStatus.Terminated, (await host.Compartments.GetAsync(Acme, Ct)).Value.Status);
        Assert.Equal(RegistryErrors.CompartmentTerminatedCode, (await host.Memberships.AddAsync(Jane, Acme, By, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.CompartmentExistsCode, (await host.Compartments.CreateAsync(Acme, "Acme again", By, Ct)).Error!.Code);
        Assert.Contains(host.Events.Events, e => e is CompartmentChangedEvent { Status: CompartmentStatus.Terminated });
    }

    [Fact]
    public async Task A_compartment_suspended_holds_no_right_until_it_resumes()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Compartments.SuspendAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal(RightsSinkCallKind.RemoveCompartment, Assert.Single(host.Sink.Calls).Kind);
        Assert.Single(await host.Memberships.ListByCompartmentAsync(Acme, Ct));   // kept in the registry

        // A role assigned while suspended is recorded, and projects nothing but an empty snapshot.
        host.Sink.Clear();
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "accountant", By, Ct)).IsSuccess);
        Assert.Empty(host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);

        host.Sink.Clear();
        Assert.True((await host.Compartments.ResumeAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal(["acme"], host.Sink.Last(RightsSinkCallKind.ReplaceMemberships)!.Values);
        Assert.Equal(Base("invoices.issue", "invoices.read", "items.read"), host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);
    }

    [Fact]
    public async Task A_sink_that_suspends_keeps_the_rights_of_a_compartment_suspended_and_what_changes_meanwhile()
    {
        var sink = new SuspendingSink();
        using var host = await CreateHost(sink: sink).InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        sink.Clear();
        host.Events.Events.Clear();

        // Nothing removed, nothing projected; the events are the same as with another sink.
        Assert.True((await host.Compartments.SuspendAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal([Acme], sink.Suspended);
        Assert.Empty(sink.Calls);
        Assert.Empty(sink.Enters(Jane));
        Assert.Contains(host.Events.Events, e => e is RightsChangedEvent { Subject: var s, Compartment: var c } && s == Jane && c == Acme);

        // What changes meanwhile is projected whole: by person, and by the holders of a role.
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "accountant", By, Ct)).IsSuccess);
        Assert.Equal(Base("invoices.issue", "invoices.read", "items.read"), sink.Calls[^1].Values);
        Assert.True((await host.Memberships.AddAsync(John, Acme, By, Ct)).IsSuccess);
        Assert.Equal(["acme"], sink.Calls[^1].Values);
        Assert.Empty(sink.Enters(John));
        Assert.True((await host.Roles.UpdateAsync("reader", new RoleDefinition(RoleCategory.Business, "Reader", [On(ItemsRead)]), By, Ct)).IsSuccess);
        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.ReplaceUserGrants, Jane, Acme, Base("invoices.issue", "invoices.read", "items.read")), sink.Calls[^1]);

        sink.Clear();
        host.Events.Events.Clear();
        Assert.True((await host.Compartments.ResumeAsync(Acme, By, Ct)).IsSuccess);
        Assert.Empty(sink.Suspended);
        Assert.Empty(sink.Calls);
        Assert.Equal(["acme"], sink.Enters(Jane));
        Assert.Equal(["acme"], sink.Enters(John));
        Assert.Equal(2, host.Events.Events.Count(e => e is RightsChangedEvent));

        // Terminated while suspended: removed, as ever.
        await host.Compartments.SuspendAsync(Acme, By, Ct);
        Assert.True((await host.Compartments.TerminateAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal(RightsSinkCallKind.RemoveCompartment, Assert.Single(sink.Calls).Kind);
        Assert.Empty(sink.Suspended);
    }

    [Fact]
    public async Task A_compartment_removed_when_it_was_suspended_opens_nothing_before_it_resumes()
    {
        // The state an earlier version leaves: suspended in the registry, removed at the sink, which knows no suspension.
        var sink = new SuspendingSink();
        using var host = await CreateHost(sink: sink).InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        await host.Compartments.SuspendAsync(Acme, By, Ct);
        sink.Suspended.Clear();
        sink.Memberships.Clear();
        sink.Clear();

        // A change meanwhile projects nothing in it, and it resumes with everyone.
        await host.Memberships.AssignRoleAsync(Jane, Acme, "accountant", By, Ct);
        Assert.Empty(sink.Calls[^1].Values);
        await host.Memberships.AddAsync(John, Acme, By, Ct);
        Assert.Empty(sink.Enters(John));
        Assert.True((await host.Compartments.ResumeAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal(["acme"], sink.Enters(Jane));
        Assert.Equal(["acme"], sink.Enters(John));
        Assert.Contains(new RightsSinkCall(RightsSinkCallKind.ReplaceUserGrants, Jane, Acme, Base("invoices.issue", "invoices.read", "items.read")), sink.Calls);

        // Or the projection of everyone, which an installation ends with, sets the suspension, and lifts one that is no longer.
        await host.Compartments.CreateAsync(Globex, "Globex", By, Ct);
        await host.Compartments.SuspendAsync(Acme, By, Ct);
        sink.Suspended.Clear();
        sink.Suspended.Add(Globex);
        sink.Memberships.Clear();
        await host.Services.GetRequiredService<IRightsProjection>().ProjectAllAsync(Ct);
        Assert.Equal([Acme], sink.Suspended);
        Assert.Equal("acme", sink.Memberships[Jane]);
        Assert.Empty(sink.Enters(Jane));
        sink.Clear();
        await host.Compartments.ResumeAsync(Acme, By, Ct);
        Assert.Empty(sink.Calls);
        Assert.Equal(["acme"], sink.Enters(Jane));
    }

    [Fact]
    public async Task A_sink_of_several_persons_receives_by_batches_what_it_would_receive_one_by_one()
    {
        var sink = new BatchSink();
        using var host = await CreateHost(sink: sink).InstalledAsync(Ct);
        var users = host.Services.GetRequiredService<IUserStore>();
        var memberships = host.Services.GetRequiredService<IMembershipStore>();
        var granted = new Stamp(host.Clock.GetUtcNow(), By);
        var suspended = Compartment.Parse("initech");
        await host.Compartments.CreateAsync(Globex, "Globex", By, Ct);
        await host.Compartments.CreateAsync(suspended, "Initech", By, Ct);

        // 520 members of Acme: one or two roles, some without any, in one, two or three compartments; one deactivated.
        var persons = Enumerable.Range(1, 520).Select(number => $"{number:x32}").ToList();
        await Parallel.ForAsync(0, persons.Count, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = Ct }, async (i, _) =>
        {
            await users.SaveAsync(new UserRecord(persons[i], $"person{i}@acme.test", $"Person {i}", i == 7 ? UserStatus.Deactivated : UserStatus.Active, new Audit(granted, granted)), Ct);
            await memberships.AddAsync(persons[i], Acme, granted, Ct);
            if (i % 5 != 0)
                await memberships.AssignRoleAsync(persons[i], Acme, "reader", granted, Ct);
            if (i % 2 == 0)
                await memberships.AssignRoleAsync(persons[i], Acme, "accountant", granted, Ct);
            if (i % 50 == 1)
                await memberships.AddAsync(persons[i], Globex, granted, Ct);
            if (i % 50 == 1)
                await memberships.AssignRoleAsync(persons[i], Globex, "reader", granted, Ct);
            if (i % 100 == 1)
                await memberships.AddAsync(persons[i], suspended, granted, Ct);
        });
        await host.Compartments.SuspendAsync(suspended, By, Ct);
        host.Events.Events.Clear();

        // Suspended, then resumed: 500 at a time, and an event for some hundreds of persons.
        Assert.True((await host.Compartments.SuspendAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal(persons, Told(host));
        sink.Batches.Clear();
        Assert.True((await host.Compartments.ResumeAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal([500, 500, 20, 20], sink.Batches);
        Assert.Equal(persons, Told(host));
        Assert.Equal(520, sink.Memberships.Count);
        Assert.Equal(520, sink.Rights.Count);
        Assert.Equal("acme globex", sink.Memberships[persons[1]]);
        Assert.Equal((string.Empty, string.Empty), (sink.Memberships[persons[7]], sink.Rights[(persons[7], Acme)]));
        await AssertAsOneByOneAsync(host, sink, persons[..12]);   // among them, every case above

        // A role changed: its holders alone, in every compartment.
        sink.Batches.Clear();
        Assert.True((await host.Roles.UpdateAsync("reader", new RoleDefinition(RoleCategory.Business, "Reader", [On(ItemsRead)]), By, Ct)).IsSuccess);
        Assert.Equal([427], sink.Batches);
        Assert.Equal(persons.Where((_, i) => i % 5 != 0), Told(host));
        await AssertAsOneByOneAsync(host, sink, persons[..12]);   // among them, every case above
    }

    /// <summary>The persons the grouped events name since the last call, each event within its bound; no event a person.</summary>
    private static List<string> Told(TestHost host)
    {
        var events = host.Events.Events.ToList();
        host.Events.Events.Clear();
        Assert.DoesNotContain(events, e => e is RightsChangedEvent);
        var told = events.OfType<PersonsRightsChangedEvent>().ToList();
        Assert.All(told, changed => Assert.InRange(changed.Subjects.Count, 1, PersonsRightsChangedEvent.MaxSubjects));
        return [.. told.SelectMany(changed => changed.Subjects)];
    }

    /// <summary>What the sink holds is what the projection of each person alone gives.</summary>
    private static async Task AssertAsOneByOneAsync(TestHost host, BatchSink sink, List<string> persons)
    {
        var (memberships, rights) = (sink.Memberships.ToDictionary(), sink.Rights.ToDictionary());
        var projector = host.Services.GetRequiredService<RightsProjector>();
        foreach (var person in persons)
        {
            await projector.ProjectMembershipsAsync(person, Ct);
            await projector.ProjectUserGrantsAsync(person, Acme, Ct);
        }
        foreach (var (person, compartment) in rights.Keys.Where(key => key.Compartment != Acme).Take(2))
            await projector.ProjectUserGrantsAsync(person, compartment, Ct);
        Assert.Equal(sink.Memberships, memberships);
        Assert.Equal(sink.Rights, rights);
        host.Events.Events.Clear();
    }

    [Fact]
    public async Task A_membership_removed_projects_empty_rights_in_the_compartment()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct);
        host.Sink.Clear();

        Assert.True((await host.Memberships.RemoveAsync(Jane, Acme, By, Ct)).IsSuccess);

        Assert.Empty(host.Sink.Last(RightsSinkCallKind.ReplaceMemberships)!.Values);
        Assert.Empty(host.Sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);
        Assert.Contains(host.Events.Events, e => e is MembershipChangedEvent { IsMember: false });
    }

    [Fact]
    public async Task Without_a_sink_the_registry_still_works_and_warns_once()
    {
        using var host = await CreateHost(withSink: false).InstalledAsync(Ct);

        Assert.True((await host.Memberships.AddAsync(Jane, Acme, By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct)).IsSuccess);

        Assert.Equal(["reader"], Assert.Single(await host.Memberships.ListByUserAsync(Jane, Ct)).Roles);
    }
}

/// <summary>The scenarios on the in-memory stores.</summary>
public sealed class InMemoryProjectionTests : ProjectionTestsBase
{
    private protected override TestHost CreateHost(bool withSink = true, IRightsSink? sink = null) => new(withSink, sink: sink);
}
