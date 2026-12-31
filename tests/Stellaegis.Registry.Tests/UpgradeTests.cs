using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Data;
using Stellaegis.Registry.PostgreSQL;
using Stellaegis.Registry.SqlServer;
using PostgreSqlDatabase = Stellaegis.Registry.PostgreSQL.RegistryDatabase;
using SqlServerDatabase = Stellaegis.Registry.SqlServer.RegistryDatabase;

namespace Stellaegis.Registry.Tests;

/// <summary>
/// A database installed by an earlier version — Registry 6, the script 0001 alone; Registry 7, two scripts; Registry 8.0, three; Registry 8.1, four — takes those
/// it lacks by running the installation again, as an installer upgrading does, and refuses the application until it has;
/// what it held is there as it was.
/// Each engine in a database of its own, created and dropped by the test.
/// </summary>
public abstract class UpgradeTests
{
    /// <summary>The variable naming the server; the test is skipped without it.</summary>
    protected abstract string Variable { get; }

    /// <summary>The full declaration of the engine.</summary>
    protected abstract ModuleDatabase Declaration { get; }

    /// <summary>The same declaration, as an earlier version shipped it: its first <paramref name="scripts"/> scripts.</summary>
    protected abstract ModuleDatabase Earlier(int scripts);

    /// <summary>Registers the stores of the engine on the database of the test.</summary>
    protected abstract void AddStores(IServiceCollection services, string server);

    /// <summary>The boolean true, and false, in the SQL of the engine.</summary>
    protected abstract (string True, string False) Booleans { get; }

    /// <summary>The expression of the current time, and of a week later, in the SQL of the engine.</summary>
    protected abstract (string Now, string Later) Times { get; }

    /// <summary>What a literal of any character begins with, in the SQL of the engine.</summary>
    protected virtual string Unicode => string.Empty;

    /// <summary>Creates the database of the test on the server, dropping one left by an earlier run.</summary>
    protected abstract Task CreateDatabaseAsync(string server);

    /// <summary>Drops the database of the test.</summary>
    protected abstract Task DropDatabaseAsync(string server);

