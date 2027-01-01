using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>
/// The sensitive acts take effect only once a second channel validated them: on screen a person other than the author,
/// holding validations.decide, or the author alone, signed in again; at the console, the validate verb of the host. The
/// installation applies at once.
/// </summary>
public sealed class ValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Actor AsJane = Actor.Parse(Jane);
    private static readonly Actor AsJohn = Actor.Parse(John);
    private static readonly string Nina = Guid.Parse("5b6c7d8e-9f01-4a2b-8c3d-4e5f60718293").ToString("N");
    private static readonly Actor AsNina = Actor.Parse(Nina);
    private static readonly Actor Console = Actor.Parse("system:console");

    /// <summary>
    /// John an operator — super_admin, every role assignable —, Nina a validator — validations.decide, every platform
    /// role assignable —, Jane a user; the platform role ops to give. All seated by the installation.
    /// </summary>
    private static async Task<TestHost> PlatformAsync()
    {
        var host = await new TestHost().InstalledAsync(Ct);
        Assert.True((await host.Users.RecordAsync(Nina, "nina@acme.test", "Nina", By, Ct)).IsSuccess);
        Assert.True((await host.Roles.CreateAsync("validator", RoleScope.Platform, new RoleDefinition(RoleCategory.Administration, "Validator",
            [On(RegistryOperations.ValidationsDecide)], AssignableRoles.Every(CompartmentRoleSelector.None, allPlatform: true)), By, Ct)).IsSuccess);
        Assert.True((await host.Roles.CreateAsync("ops", RoleScope.Platform, new RoleDefinition(RoleCategory.Administration, "Operations", [On(ItemsPurge)]), By, Ct)).IsSuccess);
        Assert.Null((await host.Operators.AssignAsync(John, "super_admin", By, Ct)).Value);   // the installation: at once
        Assert.Null((await host.Operators.AssignAsync(Nina, "validator", By, Ct)).Value);
        host.Sink.Clear();
        return host;
    }

    /// <summary>
    /// John alone: a super_admin who decides the acts, as the installation of an application seats its first administrator, and
    /// nobody else on the platform.
    /// </summary>
    private static async Task<TestHost> AloneAsync()
    {
        var host = new TestHost();
        var superAdmin = SuperAdmin with { Operations = [ItemsPurge, RegistryOperations.ValidationsDecide, RegistryOperations.OperatorsGrant] };
        Assert.True((await host.InstallAsync(OfBase([Inventory, Billing, RegistryModule.Declaration], Reader, Accountant, superAdmin), Ct)).IsSuccess);
        Assert.True((await host.Compartments.CreateAsync(Acme, "Acme SA", By, Ct)).IsSuccess);
        foreach (var (subject, name) in new[] { (Jane, "Jane"), (John, "John"), (Nina, "Nina") })
            Assert.True((await host.Users.RecordAsync(subject, $"{name}@acme.test", name, By, Ct)).IsSuccess);
        Assert.True((await host.Roles.CreateAsync("lesser", RoleScope.Platform, new RoleDefinition(RoleCategory.Administration, "Security",
            [On(RegistryOperations.ValidationsDecide)], new AssignableRoles(CompartmentRoleSelector.All, false, []) { LesserPlatform = true }), By, Ct)).IsSuccess);
        Assert.Null((await host.Operators.AssignAsync(John, "super_admin", By, Ct)).Value);
        return host;
    }

    private static SessionProof SignedInNow(TestHost host) => new(host.Clock.GetUtcNow(), SecondFactor: true);

    private static async Task<string?> RefusalAsync(TestHost host, PendingAct act, SessionProof? session)
        => (await Validations(host).ValidateAsync(act.ActId, AsJohn, ValidationChannel.Screen, session, Ct)).Error?.Code;

    private static IValidations Validations(TestHost host) => host.Services.GetRequiredService<IValidations>();

    [Fact]
    public async Task A_reset_link_in_hand_waits_for_a_second_person_who_reaches_the_person_too_and_is_spent_once()
    {
        using var host = await PlatformAsync();
        Assert.True((await host.Memberships.AddAsync(Jane, Acme, By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, "reader", By, Ct)).IsSuccess);
        var validations = Validations(host);

        Assert.Equal(RegistryErrors.RoleNotAssignableCode, (await validations.ProposeHandDeliveryAsync(Jane, AsNina, Ct)).Error!.Code);   // Nina does not reach a reader
        Assert.Equal(RegistryErrors.OwnRolesCode, (await validations.ProposeHandDeliveryAsync(John, AsJohn, Ct)).Error!.Code);
        var act = (await validations.ProposeHandDeliveryAsync(Jane, AsJohn, Ct)).Value;
        Assert.Equal((PendingActKind.HandDelivery, Jane), (act.Kind, act.Subject));

        Assert.False(await validations.TryConsumeHandDeliveryAsync(act.ActId, Jane, AsJohn, Ct));   // waits
        Assert.Equal(RegistryErrors.OwnActCode, (await validations.ValidateAsync(act.ActId, AsJohn, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.RoleNotAssignableCode, (await validations.ValidateAsync(act.ActId, AsNina, ValidationChannel.Screen, Ct)).Error!.Code);   // nor does she validate for one
        Assert.True((await validations.ValidateAsync(act.ActId, Console, ValidationChannel.Console, Ct)).IsSuccess);

        Assert.False(await validations.TryConsumeHandDeliveryAsync(act.ActId, Jane, AsNina, Ct));   // its author only
        Assert.False(await validations.TryConsumeHandDeliveryAsync(act.ActId, Nina, AsJohn, Ct));   // for its person only
        Assert.True(await validations.TryConsumeHandDeliveryAsync(act.ActId, Jane, AsJohn, Ct));
        Assert.False(await validations.TryConsumeHandDeliveryAsync(act.ActId, Jane, AsJohn, Ct));   // once
    }

    [Fact]
    public async Task A_platform_role_waits_for_a_validation_by_someone_else_holding_validations_decide_and_then_takes_effect()
    {
        using var host = await PlatformAsync();

        var proposed = await host.Operators.AssignAsync(Jane, "ops", AsJohn, Ct);
        var act = proposed.Value!;
        Assert.Equal((PendingActKind.PlatformRole, Jane, "ops"), (act.Kind, act.Subject, act.Role));
        Assert.Empty(await host.Operators.ListRolesAsync(Jane, Ct));                // nowhere until validated
        Assert.Empty(host.Sink.Calls);
        Assert.Equal(RegistryErrors.ActPendingCode, (await host.Operators.AssignAsync(Jane, "ops", AsJohn, Ct)).Error!.Code);

        Assert.Equal(RegistryErrors.OwnActCode, (await Validations(host).ValidateAsync(act.ActId, AsJohn, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.NotValidatorCode, (await Validations(host).ValidateAsync(act.ActId, AsJane, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.True((await Validations(host).ValidateAsync(act.ActId, AsNina, ValidationChannel.Screen, Ct)).IsSuccess);

        Assert.Equal(["ops"], await host.Operators.ListRolesAsync(Jane, Ct));
        Assert.Equal(Base("items.purge"), host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
        var closed = (await Validations(host).ListAsync(Ct)).Single(a => a.ActId == act.ActId);
        Assert.Equal((AsJohn, AsNina), (closed.Proposed.By, closed.Validated!.By));
        Assert.Contains(host.Events.Events, e => e is PendingActClosedEvent { Validated: true });
        Assert.Equal(RegistryErrors.ActClosedCode, (await Validations(host).ValidateAsync(act.ActId, Console, ValidationChannel.Console, Ct)).Error!.Code);
    }

    [Fact]
    public async Task An_author_alone_validates_their_own_act_once_signed_in_again_since_they_proposed_it()
    {
        using var host = await AloneAsync();
        var before = SignedInNow(host);
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        var act = (await host.Operators.AssignAsync(Jane, "super_admin", AsJohn, Ct)).Value!;
        Assert.True(await Validations(host).MayValidateAloneAsync(act, AsJohn, Ct));
        Assert.False(await Validations(host).MayValidateAloneAsync(act, AsJane, Ct));

        host.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(RegistryErrors.SignInRequiredCode, (await Validations(host).ValidateAsync(act.ActId, AsJohn, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.SignInRequiredCode, await RefusalAsync(host, act, before));                                     // recent, but before the act
        Assert.Equal(RegistryErrors.SignInRequiredCode, await RefusalAsync(host, act, new SessionProof(null, SecondFactor: true)));
        Assert.Equal(RegistryErrors.SignInRequiredCode, await RefusalAsync(host, act, SignedInNow(host) with { SecondFactor = false }));
        var again = SignedInNow(host);
        host.Clock.Advance(SessionProof.Window + TimeSpan.FromSeconds(1));
        Assert.Equal(RegistryErrors.SignInRequiredCode, await RefusalAsync(host, act, again));                                      // after it, too long ago
        Assert.Empty(await host.Operators.ListRolesAsync(Jane, Ct));

        Assert.Null(await RefusalAsync(host, act, SignedInNow(host)));
        Assert.Equal(["super_admin"], await host.Operators.ListRolesAsync(Jane, Ct));
        var closed = (await Validations(host).ListAsync(Ct)).Single(a => a.ActId == act.ActId);
        Assert.Equal((AsJohn, AsJohn), (closed.Proposed.By, closed.Validated!.By));                                                // the trace of an author alone
        Assert.False(await Validations(host).MayValidateAloneAsync(closed, AsJohn, Ct));
    }

    [Fact]
    public async Task The_second_administrator_ends_it_and_their_deactivation_brings_it_back()
    {
        using var host = await AloneAsync();
        Assert.Null((await host.Operators.AssignAsync(Jane, "super_admin", By, Ct)).Value);
        var act = (await host.Operators.AssignAsync(Nina, "super_admin", AsJohn, Ct)).Value!;
        host.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.False(await Validations(host).MayValidateAloneAsync(act, AsJohn, Ct));
        Assert.Equal(RegistryErrors.OwnActCode, await RefusalAsync(host, act, SignedInNow(host)));

        Assert.True((await host.Users.DeactivateAsync(Jane, By, Ct)).IsSuccess);
        Assert.True(await Validations(host).MayValidateAloneAsync(act, AsJohn, Ct));
        Assert.Null(await RefusalAsync(host, act, SignedInNow(host)));
    }

    [Fact]
    public async Task An_author_is_themselves_whatever_format_their_subject_comes_in()
    {
        using var host = await AloneAsync();
        var hyphenated = Actor.Parse(Guid.Parse(John).ToString("D"));
        var act = (await host.Operators.AssignAsync(Jane, "super_admin", hyphenated, Ct)).Value!;
        host.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(await Validations(host).MayValidateAloneAsync(act, hyphenated, Ct));
        Assert.Equal(RegistryErrors.SignInRequiredCode, await RefusalAsync(host, act, session: null));   // the same person, without hyphens
        Assert.Null(await RefusalAsync(host, act, SignedInNow(host)));
    }

    [Fact]
    public async Task Alone_is_decided_act_by_act_on_who_could_validate_it()
    {
        using var host = await AloneAsync();
        Assert.Null((await host.Operators.AssignAsync(Jane, "lesser", By, Ct)).Value);

        var above = (await host.Operators.AssignAsync(Nina, "super_admin", AsJohn, Ct)).Value!;   // Jane does not assign it
        var within = (await host.Operators.AssignAsync(Nina, "lesser", AsJohn, Ct)).Value!;       // she assigns this one
        host.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(RegistryErrors.OwnActCode, await RefusalAsync(host, within, SignedInNow(host)));
        Assert.Null(await RefusalAsync(host, above, SignedInNow(host)));
    }

    [Fact]
    public async Task An_author_alone_validates_a_role_and_a_rescue_never_a_reset_link_in_hand()
    {
        using var host = await AloneAsync();
        Assert.True((await host.Compartments.CreateAsync(Globex, "Globex", Jane, By, Ct)).IsSuccess);
        var role = (await host.Roles.CreateAsync("clerk", RoleScope.Compartment, new RoleDefinition(RoleCategory.Business, "Clerk", [On(ItemsRead)]), AsJohn, Ct)).Value.Pending!;
        var rescue = (await host.Services.GetRequiredService<IOwnership>().RescueAsync(Globex, Nina, AsJohn, Ct)).Value!;
        var link = (await Validations(host).ProposeHandDeliveryAsync(Nina, AsJohn, Ct)).Value;
        host.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.False(await Validations(host).MayValidateAloneAsync(link, AsJohn, Ct));
        Assert.Equal(RegistryErrors.OwnActCode, await RefusalAsync(host, link, SignedInNow(host)));
        Assert.Null(await RefusalAsync(host, role, SignedInNow(host)));
        Assert.Null(await RefusalAsync(host, rescue, SignedInNow(host)));
        Assert.Equal(Nina, (await host.Compartments.GetAsync(Globex, Ct)).Value.Owner);
    }

    [Fact]
    public async Task An_author_alone_who_could_not_validate_it_for_another_does_not_for_themselves()
    {
        using var host = await new TestHost().InstalledAsync(Ct);   // this super_admin does not hold validations.decide
        Assert.Null((await host.Operators.AssignAsync(John, "super_admin", By, Ct)).Value);
        var act = (await host.Operators.AssignAsync(Jane, "super_admin", AsJohn, Ct)).Value!;
        host.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.False(await Validations(host).MayValidateAloneAsync(act, AsJohn, Ct));
        Assert.Equal(RegistryErrors.NotValidatorCode, await RefusalAsync(host, act, SignedInNow(host)));
    }

    [Fact]
    public async Task The_definition_of_a_role_waits_too_but_its_display_name_changes_at_once()
    {
        using var host = await PlatformAsync();

        var created = await host.Roles.CreateAsync("clerk", RoleScope.Compartment, new RoleDefinition(RoleCategory.Business, "Clerk", [On(ItemsRead)]), AsJohn, Ct);
        Assert.True(created.Value.IsPending);
        Assert.Equal(RegistryErrors.RoleNotFoundCode, (await host.Roles.GetAsync("clerk", Ct)).Error!.Code);
        Assert.True((await Validations(host).ValidateAsync(created.Value.Pending!.ActId, Console, ValidationChannel.Console, Ct)).IsSuccess);   // the only operator, at the console
        var clerk = (await host.Roles.GetAsync("clerk", Ct)).Value;
        Assert.Equal(AsJohn, clerk.Audit.Created.By);
        Assert.Equal(["items.read"], clerk.Operations());

        var renamed = await host.Roles.UpdateAsync("clerk", new RoleDefinition(RoleCategory.Business, "Desk clerk", [On(ItemsRead)]), AsJohn, Ct);
        Assert.False(renamed.Value.IsPending);
        Assert.Equal("Desk clerk", renamed.Value.Value!.DisplayName);
        var widened = await host.Roles.UpdateAsync("clerk", new RoleDefinition(RoleCategory.Business, "Desk clerk", [On(ItemsRead), On(ItemsWrite)]), AsJohn, Ct);
        Assert.True(widened.Value.IsPending);
        Assert.Equal(["items.read"], (await host.Roles.GetAsync("clerk", Ct)).Value.Operations());

        // Who holds the role does not validate its new definition.
        Assert.True((await host.Memberships.AddAsync(Nina, Acme, By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AssignRoleAsync(Nina, Acme, "clerk", By, Ct)).IsSuccess);
        Assert.Equal(RegistryErrors.RoleHeldByAuthorCode, (await Validations(host).ValidateAsync(widened.Value.Pending!.ActId, AsNina, ValidationChannel.Screen, Ct)).Error!.Code);
    }

    [Fact]
    public async Task The_platform_rescues_an_ownership_once_validated_the_former_owner_keeping_their_other_roles()
    {
        using var host = await PlatformAsync();
        var globex = Compartment.Parse("globex");
        Assert.True((await host.Compartments.CreateAsync(globex, "Globex", Jane, By, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AssignRoleAsync(Jane, globex, "reader", AsJane, Ct)).IsSuccess);
        Assert.True((await host.Memberships.AddAsync(John, globex, By, Ct)).IsSuccess);
        Assert.True((await host.Services.GetRequiredService<IOwnership>().ProposeAsync(globex, John, null, AsJane, Ct)).IsSuccess);
        var ownership = host.Services.GetRequiredService<IOwnership>();

        Assert.Equal(RegistryErrors.OwnRolesCode, (await ownership.RescueAsync(globex, John, AsJohn, Ct)).Error!.Code);   // never for oneself
        var proposed = await ownership.RescueAsync(globex, Nina, AsJohn, Ct);
        Assert.Equal(Jane, (await host.Compartments.GetAsync(globex, Ct)).Value.Owner);
        Assert.True((await Validations(host).ValidateAsync(proposed.Value!.ActId, Console, ValidationChannel.Console, Ct)).IsSuccess);

        Assert.Equal(Nina, (await host.Compartments.GetAsync(globex, Ct)).Value.Owner);
        var roles = (await host.Memberships.ListByCompartmentAsync(globex, Ct)).ToDictionary(m => m.Subject, m => m.Roles);
        Assert.Equal([RegistryRoles.Owner], roles[Nina]);
        Assert.Equal(["reader"], roles[Jane]);
        Assert.Equal(RegistryErrors.TransferNotFoundCode, (await ownership.GetTransferAsync(globex, Ct)).Error!.Code);
    }

    [Fact]
    public async Task An_act_is_withdrawn_by_its_author_rejected_by_a_validator_and_lapses_after_seven_days()
    {
        using var host = await PlatformAsync();
        var first = (await host.Operators.AssignAsync(Jane, "ops", AsJohn, Ct)).Value!;
        Assert.True((await Validations(host).RejectAsync(first.ActId, AsJohn, ValidationChannel.Screen, Ct)).IsSuccess);   // withdrawn
        var second = (await host.Operators.AssignAsync(Jane, "ops", AsJohn, Ct)).Value!;
        Assert.Equal(RegistryErrors.NotValidatorCode, (await Validations(host).RejectAsync(second.ActId, AsJane, ValidationChannel.Screen, Ct)).Error!.Code);
        Assert.True((await Validations(host).RejectAsync(second.ActId, AsNina, ValidationChannel.Screen, Ct)).IsSuccess);

        var third = (await host.Operators.AssignAsync(Jane, "ops", AsJohn, Ct)).Value!;
        host.Clock.Advance(PendingAct.Lifetime + TimeSpan.FromMinutes(1));
        Assert.Equal(RegistryErrors.ActExpiredCode, (await Validations(host).ValidateAsync(third.ActId, Console, ValidationChannel.Console, Ct)).Error!.Code);
        Assert.Empty(await host.Operators.ListRolesAsync(Jane, Ct));
        Assert.NotNull((await host.Operators.AssignAsync(Jane, "ops", AsJohn, Ct)).Value);   // lapsed: proposed again
    }
}
