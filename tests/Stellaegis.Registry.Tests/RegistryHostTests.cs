using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Data;
using Stellaegis.Primitives.Hosting;

namespace Stellaegis.Registry.Tests;

/// <summary>
/// A host assembled on the stores of an engine, as an enterprise host is: the database installed by the fixture,
/// verified at startup under the application's role.
/// </summary>
public abstract class RegistryHostTests(IRegistryDatabaseFixture database)
{
    /// <summary>The declaration of the database of the engine.</summary>
    protected abstract ModuleDatabase Declaration { get; }

    /// <summary>The configuration key of the connection string of the adapter.</summary>
    protected abstract string ConnectionStringKey { get; }

    /// <summary>Registers the registry on the adapter, its options bound from <paramref name="configuration"/>.</summary>
    protected abstract void AddRegistry(IServiceCollection services, IConfiguration configuration);

    /// <summary>Registers the registry on the adapter, its connection string given.</summary>
    protected abstract void AddRegistry(IServiceCollection services, string connectionString);

    /// <summary>Makes the stores, and the verification, connect under the application's role, when the connection string does not.</summary>
    protected virtual void UnderApplicationRole(IServiceCollection services)
    {
    }

    /// <summary>The statement that renames the record of the installation away, or back.</summary>
    protected abstract string RenameRecordSql(bool back);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost BuildHost(params IEnumerable<(string Key, string Value)> settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ConnectionStringKey] = database.AppConnectionString,
        });
        builder.Configuration.AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value));
        builder.Services
            .AddStellaegisFrame(Fixtures.Frame)
            .AddStellaegisValidation()
            .AddStellaegisDatabaseVerification();
        AddRegistry(builder.Services, builder.Configuration);
        UnderApplicationRole(builder.Services);
        return builder.Build();
    }

    [Fact]
    public async Task The_host_verifies_the_installed_database_at_startup_under_the_application_role()
    {
        database.SkipWhenUnavailable();
        using var host = BuildHost();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);

        Assert.Equal([Declaration], host.Services.GetStellaegisModuleDatabases());
        Assert.Contains(host.Services.GetStellaegisModules(), module => module.Module == typeof(RegistryModule));
    }

    [Fact]
    public async Task The_options_of_the_invitations_are_read_from_the_configuration_and_validated_at_startup()
    {
        database.SkipWhenUnavailable();

        using var host = BuildHost(("Stellaegis:Registry:Invitations:HandDelivery", "true"), ("Stellaegis:Registry:Invitations:Lifetime", "2.00:00:00"));
        var invitations = host.Services.GetRequiredService<IOptions<RegistryOptions>>().Value.Invitations;
        Assert.Equal((true, TimeSpan.FromDays(2), InvitationOptions.MinimumRetention), (invitations.HandDelivery, invitations.Lifetime, invitations.Retention));

        using var wrong = BuildHost(("Stellaegis:Registry:Invitations:Retention", "1.00:00:00"));
        Assert.Contains("Retention", (await Assert.ThrowsAsync<OptionsValidationException>(() => wrong.StartAsync(Ct))).Message);
    }

    [Fact]
    public async Task A_host_whose_database_is_not_installed_refuses_to_start()
    {
        database.SkipWhenUnavailable();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services
            .AddStellaegisFrame(Fixtures.Frame)
            .AddStellaegisDatabaseVerification();
        AddRegistry(builder.Services, database.AppConnectionString);
        UnderApplicationRole(builder.Services);
        using var host = builder.Build();
        await using (var connection = await database.OpenAsync(asApplication: false, Ct))
        await using (var command = connection.CreateCommand())
        {
            // The record of the installation is what the verification reads first: without it, nothing was installed.
            command.CommandText = RenameRecordSql(back: false);
            await command.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));
            Assert.Contains("registry is not installed", exception.Message);
        }
        finally
        {
            await using var connection = await database.OpenAsync(asApplication: false, Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = RenameRecordSql(back: true);
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    public void An_empty_connection_string_refuses_the_store()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        AddRegistry(services, " ");
        using var provider = services.BuildServiceProvider();

        // The options are validated before the store is built: the host's validation at startup says the same.
        var exception = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => provider.GetRequiredService<ICompartmentStore>());

        Assert.Contains("ConnectionString is required", exception.Message);
    }
}