    /// <summary>Opens a connection to the database of the test under the installer.</summary>
    protected abstract Task<DbConnection> OpenAsync(string server, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a connection to the database of the test as the application verifies it at startup. The installer by
    /// default; an engine whose verification refuses the installer — PostgreSQL refuses a superuser — connects under
    /// the role the installation grants.
    /// </summary>
    protected virtual Task<DbConnection> OpenApplicationAsync(string server, CancellationToken cancellationToken)
        => OpenAsync(server, cancellationToken);

    /// <summary>The role of the application the installation grants.</summary>
    protected const string AppRole = "stellaegis_registry_app";

    /// <summary>The database of the test.</summary>
    protected const string Database = "stellaegis_registry_upgrade_tests";

    [Fact]
    public async Task A_database_of_Registry_6_takes_the_scripts_it_lacks_by_installing_again()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), $"{Variable} is not set.");
        var ct = TestContext.Current.CancellationToken;
        Task<DbConnection> Open(ModuleDatabase _, CancellationToken token) => OpenAsync(server!, token);
        Task<DbConnection> OpenApplication(ModuleDatabase _, CancellationToken token) => OpenApplicationAsync(server!, token);
        var (now, later) = Times;

        await CreateDatabaseAsync(server!);
        try
        {
            await DatabaseLifecycle.InstallAsync([Earlier(1)], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct);
            await ExecuteAsync(server!, "insert into reg.users (subject, email, display_name, status, created_at, created_by, modified_at, modified_by) "
                + $"values ('{Fixtures.Jane}', 'jane@acme.test', 'Jane', 'active', {now}, 'job:tests', {now}, 'job:tests')", ct);
            await ExecuteAsync(server!, "insert into reg.pending_acts (act_id, kind, subject, role, proposed_at, proposed_by, expires_at) "
                + $"values ('{Guid.NewGuid()}', 'platform_role', '{Fixtures.Jane}', 'super_admin', {now}, 'job:tests', {later})", ct);

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseLifecycle.VerifyAsync([Declaration], Fixtures.Frame, OpenApplication, ct));
            Assert.Contains("0002_reg.sql", refused.Message);

            var report = await DatabaseLifecycle.InstallAsync([Declaration], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct);
            Assert.Equal(["registry: 0002_reg.sql", "registry: 0003_reg.sql", "registry: 0004_reg.sql", "registry: 0005_reg.sql"], report.Applied);
            await DatabaseLifecycle.VerifyAsync([Declaration], Fixtures.Frame, OpenApplication, ct);

            // The act waiting is there as it was; a hand delivery is one now.
            Assert.Equal(1, await CountAsync(server!, "select count(*) from reg.pending_acts where consumed_at is null", ct));
            await ExecuteAsync(server!, "insert into reg.pending_acts (act_id, kind, subject, proposed_at, proposed_by, expires_at) "
                + $"values ('{Guid.NewGuid()}', 'hand_delivery', '{Fixtures.Jane}', {now}, 'job:tests', {later})", ct);
            Assert.Equal(2, await CountAsync(server!, "select count(*) from reg.pending_acts", ct));
        }
        finally
        {
            await DropDatabaseAsync(server!);
        }
    }

    [Fact]
    public async Task What_a_database_of_Registry_7_holds_belongs_to_the_base_until_each_application_declares_its_own()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), $"{Variable} is not set.");
        var ct = TestContext.Current.CancellationToken;
        Task<DbConnection> Open(ModuleDatabase _, CancellationToken token) => OpenAsync(server!, token);
        var (now, later) = Times;
        var (yes, no) = Booleans;
        var trace = $"{now}, 'job:tests', {now}, 'job:tests'";
        var act = Guid.NewGuid();

        await CreateDatabaseAsync(server!);
        try
        {
            await DatabaseLifecycle.InstallAsync([Earlier(2)], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct);
            foreach (var sql in new[]
            {
                $"insert into reg.operations (operation, module, kind, declared_second_factor, hardened_second_factor) values ('items.read', 'inventory', 'read', {no}, {yes}), ('operators.read', 'registry', 'read', {no}, {no})",
                $"insert into reg.roles (role, scope, category, display_name, declared, assigns_compartment, assigns_platform, created_at, created_by, modified_at, modified_by) values "
                + $"('reader', 'compartment', 'business', 'Reader', {yes}, 'none', {no}, {trace}), ('desk', 'compartment', 'business', 'Desk', {no}, 'none', {no}, {trace}), "
                + $"('support', 'platform', 'administration', 'Support', {yes}, 'none', {no}, {trace}), ('owner', 'compartment', 'administration', 'Owner', {yes}, 'all', {no}, {trace})",
                "insert into reg.role_operations (role, operation) values ('reader', 'items.read'), ('desk', 'items.read'), ('support', 'operators.read'), ('support', 'items.read')",
                $"insert into reg.users (subject, email, display_name, status, created_at, created_by, modified_at, modified_by) values ('{Fixtures.Jane}', 'jane@acme.test', 'Jane', 'active', {trace})",
                $"insert into reg.operator_roles (subject, role, granted_at, granted_by) values ('{Fixtures.Jane}', 'support', {now}, 'job:tests')",
                "insert into reg.pending_acts (act_id, kind, role, definition, proposed_at, proposed_by, expires_at) "
                + $"values ('{act}', 'role_definition', 'clerk', '{{\"Scope\":\"compartment\",\"Category\":\"business\",\"DisplayName\":\"Clerk\",\"Operations\":[\"items.read\"],\"AssignsCompartment\":\"none\",\"AssignsPlatform\":false,\"AssignableRoles\":[]}}', {now}, '{Fixtures.John}', {later})",
            })
                await ExecuteAsync(server!, sql, ct);

            var report = await DatabaseLifecycle.InstallAsync([Declaration], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct);
            Assert.Equal(["registry: 0003_reg.sql", "registry: 0004_reg.sql", "registry: 0005_reg.sql"], report.Applied);

            // Nothing anybody held is lost: it is the base's.
            using var host = new TestHost(stores: services => AddStores(services, server!));
            var application = Assert.Single(await host.Applications.ListAsync(ct));
            Assert.Equal((BaseApplication.Code, "0.0.0"), (application.Code, application.Version));
            Assert.All(await host.Catalog.ListAsync(ct), entry => Assert.Equal(BaseApplication.Code, entry.Application));
            Assert.True((await host.Catalog.ListAsync(ct)).Single(entry => entry.Operation == "items.read").HardenedSecondFactor);
            var roles = (await host.Roles.ListAsync(cancellationToken: ct)).ToDictionary(role => role.Name);
            Assert.Equal((true, BaseApplication.Code), (roles["reader"].Declared, roles["reader"].Application));
            Assert.Equal((false, null), (roles["desk"].Declared, roles["desk"].Application));
            Assert.Equal((true, null), (roles["owner"].Declared, roles["owner"].Application));
            Assert.Equal([Fixtures.On("items.read")], roles["desk"].Permissions);

            // An act proposed under the earlier version names its operations without an application: they are the base's.
            Assert.True((await host.Services.GetRequiredService<IValidations>().ValidateAsync(act, Actor.Parse("system:console"), ValidationChannel.Console, ct)).IsSuccess);
            Assert.Equal([Fixtures.On("items.read")], (await host.Roles.GetAsync("clerk", ct)).Value.Permissions);

            // The base declares itself, then the application its own: what the base no longer declares leaves it.
            var change = (await host.InstallAsync(BaseApplication.Manifest("8.0.0", [RegistryModule.Declaration]), ct)).Value;
            Assert.Equal(["items.read"], change.RemovedOperations);
            Assert.Equal(["reader"], change.ReleasedRoles);
            Assert.Equal(1, change.People);
            Assert.DoesNotContain("stellaegis:items.read", host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
            Assert.Contains("stellaegis:operators.read", host.Sink.Last(RightsSinkCallKind.ReplaceAdminGrants)!.Values);
            Assert.True((await host.InstallAsync(ApplicationManifest.Of("shop", "Shop", "1.0.0", [Fixtures.Inventory]) with { Roles = [Fixtures.Reader with { Operations = [Fixtures.ItemsRead] }] }, ct)).IsSuccess);
            Assert.Equal("shop:items.read", Assert.Single((await host.Roles.GetAsync("shop_reader", ct)).Value.Permissions).ToString());
            Assert.Empty((await host.Roles.GetAsync("reader", ct)).Value.Permissions);
        }
        finally
        {
            await DropDatabaseAsync(server!);
        }
    }

    [Fact]
    public async Task The_security_manager_of_Registry_8_0_reaches_the_operators_of_the_applications_once_the_base_is_installed_again()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), $"{Variable} is not set.");
        var ct = TestContext.Current.CancellationToken;
        Task<DbConnection> Open(ModuleDatabase _, CancellationToken token) => OpenAsync(server!, token);
        var (yes, no) = Booleans;
        var trace = $"{Times.Now}, 'job:tests', {Times.Now}, 'job:tests'";
        var john = Actor.Parse(Fixtures.John);

        await CreateDatabaseAsync(server!);
        try
        {
            await DatabaseLifecycle.InstallAsync([Earlier(3)], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct);
            foreach (var sql in new[]
            {
                $"insert into reg.applications (application, names, version, created_at, created_by, modified_at, modified_by) values ('stellaegis', '{{\"en\":\"Stellaegis\"}}', '8.0.0', {trace}), ('shop', '{{\"en\":\"Shop\"}}', '1.0.0', {trace})",
                "insert into reg.roles (role, application, scope, category, display_name, declared, assigns_compartment, assigns_platform, created_at, created_by, modified_at, modified_by) values "
                + $"('support', 'stellaegis', 'platform', 'administration', 'Support', {yes}, 'none', {no}, {trace}), ('security_manager', 'stellaegis', 'platform', 'administration', 'Security manager', {yes}, 'all', {no}, {trace}), "
                + $"('shop_operator', 'shop', 'platform', 'administration', 'Shop operator', {yes}, 'none', {no}, {trace})",
                "insert into reg.role_assignable_roles (role, assignable_role) values ('security_manager', 'support')",
                $"insert into reg.users (subject, email, display_name, status, created_at, created_by, modified_at, modified_by) values ('{Fixtures.John}', 'john@acme.test', 'John', 'active', {trace}), ('{Fixtures.Jane}', 'jane@acme.test', 'Jane', 'active', {trace})",
                $"insert into reg.operator_roles (subject, role, granted_at, granted_by) values ('{Fixtures.John}', 'security_manager', {Times.Now}, 'job:tests'), ('{Fixtures.Jane}', 'shop_operator', {Times.Now}, 'job:tests')",
            })
                await ExecuteAsync(server!, sql, ct);

            Assert.Equal(["registry: 0004_reg.sql", "registry: 0005_reg.sql"], (await DatabaseLifecycle.InstallAsync([Declaration], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct)).Applied);
            using var host = new TestHost(stores: services => AddStores(services, server!));
            Assert.Equal(["support"], (await host.Roles.GetAsync("security_manager", ct)).Value.Assignable.Roles);   // the script changes what nobody assigns
            Assert.Equal(RegistryErrors.RoleNotAssignableCode, (await host.Users.ReachesAsync(Fixtures.Jane, john, ct)).Error!.Code);

            // The same version of the base: what its roles assign is compared, not its number.
            Assert.Contains("security_manager", (await host.InstallAsync(BaseApplication.Manifest("8.0.0", [RegistryModule.Declaration]), ct)).Value.ChangedRoles);
            var assignable = (await host.Roles.GetAsync("security_manager", ct)).Value.Assignable;
            Assert.True(assignable is { LesserPlatform: true, AllPlatform: false, Roles.Count: 0 });
            Assert.True((await host.Users.ReachesAsync(Fixtures.Jane, john, ct)).IsSuccess);
        }
        finally
        {
            await DropDatabaseAsync(server!);
        }
    }

    [Fact]
    public async Task What_a_database_of_Registry_8_1_holds_is_found_by_the_words_the_module_would_have_written()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), $"{Variable} is not set.");
        var ct = TestContext.Current.CancellationToken;
        Task<DbConnection> Open(ModuleDatabase _, CancellationToken token) => OpenAsync(server!, token);
        var trace = $"{Times.Now}, 'job:tests', {Times.Now}, 'job:tests'";
        (string Email, string Name)[] people =
        [
            ("Helene.Dupont@Acme.test", "Hélène DUPONT-O’Brien"), ("j_d+x@acme.test", "  Jean  Durand, (Dr.)  "), ("łukasz@acme.test", "Łukasz Żak"),
            ("no-at-sign", "\"Zoë\" Smith/Jones & Co"), ("ii@acme.test", "Ⅸ 東京 Straße"),
        ];
        (string Name, string Title)[] compartments = [("acme-sud", "L’État (Grand-Est)"), ("globex", "Globex"), ("cafe", "Café; Crème")];

        await CreateDatabaseAsync(server!);
        try
        {
            await DatabaseLifecycle.InstallAsync([Earlier(4)], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct);
            var n = Unicode;
            for (var i = 0; i < people.Length; i++)
                await ExecuteAsync(server!, $"insert into reg.users (subject, email, display_name, status, created_at, created_by, modified_at, modified_by) values ('{i + 1:x32}', {n}'{people[i].Email}', {n}'{people[i].Name}', 'active', {trace})", ct);
            foreach (var (name, title) in compartments)
                await ExecuteAsync(server!, $"insert into reg.compartments (compartment, display_name, status, created_at, created_by, modified_at, modified_by) values ('{name}', {n}'{title}', 'active', {trace})", ct);

            Assert.Equal(["registry: 0005_reg.sql"], (await DatabaseLifecycle.InstallAsync([Declaration], Fixtures.Frame, Open, AppRole, Actor.Job("tests"), ct)).Applied);

            using var host = new TestHost(stores: services => AddStores(services, server!));
            var search = host.Services.GetRequiredService<IRegistrySearch>();
            for (var i = 0; i < people.Length; i++)
                foreach (var word in RegistrySearchTerms.OfUser(people[i].Email, people[i].Name))
                    Assert.Contains((await search.UsersAsync(word, null, 10, ct)).Value.Items, user => user.Subject == $"{i + 1:x32}");
            foreach (var (name, title) in compartments)
                foreach (var word in RegistrySearchTerms.OfCompartment(Compartment.Parse(name), title))
                    Assert.Contains((await search.CompartmentsAsync(word, null, 10, ct)).Value.Items, found => found.Compartment.Value == name);

            // Recorded again as they are, the module takes away the punctuation the script held for a word — "&" on its
            // own, or "ⅸ", which is no letter —, and adds nothing: the words it writes were all there.
            var expected = 0;
            for (var i = 0; i < people.Length; i++)
                expected += RegistrySearchTerms.OfUser(people[i].Email, people[i].Name).Count;
            Assert.InRange(await CountAsync(server!, "select count(*) from reg.user_search_terms", ct), expected, expected + 2);
            for (var i = 0; i < people.Length; i++)
                Assert.True((await host.Users.RecordAsync($"{i + 1:x32}", people[i].Email, people[i].Name, Actor.Job("tests"), ct)).IsSuccess);
            Assert.Equal(expected, await CountAsync(server!, "select count(*) from reg.user_search_terms", ct));
        }
        finally
        {
            await DropDatabaseAsync(server!);
        }
    }

    private async Task ExecuteAsync(string server, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(server, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<int> CountAsync(string server, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(server, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    /// <summary>Runs <paramref name="sql"/> on a connection that is closed after it.</summary>
    protected static async Task RunAsync(DbConnection connection, string sql)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>The upgrade on PostgreSQL (<see cref="UpgradeTests"/>).</summary>
public sealed class PostgreSqlUpgradeTests : UpgradeTests
{
    /// <inheritdoc/>
    protected override string Variable => "STELLAEGIS_TEST_POSTGRESQL";

    /// <inheritdoc/>
    protected override ModuleDatabase Declaration => PostgreSqlDatabase.Value;

    /// <inheritdoc/>
    protected override ModuleDatabase Earlier(int scripts) => ModuleDatabase.PostgreSql<RegistryModule>(PostgreSqlDatabase.Schema)
        .WithScripts(PostgreSqlDatabase.Value.Scripts.Take(scripts));

    /// <inheritdoc/>
    protected override void AddStores(IServiceCollection services, string server)
        => services.AddStellaegisRegistryPostgreSQL(options => options.ConnectionString = ApplicationConnectionString(server));

    /// <inheritdoc/>
    protected override (string True, string False) Booleans => ("true", "false");

    /// <inheritdoc/>
    protected override (string Now, string Later) Times => ("now()", "now() + interval '7 days'");

    /// <inheritdoc/>
    protected override async Task CreateDatabaseAsync(string server)
    {
        await RunAsync(new NpgsqlConnection(server), $"drop database if exists \"{Database}\" with (force)");
        await RunAsync(new NpgsqlConnection(server), $"create database \"{Database}\"");
        await RunAsync(new NpgsqlConnection(server), $"""
            do $$ begin
              create role {AppRole} login password '{AppRole}';
            exception when duplicate_object or unique_violation then null;
            end $$;
            """);
    }

    /// <inheritdoc/>
    protected override Task DropDatabaseAsync(string server)
        => RunAsync(new NpgsqlConnection(server), $"drop database if exists \"{Database}\" with (force)");

    /// <inheritdoc/>
    protected override async Task<DbConnection> OpenAsync(string server, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(server) { Database = Database, Pooling = false }.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    /// <inheritdoc/>
    protected override async Task<DbConnection> OpenApplicationAsync(string server, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(ApplicationConnectionString(server));
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string ApplicationConnectionString(string server) => new NpgsqlConnectionStringBuilder(server)
    {
        Database = Database,
        Username = AppRole,
        Password = AppRole,
        Pooling = false,
    }.ConnectionString;
}

/// <summary>The upgrade on SQL Server (<see cref="UpgradeTests"/>).</summary>
public sealed class SqlServerUpgradeTests : UpgradeTests
{
    /// <inheritdoc/>
    protected override string Variable => "STELLAEGIS_TEST_SQLSERVER";

    /// <inheritdoc/>
    protected override ModuleDatabase Declaration => SqlServerDatabase.Value;

    /// <inheritdoc/>
    protected override ModuleDatabase Earlier(int scripts) => ModuleDatabase.SqlServer<RegistryModule>(SqlServerDatabase.Schema)
        .WithScripts(SqlServerDatabase.Value.Scripts.Take(scripts));

    /// <inheritdoc/>
    protected override void AddStores(IServiceCollection services, string server)
        => services.AddStellaegisRegistrySqlServer(options => options.ConnectionString = ConnectionString(server));

    /// <inheritdoc/>
    protected override (string True, string False) Booleans => ("1", "0");

    /// <inheritdoc/>
    protected override string Unicode => "N";

    /// <inheritdoc/>
    protected override (string Now, string Later) Times => ("sysdatetimeoffset()", "dateadd(day, 7, sysdatetimeoffset())");

    /// <inheritdoc/>
    protected override async Task CreateDatabaseAsync(string server)
    {
        await DropDatabaseAsync(server);
        await RunAsync(Master(server), $"create database [{Database}] collate French_100_CI_AS");
    }

    /// <inheritdoc/>
    protected override Task DropDatabaseAsync(string server)
        => RunAsync(Master(server), $"""
            if db_id(N'{Database}') is not null
            begin
              alter database [{Database}] set single_user with rollback immediate;
              drop database [{Database}];
            end
            """);

    /// <inheritdoc/>
    protected override async Task<DbConnection> OpenAsync(string server, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(ConnectionString(server));
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string ConnectionString(string server)
        => new SqlConnectionStringBuilder(server) { InitialCatalog = Database, Pooling = false }.ConnectionString;

    private static SqlConnection Master(string server)
        => new(new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString);
}
