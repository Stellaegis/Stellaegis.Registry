using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using Stellaegis.Primitives.AspNetCore;
using Stellaegis.Primitives.Hosting;
using Stellaegis.Registry.AspNetCore;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>The administration routes, under the operations a host grants, each change read at the sink.</summary>
public sealed class AdminEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Everything = RegistryOperations.All.Select(operation => operation.ToString()).ToArray();

    private static readonly string[] Reads = RegistryOperations.All.Where(operation => operation.Kind == OperationKind.Read).Select(operation => operation.ToString()).ToArray();

    private static async Task<WebApplication> StartAsync(Action<WebApplication> map, ApplicationFrame? frame = null, Action<WebApplicationBuilder>? configure = null, bool install = true)
    {
        var builder = WebTestHost.Builder(frame).WithHeaderAuthentication();
        configure?.Invoke(builder);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        map(app);
        await app.StartAsync(Ct);
        if (install)
            await app.InstallAsync(Ct);
        return app;
    }

    /// <summary>The act the route proposed, validated at the console as the validate verb of the host would.</summary>
    private static async Task ValidatedAsync(WebApplication app, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var act = (await response.Content.ReadFromJsonAsync<PendingActSummary>(Ct))!;
        using var scope = app.Services.CreateScope();
        var validated = await scope.ServiceProvider.GetRequiredService<IValidations>().ValidateAsync(act.ActId, Actor.Parse("system:console"), ValidationChannel.Console, Ct);
        Assert.True(validated.IsSuccess, validated.Error?.ToString());
    }

    private static PermissionBody Body(Operation operation) => new(BaseApplication.Code, operation.Identity);

    private static void MapPerOperation(WebApplication app)
        => app.MapGroup("/api/admin").MapRegistryAdminEndpoints().RequireAuthorizationPerOperation(operation => operation.ToString());

    [Fact]
    public async Task An_operator_holding_the_operations_runs_the_life_of_a_compartment()
    {
        await using var app = await StartAsync(MapPerOperation);
        var client = app.ClientAs("operator", Everything);

        var created = await client.PostAsJsonAsync("/api/admin/registry/compartments", new CreateCompartmentRequest("globex", "Globex Corp"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var globex = (await created.Content.ReadFromJsonAsync<CompartmentSummary>(Ct))!;
        Assert.Equal("globex", globex.Compartment);
        Assert.Equal("active", globex.Status);
        Assert.Equal("operator", globex.CreatedBy);   // the actor of the request, kept on the row

        var duplicate = await client.PostAsJsonAsync("/api/admin/registry/compartments", new CreateCompartmentRequest("globex", "Again"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(RegistryErrors.CompartmentExistsCode, await duplicate.CodeOfAsync(Ct));

        var malformed = await client.PostAsJsonAsync("/api/admin/registry/compartments", new CreateCompartmentRequest("Globex-", "Bad"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal("Registry.Invalid", await malformed.CodeOfAsync(Ct));

        var listed = await client.GetFromJsonAsync<CompartmentSummary[]>("/api/admin/registry/compartments", Ct);
        Assert.Equal(["acme", "globex"], listed!.Select(c => c.Compartment).Order());

        var renamed = await client.PutAsJsonAsync("/api/admin/registry/compartments/globex", new RenameCompartmentRequest("Globex Corporation"), Ct);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Globex Corporation", (await client.GetFromJsonAsync<CompartmentSummary>("/api/admin/registry/compartments/globex", Ct))!.DisplayName);

        var suspended = await client.PostAsync("/api/admin/registry/compartments/globex/suspend", null, Ct);
        Assert.Equal("suspended", (await suspended.Content.ReadFromJsonAsync<CompartmentSummary>(Ct))!.Status);
        var resumed = await client.PostAsync("/api/admin/registry/compartments/globex/resume", null, Ct);
        Assert.Equal("active", (await resumed.Content.ReadFromJsonAsync<CompartmentSummary>(Ct))!.Status);
        var terminated = await client.PostAsync("/api/admin/registry/compartments/globex/terminate", null, Ct);
        Assert.Equal("terminated", (await terminated.Content.ReadFromJsonAsync<CompartmentSummary>(Ct))!.Status);
        Assert.Equal(RightsSinkCallKind.RemoveCompartment, app.Sink().Last(RightsSinkCallKind.RemoveCompartment)!.Kind);

        var again = await client.PostAsync("/api/admin/registry/compartments/globex/resume", null, Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, again.StatusCode);
        Assert.Equal(RegistryErrors.CompartmentTerminatedCode, await again.CodeOfAsync(Ct));

        var unknown = await client.GetAsync("/api/admin/registry/compartments/nowhere", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(RegistryErrors.CompartmentNotFoundCode, await unknown.CodeOfAsync(Ct));
    }

    [Fact]
    public async Task The_users_are_read_and_deactivated_never_created_here()
    {
        await using var app = await StartAsync(MapPerOperation);
        var client = app.ClientAs("operator", Everything);

        var listed = await client.GetFromJsonAsync<UserSummary[]>("/api/admin/registry/users", Ct);
        Assert.Equal(2, listed!.Length);
        var jane = await client.GetFromJsonAsync<UserSummary>($"/api/admin/registry/users/{Jane}", Ct);
        Assert.Equal("jane@acme.test", jane!.Email);
        Assert.Equal("active", jane.Status);

        var deactivated = await client.PostAsync($"/api/admin/registry/users/{Jane}/deactivate", null, Ct);
        Assert.Equal("deactivated", (await deactivated.Content.ReadFromJsonAsync<UserSummary>(Ct))!.Status);
        Assert.Equal(Jane, app.Sink().Last(RightsSinkCallKind.RemoveSubject)!.Subject);
        var reactivated = await client.PostAsync($"/api/admin/registry/users/{Jane}/reactivate", null, Ct);
        Assert.Equal("active", (await reactivated.Content.ReadFromJsonAsync<UserSummary>(Ct))!.Status);

        var unknown = await client.GetAsync($"/api/admin/registry/users/{Guid.NewGuid():N}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(RegistryErrors.UserNotFoundCode, await unknown.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/admin/registry/users/not-a-guid", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsJsonAsync("/api/admin/registry/users", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_catalogue_and_the_roles_are_administered_a_declared_role_never_deleted()
    {
        await using var app = await StartAsync(MapPerOperation);
        var client = app.ClientAs("operator", Everything);

        var catalog = await client.GetFromJsonAsync<CatalogEntrySummary[]>("/api/admin/registry/catalog", Ct);
        Assert.Contains(catalog!, entry => entry.Operation == ItemsRead.Identity && entry.Kind == "read" && entry.Module == "inventory" && entry.Application == BaseApplication.Code);
        var inventory = await client.GetFromJsonAsync<CatalogEntrySummary[]>("/api/admin/registry/catalog/inventory", Ct);
        Assert.Equal(3, inventory!.Length);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/admin/registry/catalog/Not-A-Module", Ct)).StatusCode);

        var roles = await client.GetFromJsonAsync<RoleSummary[]>("/api/admin/registry/roles?scope=platform", Ct);
        var superAdmin = Assert.Single(roles!);
        Assert.Equal("super_admin", superAdmin.Name);
        Assert.True(superAdmin.Declared);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/admin/registry/roles?scope=nowhere", Ct)).StatusCode);

        // The definition of a role is an act to validate: the route answers it waits, the console validates it.
        await ValidatedAsync(app, await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("picker", "compartment", "business", "Picker", [Body(ItemsRead), Body(ItemsWrite)]), Ct));
        var picker = (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/picker", Ct))!;
        Assert.False(picker.Declared);
        Assert.Equal("compartment", picker.Scope);

        var unknownOperation = await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("ghost", "compartment", "business", "Ghost", [new PermissionBody(BaseApplication.Code, "ghosts.haunt")]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknownOperation.StatusCode);
        Assert.Equal(RegistryErrors.UnknownOperationCode, await unknownOperation.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("Bad-Name", "compartment", "business", "Bad", []), Ct)).StatusCode);

        await ValidatedAsync(app, await client.PutAsJsonAsync("/api/admin/registry/roles/picker", new UpdateRoleRequest("business", "Picker", [Body(ItemsRead)]), Ct));
        var renamed = await client.PutAsJsonAsync("/api/admin/registry/roles/picker", new UpdateRoleRequest("business", "Order picker", [Body(ItemsRead)]), Ct);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);                                   // a display name gives nothing: at once
        Assert.Equal([Body(ItemsRead)], (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/picker", Ct))!.Operations);

        // The category and the assignable list go through the routes.
        await ValidatedAsync(app, await client.PostAsJsonAsync("/api/admin/registry/roles",
            new CreateRoleRequest("pick_manager", "compartment", "administration", "Picking manager", [], new AssignableRolesBody("business", false, ["picker"])), Ct));
        var managed = (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/pick_manager", Ct))!;
        Assert.Equal(("administration", "business", false), (managed.Category, managed.Assignable.Compartment, managed.Assignable.Platform));
        Assert.Equal(["picker"], managed.Assignable.Roles);
        await ValidatedAsync(app, await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("ops", "platform", "administration", "Operations", []), Ct));
        var ops = (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/ops", Ct))!;
        Assert.Equal(("platform", false), (ops.Scope, ops.Assignable.LesserPlatform));
        await ValidatedAsync(app, await client.PutAsJsonAsync("/api/admin/registry/roles/ops",
            new UpdateRoleRequest("administration", "Operations", [], new AssignableRolesBody("none", false, []) { LesserPlatform = true }), Ct));
        ops = (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/ops", Ct))!;
        Assert.Equal((false, true), (ops.Assignable.Platform, ops.Assignable.LesserPlatform));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("odd", "compartment", "boss", "Odd", []), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("odd", "compartment", "business", "Odd", [], new AssignableRolesBody("some", false, [])), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("odd", "compartment", "1", "Odd", []), Ct)).StatusCode);
        var crossing = await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("odd", "compartment", "administration", "Odd", [], new AssignableRolesBody("none", true, [])), Ct);
        Assert.Equal(RegistryErrors.RoleAssignsPlatformCode, await crossing.CodeOfAsync(Ct));
        var named = await client.DeleteAsync("/api/admin/registry/roles/picker", Ct);
        Assert.Equal(RegistryErrors.RoleNamedAssignableCode, await named.CodeOfAsync(Ct));   // named in the list of pick_manager
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/admin/registry/roles/pick_manager", Ct)).StatusCode);

        var declared = await client.DeleteAsync("/api/admin/registry/roles/super_admin", Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, declared.StatusCode);
        Assert.Equal(RegistryErrors.RoleDeclaredCode, await declared.CodeOfAsync(Ct));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/admin/registry/roles/picker", Ct)).StatusCode);
        var gone = await client.GetAsync("/api/admin/registry/roles/picker", Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(RegistryErrors.RoleNotFoundCode, await gone.CodeOfAsync(Ct));
    }

    [Fact]
    public async Task A_role_assigned_by_the_route_is_projected_to_the_sink()
    {
        await using var app = await StartAsync(MapPerOperation);
        // The caller assigns what the assignable list of their roles covers: an operator of the platform, seated by the installation.
        using (var scope = app.Services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<IOperators>().AssignAsync(John, "super_admin", By, Ct)).IsSuccess);
        var client = app.ClientAs(John, Everything);
        var sink = app.Sink();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/admin/registry/memberships/acme/{Jane}", null, Ct)).StatusCode);
        Assert.Equal(new RightsSinkCall(RightsSinkCallKind.ReplaceMemberships, Jane, null, ["acme"]), sink.Last(RightsSinkCallKind.ReplaceMemberships));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/admin/registry/memberships/acme/{Jane}/roles/accountant", null, Ct)).StatusCode);
        var grants = sink.Last(RightsSinkCallKind.ReplaceUserGrants)!;
        Assert.Equal(Jane, grants.Subject);
        Assert.Equal(Acme, grants.Compartment);
        Assert.Equal(Base("invoices.issue", "invoices.read"), grants.Values.Order());

        var members = await client.GetFromJsonAsync<MemberSummary[]>("/api/admin/registry/memberships/compartments/acme", Ct);
        var jane = Assert.Single(members!);
        Assert.Equal(["accountant"], jane.Roles);
        Assert.Equal(John, jane.GrantedBy);
        var mine = await client.GetFromJsonAsync<MemberSummary[]>($"/api/admin/registry/memberships/users/{Jane}", Ct);
        Assert.Equal("acme", Assert.Single(mine!).Compartment);

        var notMember = await client.PutAsync($"/api/admin/registry/memberships/acme/{John}/roles/accountant", null, Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, notMember.StatusCode);
        Assert.Equal(RegistryErrors.NotMemberCode, await notMember.CodeOfAsync(Ct));
        var wrongScope = await client.PutAsync($"/api/admin/registry/memberships/acme/{Jane}/roles/super_admin", null, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrongScope.StatusCode);
        Assert.Equal(RegistryErrors.RoleScopeMismatchCode, await wrongScope.CodeOfAsync(Ct));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/admin/registry/memberships/acme/{Jane}/roles/accountant", Ct)).StatusCode);
        Assert.Empty(sink.Last(RightsSinkCallKind.ReplaceUserGrants)!.Values);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/admin/registry/memberships/acme/{Jane}", Ct)).StatusCode);
        Assert.Empty(sink.Last(RightsSinkCallKind.ReplaceMemberships)!.Values);

        // A platform role is an act to validate: nothing is granted before the console validates it.
        var waiting = await client.PutAsync($"/api/admin/registry/operators/{Jane}/roles/super_admin", null, Ct);
        Assert.Empty((await client.GetFromJsonAsync<OperatorSummary>($"/api/admin/registry/operators/{Jane}", Ct))!.Roles);
        await ValidatedAsync(app, waiting);
        Assert.Equal(Base("compartments.create", "items.purge"), sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values.Order());
        var operators = await client.GetFromJsonAsync<OperatorSummary[]>("/api/admin/registry/operators", Ct);
        Assert.Equal(["super_admin"], operators!.Single(entry => entry.Subject == Jane).Roles);
        Assert.Equal(["super_admin"], (await client.GetFromJsonAsync<OperatorSummary>($"/api/admin/registry/operators/{Jane}", Ct))!.Roles);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/admin/registry/operators/{Jane}/roles/super_admin", Ct)).StatusCode);
        Assert.Empty(sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
    }

    [Fact]
    public async Task A_token_naming_a_job_is_never_the_installation()
    {
        // The registry lifts its bounds for a job: a platform role assigned at once, without the act a second person
        // validates. Only the code names a job; a token naming one, granted whatever the host's policy grants, fails.
        await using var app = await StartAsync(MapPerOperation);
        var job = app.ClientAs("job:install", Everything);

        HttpResponseMessage? assigned = null;
        try
        {
            assigned = await job.PutAsync($"/api/admin/registry/operators/{Jane}/roles/super_admin", null, Ct);
        }
        catch (InvalidOperationException)
        {
            // The test server hands the failure of the request over as it is.
        }
        Assert.False(assigned?.IsSuccessStatusCode ?? false, $"answered {assigned?.StatusCode}");
        var jane = await app.ClientAs("operator", Reads).GetFromJsonAsync<OperatorSummary>($"/api/admin/registry/operators/{Jane}", Ct);
        Assert.Empty(jane!.Roles);
    }

    [Fact]
    public async Task The_lists_are_read_a_page_at_a_time_and_searched_each_under_its_own_operation()
    {
        await using var app = await StartAsync(MapPerOperation);
        using (var scope = app.Services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<IOperators>().AssignAsync(John, "super_admin", By, Ct)).IsSuccess);
        var client = app.ClientAs(John, Everything);
        const string search = "/api/admin/registry/search";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/admin/registry/memberships/acme/{Jane}", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/admin/registry/memberships/acme/{Jane}/roles/accountant", null, Ct)).StatusCode);

        var first = (await client.GetFromJsonAsync<UserPage>($"{search}/users?take=1", Ct))!;
        Assert.Equal(("Jane Admin", 2), (Assert.Single(first.Users).DisplayName, first.TotalCount));
        var second = (await client.GetFromJsonAsync<UserPage>($"{search}/users?take=1&continuationToken={first.ContinuationToken}", Ct))!;
        Assert.Equal(("John Doe", null), (Assert.Single(second.Users).DisplayName, second.ContinuationToken));

        Assert.Equal("acme", Assert.Single((await client.GetFromJsonAsync<CompartmentPage>($"{search}/compartments?search=ac", Ct))!.Compartments).Compartment);
        var member = Assert.Single((await client.GetFromJsonAsync<MemberPage>($"{search}/members/acme?search=adm", Ct))!.Members);
        Assert.Equal((Jane, "jane@acme.test", "active", "accountant"), (member.Subject, member.Email, member.Status, Assert.Single(member.Roles)));
        var found = await client.PostAsJsonAsync($"{search}/compartments/lookup", new LookupCompartmentsRequest(["acme", "nowhere"]), Ct);
        Assert.Equal("Acme SA", Assert.Single((await found.Content.ReadFromJsonAsync<CompartmentSummary[]>(Ct))!).DisplayName);

        Assert.Equal("Page.Invalid", await (await client.GetAsync($"{search}/users?take=0", Ct)).CodeOfAsync(Ct));
        Assert.Equal("Registry.Invalid", await (await client.PostAsJsonAsync($"{search}/compartments/lookup", new LookupCompartmentsRequest(["No!"]), Ct)).CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{search}/members/nowhere", Ct)).StatusCode);
        foreach (var (path, operation) in new[] { ("compartments", RegistryOperations.CompartmentsRead), ("users", RegistryOperations.DirectoryRead), ("members/acme", RegistryOperations.MembershipsRead) })
        {
            Assert.Equal(HttpStatusCode.OK, (await app.ClientAs("reader", operation.ToString()).GetAsync($"{search}/{path}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs("reader", [.. Everything.Except([operation.ToString()])]).GetAsync($"{search}/{path}", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_caller_with_the_reads_only_is_refused_the_writes_and_an_unauthenticated_one_challenged()
    {
        await using var app = await StartAsync(MapPerOperation);
        var reader = app.ClientAs("reader", Reads);

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/admin/registry/compartments", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/admin/registry/users", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/admin/registry/catalog", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/admin/registry/roles", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/admin/registry/memberships/compartments/acme", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/admin/registry/operators", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/admin/registry/compartments", new CreateCompartmentRequest("globex", "Globex"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/admin/registry/users/{Jane}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("picker", "compartment", "business", "Picker", []), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsync($"/api/admin/registry/memberships/acme/{Jane}", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsync($"/api/admin/registry/operators/{Jane}/roles/super_admin", null, Ct)).StatusCode);
        Assert.Empty(app.Sink().Calls);

        var nobody = app.ClientAs(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/api/admin/registry/compartments", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_routes_map_in_an_application_with_compartments_without_reading_its_request_context()
    {
        await using var app = await StartAsync(MapPerOperation,
            frame: ApplicationFrame.SingleCompartment("acme"),
            configure: builder => builder.Services.AddStellaegisRequestContext());

        var listed = await app.ClientAs("operator", Everything).GetFromJsonAsync<CompartmentSummary[]>("/api/admin/registry/compartments", Ct);

        Assert.Equal("acme", Assert.Single(listed!).Compartment);
    }

    [Fact]
    public async Task Routes_left_without_authorization_fail_the_startup()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartAsync(app => app.MapGroup("/api/admin").MapRegistryAdminEndpoints(), install: false));

        Assert.Contains("compartments.read", exception.Message);
        Assert.Contains("declare no authorization", exception.Message);
    }

    [Fact]
    public async Task The_routes_need_the_startup_check_their_registration_brings()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStellaegisFrame(ApplicationFrame.WithoutCompartments);
        builder.Services.AddStellaegisRegistryInMemory();
        var app = builder.Build();

        var exception = Assert.Throws<InvalidOperationException>(() => app.MapGroup("/api/admin").MapRegistryAdminEndpoints());

        Assert.Contains("AddStellaegisStartupCheck", exception.Message);
    }

    [Fact]
    public async Task A_compartment_is_created_with_its_owner_and_its_ownership_transferred_through_the_routes()
    {
        await using var app = await StartAsync(MapPerOperation);
        var operatorClient = app.ClientAs("operator", Everything);

        var created = await operatorClient.PostAsJsonAsync("/api/admin/registry/compartments", new CreateCompartmentRequest("globex", "Globex", Jane), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(Jane, (await created.Content.ReadFromJsonAsync<CompartmentSummary>(Ct))!.Owner);
        Assert.Equal(HttpStatusCode.NoContent, (await operatorClient.PutAsync($"/api/admin/registry/memberships/globex/{John}", null, Ct)).StatusCode);
        var seated = await operatorClient.PutAsync($"/api/admin/registry/compartments/globex/owner/{John}", null, Ct);
        Assert.Equal(RegistryErrors.OwnerSeatedCode, await seated.CodeOfAsync(Ct));

        var proposed = await app.ClientAs(Jane, Everything).PutAsJsonAsync("/api/admin/registry/compartments/globex/owner/transfer", new ProposeTransferRequest(John), Ct);
        Assert.Equal(HttpStatusCode.OK, proposed.StatusCode);
        var transfer = (await operatorClient.GetFromJsonAsync<TransferSummary>("/api/admin/registry/compartments/globex/owner/transfer", Ct))!;
        Assert.Equal((Jane, John), (transfer.From, transfer.To));
        var notRecipient = await operatorClient.PostAsync("/api/admin/registry/compartments/globex/owner/transfer/accept", null, Ct);
        Assert.Equal(RegistryErrors.NotRecipientCode, await notRecipient.CodeOfAsync(Ct));

        Assert.Equal(HttpStatusCode.NoContent, (await app.ClientAs(John, Everything).PostAsync("/api/admin/registry/compartments/globex/owner/transfer/accept", null, Ct)).StatusCode);
        Assert.Equal(John, (await operatorClient.GetFromJsonAsync<CompartmentSummary>("/api/admin/registry/compartments/globex", Ct))!.Owner);
        Assert.Equal(HttpStatusCode.NotFound, (await operatorClient.DeleteAsync("/api/admin/registry/compartments/globex/owner/transfer", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs(Jane, Reads).PutAsJsonAsync("/api/admin/registry/compartments/globex/owner/transfer", new ProposeTransferRequest(Jane), Ct)).StatusCode);
    }

    [Fact]
    public async Task Invitations_are_issued_listed_and_revoked_through_their_routes_and_a_host_that_can_deliver_none_is_refused()
    {
        await using var app = await StartAsync(app =>
        {
            MapPerOperation(app);
            app.MapGroup("/api/admin").MapRegistryInvitationEndpoints().RequireAuthorizationPerOperation(operation => operation.ToString());
        }, configure: builder => builder.Services.Configure<RegistryOptions>(options => options.Invitations.HandDelivery = true));
        using (var scope = app.Services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<IOperators>().AssignAsync(John, "super_admin", By, Ct)).IsSuccess);
        var client = app.ClientAs(John, Everything);

        var issued = await client.PostAsJsonAsync("/api/admin/registry/compartments/acme/invitations", new InviteRequest("nina@acme.test", ["reader"], "hand"), Ct);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var body = (await issued.Content.ReadFromJsonAsync<InvitationIssued>(Ct))!;
        Assert.False(string.IsNullOrEmpty(body.Token));
        Assert.Equal(("nina@acme.test", "hand", John), (body.Invitation.Email, body.Invitation.Delivery, body.Invitation.IssuedBy));
        var listed = Assert.Single((await client.GetFromJsonAsync<InvitationSummary[]>("/api/admin/registry/compartments/acme/invitations", Ct))!);
        Assert.Equal(body.Invitation.InvitationId, listed.InvitationId);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/registry/compartments/acme/invitations", new InviteRequest("nina@acme.test", ["reader"], "sms"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs(Jane, Reads).PostAsJsonAsync("/api/admin/registry/compartments/acme/invitations", new InviteRequest("x@acme.test", []), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/admin/registry/invitations/{listed.InvitationId}", Ct)).StatusCode);
        Assert.NotNull((await client.GetFromJsonAsync<InvitationSummary[]>("/api/admin/registry/compartments/acme/invitations", Ct))!.Single().RevokedAt);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(app => app.MapGroup("/api/admin").MapRegistryInvitationEndpoints()));
        Assert.Contains("IInvitationSender", refused.Message);
    }

    [Fact]
    public async Task An_act_is_validated_on_screen_by_another_operator_and_a_rescue_waits_for_it()
    {
        await using var app = await StartAsync(MapPerOperation);
        using (var scope = app.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            Assert.True((await services.GetRequiredService<IRoles>().CreateAsync("validator", RoleScope.Platform, new RoleDefinition(RoleCategory.Administration, "Validator",
                [On(RegistryOperations.ValidationsDecide)], AssignableRoles.Every(CompartmentRoleSelector.All, allPlatform: true)), By, Ct)).IsSuccess);
            Assert.True((await services.GetRequiredService<IOperators>().AssignAsync(John, "super_admin", By, Ct)).IsSuccess);
            Assert.True((await services.GetRequiredService<IOperators>().AssignAsync(Jane, "validator", By, Ct)).IsSuccess);
        }
        var john = app.ClientAs(John, Everything);

        var created = await john.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("clerk", "compartment", "business", "Clerk", [Body(ItemsRead)]), Ct);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var act = (await created.Content.ReadFromJsonAsync<PendingActSummary>(Ct))!;
        Assert.Equal(("role_definition", "clerk", John), (act.Kind, act.Role, act.ProposedBy));
        Assert.Contains((await john.GetFromJsonAsync<PendingActSummary[]>("/api/admin/registry/validations", Ct))!, a => a.ActId == act.ActId);

        var own = await john.PostAsync($"/api/admin/registry/validations/{act.ActId}/validate", null, Ct);
        Assert.Equal(RegistryErrors.OwnActCode, await own.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await app.ClientAs(Jane, Everything).PostAsync($"/api/admin/registry/validations/{act.ActId}/validate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await john.GetAsync("/api/admin/registry/roles/clerk", Ct)).StatusCode);

        Assert.True((await john.PostAsJsonAsync("/api/admin/registry/compartments", new CreateCompartmentRequest("globex", "Globex", Jane), Ct)).IsSuccessStatusCode);
        var rescue = await john.PutAsync($"/api/admin/registry/compartments/globex/owner/rescue/{John}", null, Ct);
        Assert.Equal(RegistryErrors.OwnRolesCode, await rescue.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs(Jane, Reads).PutAsync($"/api/admin/registry/compartments/globex/owner/rescue/{John}", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_applications_are_listed_and_every_right_says_its_application()
    {
        await using var app = await StartAsync(MapPerOperation);
        using (var scope = app.Services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<IApplications>().InstallAsync(ApplicationManifest.Of("shop", "Shop", "2.1.0", [Inventory]) with { Roles = [Reader with { Operations = [ItemsRead] }] }, By, cancellationToken: Ct)).IsSuccess);
        var client = app.ClientAs("operator", Everything);

        var applications = await client.GetFromJsonAsync<ApplicationSummary[]>("/api/admin/registry/applications", Ct);
        Assert.Equal([("shop", "2.1.0"), ("stellaegis", "1.0.0")], applications!.Select(application => (application.Application, application.Version)));
        Assert.Equal("Shop", applications![0].Names["en"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs("operator", RegistryOperations.RolesRead.ToString()).GetAsync("/api/admin/registry/applications", Ct)).StatusCode);

        var catalog = await client.GetFromJsonAsync<CatalogEntrySummary[]>("/api/admin/registry/catalog", Ct);
        Assert.Equal(["shop", "stellaegis"], catalog!.Where(entry => entry.Operation == "items.read").Select(entry => entry.Application));
        var reader = (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/shop_reader", Ct))!;
        Assert.Equal(("shop", new PermissionBody("shop", "items.read")), (reader.Application, Assert.Single(reader.Operations)));

        // A role made by hand may hold operations of several applications; each is named with its own.
        PermissionBody[] both = [new("shop", "items.read"), Body(ItemsRead)];
        await ValidatedAsync(app, await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("picker", "compartment", "business", "Picker", both), Ct));
        Assert.Equal(both, (await client.GetFromJsonAsync<RoleSummary>("/api/admin/registry/roles/picker", Ct))!.Operations);
        foreach (var (wrong, code) in new[]
        {
            (new PermissionBody("depot", "items.read"), RegistryErrors.UnknownOperationCode), (new PermissionBody("shop", "invoices.read"), RegistryErrors.UnknownOperationCode),
            (new PermissionBody("Shop", "items.read"), "Registry.Invalid"), (new PermissionBody("shop", "items"), "Registry.Invalid"), (new PermissionBody(null!, null!), "Registry.Invalid"),
        })
        {
            var refused = await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("ghost", "compartment", "business", "Ghost", [wrong]), Ct);
            Assert.Equal((HttpStatusCode.BadRequest, code), (refused.StatusCode, await refused.CodeOfAsync(Ct)));
        }
    }

    [Fact]
    public async Task An_operator_is_invited_through_the_routes_the_link_collected_once_the_act_is_validated()
    {
        const string invitations = "/api/admin/registry/operators/invitations";
        await using var app = await StartAsync(app =>
        {
            MapPerOperation(app);
            app.MapGroup("/api/admin").MapRegistryInvitationEndpoints().RequireAuthorizationPerOperation(operation => operation.ToString());
        }, configure: builder => builder.Services.Configure<RegistryOptions>(options => options.Invitations.HandDelivery = true), install: false);
        using (var scope = app.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            Assert.True((await services.GetRequiredService<IApplications>().InstallAsync(BaseApplication.Manifest("8.0.0", [RegistryModule.Declaration]), By, cancellationToken: Ct)).IsSuccess);
            foreach (var (subject, email, role) in new[] { (John, "john@acme.test", PlatformRoles.SuperAdmin), (Jane, "jane@acme.test", PlatformRoles.SecurityManager) })
            {
                Assert.True((await services.GetRequiredService<IUserDirectory>().RecordAsync(subject, email, email, By, Ct)).IsSuccess);
                Assert.True((await services.GetRequiredService<IOperators>().AssignAsync(subject, role, By, Ct)).IsSuccess);
            }
        }
        var john = app.ClientAs(John, Everything);

        Assert.Equal(HttpStatusCode.BadRequest, (await john.PostAsJsonAsync(invitations, new InviteOperatorRequest("nina@acme.test", [], "hand"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs(John, Reads).PostAsJsonAsync(invitations, new InviteOperatorRequest("nina@acme.test", ["support"], "hand"), Ct)).StatusCode);
        var proposed = await john.PostAsJsonAsync(invitations, new InviteOperatorRequest("nina@acme.test", ["support"], "hand"), Ct);
        Assert.Equal(HttpStatusCode.Accepted, proposed.StatusCode);
        var act = (await proposed.Content.ReadFromJsonAsync<PendingActSummary>(Ct))!;
        Assert.Equal(("operator_invitation", "nina@acme.test", "hand"), (act.Kind, act.Invitation!.Email, act.Invitation.Delivery));

        var early = await john.PostAsync($"{invitations}/{act.ActId}/link", null, Ct);
        Assert.Equal((HttpStatusCode.PreconditionFailed, RegistryErrors.ActNotValidatedCode), (early.StatusCode, await early.CodeOfAsync(Ct)));
        Assert.Equal(HttpStatusCode.NoContent, (await app.ClientAs(Jane, Everything).PostAsync($"/api/admin/registry/validations/{act.ActId}/validate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.ClientAs(Jane, Everything).PostAsync($"{invitations}/{act.ActId}/link", null, Ct)).StatusCode);
        var collected = await john.PostAsync($"{invitations}/{act.ActId}/link", null, Ct);
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);
        var issued = (await collected.Content.ReadFromJsonAsync<InvitationIssued>(Ct))!;
        Assert.False(string.IsNullOrEmpty(issued.Token));
        Assert.Equal((null, Jane), (issued.Invitation.Compartment, issued.Invitation.ValidatedBy));
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await john.PostAsync($"{invitations}/{act.ActId}/link", null, Ct)).StatusCode);

        var listed = Assert.Single((await john.GetFromJsonAsync<InvitationSummary[]>(invitations, Ct))!);
        Assert.Equal(issued.Invitation.InvitationId, listed.InvitationId);
        Assert.NotNull((await john.GetFromJsonAsync<PendingActSummary[]>("/api/admin/registry/validations", Ct))!.Single().ConsumedAt);
        Assert.Equal(HttpStatusCode.NoContent, (await john.DeleteAsync($"{invitations}/{listed.InvitationId}", Ct)).StatusCode);
        Assert.NotNull((await john.GetFromJsonAsync<InvitationSummary[]>(invitations, Ct))!.Single().RevokedAt);
    }

    [Fact]
    public async Task An_administrator_alone_is_told_to_sign_in_again_then_validates_their_own_act()
    {
        await using var app = await StartAsync(MapPerOperation);
        using (var scope = app.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            Assert.True((await services.GetRequiredService<IRoles>().CreateAsync("administrator", RoleScope.Platform, new RoleDefinition(RoleCategory.Administration, "Administrator",
                [On(RegistryOperations.ValidationsDecide)], AssignableRoles.Every(CompartmentRoleSelector.All, allPlatform: true)), By, Ct)).IsSuccess);
            Assert.True((await services.GetRequiredService<IOperators>().AssignAsync(John, "administrator", By, Ct)).IsSuccess);
        }
        const string validations = "/api/admin/registry/validations";
        var john = app.ClientAs(John, Everything);
        var proposed = await john.PutAsync($"/api/admin/registry/operators/{Jane}/roles/administrator", null, Ct);
        var act = (await proposed.Content.ReadFromJsonAsync<PendingActSummary>(Ct))!;
        Assert.Null(act.MayValidateAlone);

        Assert.True((await john.GetFromJsonAsync<PendingActSummary[]>(validations, Ct))!.Single().MayValidateAlone);
        Assert.False((await app.ClientAs(Jane, Everything).GetFromJsonAsync<PendingActSummary[]>(validations, Ct))!.Single().MayValidateAlone);
        var refused = await john.PostAsync($"{validations}/{act.ActId}/validate", null, Ct);
        Assert.Equal((HttpStatusCode.Forbidden, RegistryErrors.SignInRequiredCode), (refused.StatusCode, await refused.CodeOfAsync(Ct)));

        // A sign-in is said to the second: this one is the second after the act.
        john.DefaultRequestHeaders.Add(WebTestHost.HeaderAuthentication.SignedInHeader, (act.ProposedAt.ToUnixTimeSeconds() + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.NoContent, (await john.PostAsync($"{validations}/{act.ActId}/validate", null, Ct)).StatusCode);
        var closed = (await john.GetFromJsonAsync<PendingActSummary[]>(validations, Ct))!.Single();
        Assert.Equal((John, John, false), (closed.ProposedBy, closed.ValidatedBy, closed.MayValidateAlone));
    }

    [Fact]
    public async Task What_a_role_would_hold_is_shown_to_whoever_validates_it()
    {
        await using var app = await StartAsync(MapPerOperation);
        var client = app.ClientAs("operator", Everything);

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/admin/registry/roles", new CreateRoleRequest("picker", "compartment", "business", "Picker", [Body(ItemsRead)]), Ct)).StatusCode);

        var definition = (await client.GetFromJsonAsync<PendingActSummary[]>("/api/admin/registry/validations", Ct))!.Single().Definition!;
        Assert.Equal("Picker", definition.DisplayName);
        Assert.Equal([Body(ItemsRead)], definition.Operations);
    }
}
