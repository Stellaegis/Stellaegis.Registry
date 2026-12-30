using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>
/// The invitation of an operator: proposed by one person, decided by another before any link exists, sent or collected by
/// its author, then accepted. The scenarios run on the stores in memory and on each engine.
/// </summary>
public abstract class OperatorInvitationTestsBase
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected abstract TestHost CreateHost(Action<IServiceCollection> configure);

    private static readonly string Nina = Guid.Parse("5b6c7d8e-9f01-4a2b-8c3d-4e5f60718293").ToString("N");
    private static readonly string Paul = Guid.Parse("6c7d8e9f-0a1b-4c2d-8e3f-5a6b7c8d9e0f").ToString("N");
    private static readonly Actor AsJohn = Actor.Parse(John);
    private static readonly Actor AsNina = Actor.Parse(Nina);

    /// <summary>John the super administrator, Nina the security manager, Jane a user; the five roles of the base.</summary>
    private async Task<(TestHost Host, CapturingInvitationSender Sender)> PlatformAsync()
    {
        var sender = new CapturingInvitationSender();
        var host = CreateHost(services =>
        {
            services.AddSingleton<IInvitationSender>(sender);
            services.Configure<RegistryOptions>(options => options.Invitations.HandDelivery = true);
        });
        Assert.True((await host.InstallAsync(BaseApplication.Manifest("8.0.0", [RegistryModule.Declaration]), Ct)).IsSuccess);
        foreach (var (subject, email) in new[] { (John, "john@acme.test"), (Nina, "nina@acme.test"), (Jane, "jane@acme.test") })
            Assert.True((await host.Users.RecordAsync(subject, email, email, By, Ct)).IsSuccess);
        Assert.True((await host.Operators.AssignAsync(John, PlatformRoles.SuperAdmin, By, Ct)).IsSuccess);
        Assert.True((await host.Operators.AssignAsync(Nina, PlatformRoles.SecurityManager, By, Ct)).IsSuccess);
        host.Sink.Clear();
        host.Events.Events.Clear();
        return (host, sender);
    }

    private static IInvitations Invitations(TestHost host) => host.Services.GetRequiredService<IInvitations>();

    private static IValidations Validations(TestHost host) => host.Services.GetRequiredService<IValidations>();

    private static async Task<PendingAct> ProposedAsync(TestHost host, InvitationDelivery delivery, string role = PlatformRoles.Support, string email = "Paul@Acme.test ")
    {
        var invited = await Invitations(host).InviteOperatorAsync(email, [role], delivery, AsJohn, Ct);
        Assert.True(invited.IsSuccess, invited.Error?.ToString());
        return invited.Value.Pending!;
    }

    [Fact]
    public async Task Nothing_is_sent_before_a_second_person_decides_and_the_person_who_accepts_is_an_operator_at_once()
    {
        var (host, sender) = await PlatformAsync();
        using var _ = host;

        var act = await ProposedAsync(host, InvitationDelivery.Email);
        Assert.Equal(PendingActKind.OperatorInvitation, act.Kind);
        var listed = Assert.Single(await Validations(host).ListAsync(Ct));   // whoever decides reads what they decide
        Assert.Equal(("paul@acme.test", InvitationDelivery.Email), (listed.Invitation!.Email, listed.Invitation.Delivery));
        Assert.Equal([PlatformRoles.Support], listed.Invitation.Roles);
        Assert.Empty(sender.Sent);
        Assert.Empty(await Invitations(host).ListOperatorsAsync(Ct));
        Assert.Equal(RegistryErrors.OwnActCode, (await Validations(host).ValidateAsync(act.ActId, AsJohn, ValidationChannel.Screen, Ct)).Error!.Code);

        Assert.True((await Validations(host).ValidateAsync(act.ActId, AsNina, ValidationChannel.Screen, Ct)).IsSuccess);
        var message = Assert.Single(sender.Sent);
        Assert.Equal(("paul@acme.test", null, null), (message.Email, message.Compartment, message.CompartmentName));
        var invitation = Assert.Single(await Invitations(host).ListOperatorsAsync(Ct));
        Assert.Equal((null, AsJohn, AsNina), (invitation.Compartment, invitation.Issued.By, invitation.Validated!.By));
        Assert.Equal(RegistryErrors.ActNotFoundCode, (await Invitations(host).CollectOperatorLinkAsync(act.ActId, AsJohn, Ct)).Error!.Code);   // sent: nothing to hand over

        Assert.True((await host.Users.RecordAsync(Paul, "paul@acme.test", "Paul", Actor.Parse(Paul), Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.InvitationStaleCode, (await Invitations(host).AcceptAsync(message.Token, Paul, emailVerified: false, Ct)).Error!.Code);
        Assert.True((await Invitations(host).AcceptAsync(message.Token, Paul, emailVerified: true, Ct)).IsSuccess);
        Assert.Equal([PlatformRoles.Support], await host.Operators.ListRolesAsync(Paul, Ct));
        Assert.Contains("stellaegis:operators.read", host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
        Assert.Contains(host.Events.Events, e => e is InvitationAcceptedEvent { Compartment: null } accepted && accepted.Subject == Paul && accepted.By == AsJohn);
        Assert.Equal(RegistryErrors.InvitationInvalidCode, (await Invitations(host).AcceptAsync(message.Token, Paul, true, Ct)).Error!.Code);
    }

    [Fact]
    public async Task A_link_handed_over_is_collected_once_by_its_author_once_validated()
    {
        var (host, sender) = await PlatformAsync();
        using var _ = host;
        var act = await ProposedAsync(host, InvitationDelivery.Hand);

        Assert.Equal(RegistryErrors.ActNotValidatedCode, (await Invitations(host).CollectOperatorLinkAsync(act.ActId, AsJohn, Ct)).Error!.Code);
        Assert.True((await Validations(host).ValidateAsync(act.ActId, AsNina, ValidationChannel.Screen, Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.ActNotFoundCode, (await Invitations(host).CollectOperatorLinkAsync(act.ActId, AsNina, Ct)).Error!.Code);

        var issued = await Invitations(host).CollectOperatorLinkAsync(act.ActId, AsJohn, Ct);
        Assert.True(issued.IsSuccess, issued.Error?.ToString());
        Assert.Equal(RegistryErrors.ActClosedCode, (await Invitations(host).CollectOperatorLinkAsync(act.ActId, AsJohn, Ct)).Error!.Code);
        Assert.Empty(sender.Sent);
        Assert.Equal(AsNina, issued.Value.Invitation.Validated!.By);
        Assert.Equal("paul@acme.test", (await Invitations(host).PreviewAsync(issued.Value.Token!, Ct)).Value.Email);

        Assert.True((await Invitations(host).RevokeAsync(issued.Value.Invitation.InvitationId, AsJohn, Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.InvitationInvalidCode, (await Invitations(host).PreviewAsync(issued.Value.Token!, Ct)).Error!.Code);
    }

    [Fact]
    public async Task What_the_author_or_the_validator_may_not_give_is_refused_and_everything_is_checked_again()
    {
        var (host, sender) = await PlatformAsync();
        using var _ = host;
        async Task<string> RefusedAsync(string email, string[] roles, Actor actor) => (await Invitations(host).InviteOperatorAsync(email, roles, InvitationDelivery.Email, actor, Ct)).Error!.Code;

        Assert.Equal(RegistryErrors.InvitationWithoutRoleCode, await RefusedAsync("paul@acme.test", [], AsJohn));
        Assert.Equal(RegistryErrors.InvitationEmailInvalidCode, await RefusedAsync("paul", [PlatformRoles.Support], AsJohn));
        Assert.Equal(RegistryErrors.RoleNotFoundCode, await RefusedAsync("paul@acme.test", ["root"], AsJohn));
        Assert.Equal(RegistryErrors.AlreadyOperatorCode, await RefusedAsync("nina@acme.test", [PlatformRoles.Support], AsJohn));
        Assert.Equal(RegistryErrors.OwnRolesCode, await RefusedAsync("john@acme.test", [PlatformRoles.Support], AsJohn));
        Assert.Equal(RegistryErrors.RoleNotAssignableCode, await RefusedAsync("paul@acme.test", [PlatformRoles.SuperAdmin], AsNina));
        Assert.Equal(RegistryErrors.RoleNotAssignableCode, await RefusedAsync("paul@acme.test", [PlatformRoles.Support], Actor.Parse(Jane)));

        // Nina decides, but not of a role she may not assign: the console does.
        var above = await ProposedAsync(host, InvitationDelivery.Email, PlatformRoles.SuperAdmin);
        Assert.Equal(RegistryErrors.RoleNotAssignableCode, (await Validations(host).ValidateAsync(above.ActId, AsNina, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.True((await Validations(host).RejectAsync(above.ActId, AsJohn, ValidationChannel.Screen, Ct)).IsSuccess);

        // Between the proposal and the decision, the author lost their role.
        var act = await ProposedAsync(host, InvitationDelivery.Email);
        Assert.True((await host.Operators.UnassignAsync(John, PlatformRoles.SuperAdmin, By, Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.InvitationStaleCode, (await Validations(host).ValidateAsync(act.ActId, AsNina, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.Empty(sender.Sent);
        Assert.Null((await Validations(host).ListAsync(Ct)).Single(entry => entry.ActId == act.ActId).Validated);
    }

    [Fact]
    public async Task The_installation_invites_the_first_operator_at_once()
    {
        var (host, _) = await PlatformAsync();
        using var __ = host;

        var invited = await Invitations(host).InviteOperatorAsync("paul@acme.test", [PlatformRoles.SuperAdmin], InvitationDelivery.Hand, By, Ct);

        Assert.False(invited.Value.IsPending);
        Assert.True((await host.Users.RecordAsync(Paul, "paul@acme.test", "Paul", Actor.Parse(Paul), Ct)).IsSuccess);
        Assert.True((await Invitations(host).AcceptAsync(invited.Value.Value!.Token!, Paul, emailVerified: true, Ct)).IsSuccess);
        Assert.Equal([PlatformRoles.SuperAdmin], await host.Operators.ListRolesAsync(Paul, Ct));
    }

    [Fact]
    public async Task An_act_that_names_an_address_is_purged_once_it_lapsed_for_the_retention()
    {
        var (host, _) = await PlatformAsync();
        using var __ = host;
        var act = await ProposedAsync(host, InvitationDelivery.Hand);
        var other = (await host.Operators.AssignAsync(Jane, PlatformRoles.Support, AsJohn, Ct)).Value!;

        host.Clock.Advance(TimeSpan.FromDays(30));
        Assert.Equal(0, await Invitations(host).PurgeAsync(RegistryJobs.Purge, Ct));
        host.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, await Invitations(host).PurgeAsync(RegistryJobs.Purge, Ct));

        var left = await Validations(host).ListAsync(Ct);
        Assert.DoesNotContain(left, entry => entry.ActId == act.ActId);
        Assert.Contains(left, entry => entry.ActId == other.ActId);   // an act that names nobody's address stays, for the trace
    }
}

/// <summary>The invitation of an operator on the stores in memory (<see cref="OperatorInvitationTestsBase"/>).</summary>
public sealed class OperatorInvitationTests : OperatorInvitationTestsBase
{
    private protected override TestHost CreateHost(Action<IServiceCollection> configure) => new(configure: configure);
}

/// <summary>The invitation of an operator on PostgreSQL (<see cref="OperatorInvitationTestsBase"/>), under the application's role.</summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlOperatorInvitationTests(PostgreSqlFixture database) : OperatorInvitationTestsBase, IAsyncLifetime
{
    private protected override TestHost CreateHost(Action<IServiceCollection> configure)
    {
        database.SkipWhenUnavailable();
        return new TestHost(stores: database.AddStores, configure: configure);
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

/// <summary>The invitation of an operator on SQL Server (<see cref="OperatorInvitationTestsBase"/>), under the application's role.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SqlServerOperatorInvitationTests(SqlServerFixture database) : OperatorInvitationTestsBase, IAsyncLifetime
{
    private protected override TestHost CreateHost(Action<IServiceCollection> configure)
    {
        database.SkipWhenUnavailable();
        return new TestHost(stores: database.AddStores, configure: configure);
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
