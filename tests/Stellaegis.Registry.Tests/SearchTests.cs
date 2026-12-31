using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using Stellaegis.Registry.PostgreSQL;
using Stellaegis.Registry.SqlServer;
using static Stellaegis.Registry.Tests.Fixtures;

namespace Stellaegis.Registry.Tests;

/// <summary>The words a user and a compartment are found by.</summary>
public sealed class SearchTermsTests
{
    [Fact]
    public void A_user_is_found_by_their_email_its_domain_and_each_part_of_their_name()
        => Assert.Equal(
            ["acme.test", "brien", "dupont", "dupont-o'brien", "helene", "helene.dupont@acme.test", "o"],
            RegistrySearchTerms.OfUser("helene.dupont@acme.test", "Hélène  DUPONT-O’Brien").Order(StringComparer.Ordinal));

    [Fact]
    public void A_compartment_is_found_by_its_name_and_each_part_of_what_people_call_it()
        => Assert.Equal(
            ["acme", "acme-sud", "est", "etat", "grand", "grand-est", "l", "l'etat", "sud"],
            RegistrySearchTerms.OfCompartment(Compartment.Parse("acme-sud"), "L’État (Grand-Est)").Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("", "nobody")]
    [InlineData("jane@acme.test", "\ud800 half a pair")]
    [InlineData("jane@acme.test", "— ! —")]
    public void No_name_nor_address_breaks_the_words(string email, string displayName)
    {
        Assert.DoesNotContain(string.Empty, RegistrySearchTerms.OfUser(email, displayName));
        Assert.DoesNotContain(string.Empty, RegistrySearchTerms.OfCompartment(Acme, displayName));
    }

    [Theory]
    [InlineData("  Dupont,  HÉL ", new[] { "dupont", "hel" })]
    [InlineData("@acme.test", new[] { "acme.test" })]
    [InlineData("marie marie", new[] { "marie" })]
    [InlineData(" --- ", new string[0])]
    public void A_search_is_folded_as_the_words_are_the_longest_first(string text, string[] words)
        => Assert.Equal(words, RegistrySearchTerms.Parse(text));
}

/// <summary>The lists read a page at a time, and their search: the same scenarios on every store.</summary>
public abstract class SearchTestsBase
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected abstract TestHost CreateHost();

    private static readonly Compartment Globex = Compartment.Parse("globex");

    private static IRegistrySearch Search(TestHost host) => host.Services.GetRequiredService<IRegistrySearch>();

    private static string Subject(int i) => $"{i:x32}";

    private static async Task RecordAsync(TestHost host, int i, string email, string displayName)
        => Assert.True((await host.Users.RecordAsync(Subject(i), email, displayName, By, Ct)).IsSuccess);

    /// <summary>Every row of the pages of <paramref name="take"/>, and the count each says.</summary>
    private static async Task<List<T>> AllAsync<T>(Func<string?, Task<Result<SearchPage<T>>>> read, int take, int total)
    {
        var seen = new List<T>();
        string? token = null;
        do
        {
            var page = (await read(token)).Value;
            Assert.Equal(total, page.TotalCount);
            Assert.True(page.Items.Count == take || page.ContinuationToken is null);
            seen.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);
        return seen;
    }

    [Fact]
    public async Task The_pages_follow_one_another_without_a_gap_nor_a_repeat()
    {
        using var host = CreateHost();
        await host.InstallAsync(Installed, Ct);
        foreach (var compartment in new[] { Acme, Globex })
            Assert.True((await host.Compartments.CreateAsync(compartment, "Company", By, Ct)).IsSuccess);
        for (var i = 1; i <= 13; i++)
        {
            Assert.True((await host.Compartments.CreateAsync(Compartment.Parse($"company{i:00}"), $"Company {i}", By, Ct)).IsSuccess);
            // The same address several times: only the subject tells the rows apart.
            await RecordAsync(host, i, i % 3 == 0 ? "person@acme.test" : $"person{i:00}@acme.test", $"Person {i} Personne");
            await host.Memberships.AddAsync(Subject(i), i <= 11 ? Acme : Globex, By, Ct);
        }
        var search = Search(host);

        foreach (var text in new[] { null, "  ", "pers", "acme per" })
        {
            Assert.Equal(13, (await AllAsync(token => search.UsersAsync(text, token, 4, Ct), 4, 13)).Select(user => user.Subject).Distinct().Count());
            var members = await AllAsync(token => search.MembersAsync(Acme, text, token, 4, Ct), 4, 11);
            Assert.Equal(Enumerable.Range(1, 11).Select(Subject), members.Select(member => member.User.Subject).Order(StringComparer.Ordinal));
            Assert.All(members, member => Assert.Equal((member.User.Subject, Acme, By), (member.Membership.Subject, member.Membership.Compartment, member.Membership.Granted.By)));
        }
        foreach (var text in new[] { null, "comp" })
            Assert.Equal(15, (await AllAsync(token => search.CompartmentsAsync(text, token, 4, Ct), 4, 15)).Select(record => record.Compartment).Distinct().Count());

        // Listed in order, and a page that ends on the last row says so.
        var listed = (await search.CompartmentsAsync(null, null, 15, Ct)).Value;
        Assert.Null(listed.ContinuationToken);
        Assert.Equal(["acme", "company01", "company02"], listed.Items.Take(3).Select(record => record.Compartment.Value));
    }

    [Fact]
    public async Task A_person_is_found_by_the_beginning_of_each_word_of_their_name_or_address_whatever_the_case_and_the_accents()
    {
        using var host = CreateHost();
        await RecordAsync(host, 1, "h.dupont@acme.test", "Hélène Dupont-O’Brien");
        await RecordAsync(host, 2, "jd@globex.test", "Jean Dupont");
        await RecordAsync(host, 3, "a_b@globex.test", "100% Sure");
        var search = Search(host);
        async Task<string> Found(string text) => string.Join(",", (await search.UsersAsync(text, null, 10, Ct)).Value.Items.Select(user => user.Subject[^1]).Order());

        Assert.Equal("1,2", await Found("DUP"));
        Assert.Equal("1", await Found("dupont helene"));
        Assert.Equal("1", await Found("BRIEN"));
        Assert.Equal("1", await Found("dupont-o'b"));
        Assert.Equal("2,3", await Found("globex"));
        Assert.Equal("2", await Found("jd@glo"));
        Assert.Equal("", await Found("upont"));
        // What the engine would read as a pattern is what the person typed.
        Assert.Equal("", await Found("j%nt"));
        Assert.Equal("", await Found("d_pont"));
        Assert.Equal("", await Found("[hj]e"));
        Assert.Equal("3", await Found("a_b"));
        Assert.Equal("", await Found("---"));
    }

    [Fact]
    public async Task What_changes_is_found_by_its_new_words_and_no_longer_by_the_former()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        var search = Search(host);
        async Task<int> Users(string text) => (await search.UsersAsync(text, null, 10, Ct)).Value.Items.Count;
        async Task<int> Compartments(string text) => (await search.CompartmentsAsync(text, null, 10, Ct)).Value.Items.Count;

        await host.Users.RecordAsync(Jane, "jane@globex.test", "Jane Martin", By, Ct);
        Assert.Equal((1, 1, 0, 1), (await Users("martin"), await Users("jane glo"), await Users("jane acme"), await Users("john acme")));
        Assert.True((await host.Users.DeactivateAsync(Jane, By, Ct)).IsSuccess);
        Assert.Equal(1, await Users("martin"));

        Assert.True((await host.Compartments.RenameAsync(Acme, "Société Générale", By, Ct)).IsSuccess);
        Assert.Equal((1, 0, 1), (await Compartments("generale soc"), await Compartments("sa"), await Compartments("acme")));
        Assert.True((await host.Compartments.TerminateAsync(Acme, By, Ct)).IsSuccess);
        Assert.Equal(CompartmentStatus.Terminated, Assert.Single((await search.CompartmentsAsync("generale", null, 10, Ct)).Value.Items).Status);
    }

    [Fact]
    public async Task A_member_comes_with_who_they_are_and_their_roles_in_that_compartment_only()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        Assert.True((await host.Compartments.CreateAsync(Globex, "Globex", By, Ct)).IsSuccess);
        await host.Memberships.AddAsync(Jane, Acme, By, Ct);
        await host.Memberships.AddAsync(John, Acme, By, Ct);
        await host.Memberships.AddAsync(Jane, Globex, By, Ct);
        foreach (var role in new[] { "reader", "accountant" })
            Assert.True((await host.Memberships.AssignRoleAsync(Jane, Acme, role, By, Ct)).IsSuccess);
        var search = Search(host);

        foreach (var text in new[] { null, "j" })
        {
            var members = (await search.MembersAsync(Acme, text, null, 10, Ct)).Value.Items.ToDictionary(member => member.User.DisplayName, member => member.Membership.Roles);
            Assert.Equal(["accountant", "reader"], members["Jane Admin"]);
            Assert.Empty(members["John Doe"]);
        }
        Assert.Empty(Assert.Single((await search.MembersAsync(Globex, "jane", null, 10, Ct)).Value.Items).Membership.Roles);
        Assert.Empty((await search.MembersAsync(Globex, "john", null, 10, Ct)).Value.Items);   // a user, not a member there
        Assert.Equal(RegistryErrors.CompartmentNotFoundCode, (await search.MembersAsync(Compartment.Parse("nowhere"), null, null, 10, Ct)).Error!.Code);
    }

    [Fact]
    public async Task Compartments_are_read_by_their_names_and_the_one_a_person_owns_is_found()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        Assert.True((await host.Compartments.CreateAsync(Globex, "Globex", Jane, By, Ct)).IsSuccess);

        var found = (await Search(host).LookupCompartmentsAsync([Globex, Compartment.Parse("nowhere"), Acme, Globex], Ct)).Value;
        Assert.Equal(["Acme SA", "Globex"], found.Select(record => record.DisplayName).Order(StringComparer.Ordinal));
        Assert.Empty((await Search(host).LookupCompartmentsAsync([], Ct)).Value);
        Assert.Equal(RegistryErrors.InvalidPageCode, (await Search(host).LookupCompartmentsAsync([.. Enumerable.Range(0, 501).Select(i => Compartment.Parse($"c{i:000}"))], Ct)).Error!.Code);

        var compartments = host.Services.GetRequiredService<ICompartmentStore>();
        Assert.Equal(Globex, (await compartments.FindOwnedAsync(Jane, Ct))!.Compartment);
        Assert.Null(await compartments.FindOwnedAsync(John, Ct));
    }

    [Fact]
    public async Task A_page_a_search_or_a_token_out_of_bounds_is_refused_with_its_code()
    {
        using var host = await CreateHost().InstalledAsync(Ct);
        var search = Search(host);

        Assert.Equal(RegistryErrors.InvalidPageCode, (await search.UsersAsync(null, null, 0, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.InvalidPageCode, (await search.CompartmentsAsync(null, null, 501, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.InvalidSearchCode, (await search.UsersAsync(new string('a', 201), null, 10, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.InvalidSearchCode, (await search.MembersAsync(Acme, "a b c d e f g h i", null, 10, Ct)).Error!.Code);
        Assert.Equal(RegistryErrors.InvalidSearchCode, (await search.UsersAsync("jane\0", null, 10, Ct)).Error!.Code);
        foreach (var token in new[] { "not a token!", "AAAA", Convert.ToBase64String(new byte[20]), new string('_', 60) })
            Assert.Equal(RegistryErrors.InvalidContinuationTokenCode, (await search.UsersAsync(null, token, 10, Ct)).Error!.Code);
        // A token of another list, or of another search, moves the page and breaks nothing.
        var token2 = (await search.UsersAsync(null, null, 1, Ct)).Value.ContinuationToken;
        Assert.True((await search.CompartmentsAsync("acme", token2, 10, Ct)).IsSuccess);
        Assert.True((await search.CompartmentsAsync(null, token2, 10, Ct)).IsSuccess);
    }
}

/// <summary>The search on the in-memory stores.</summary>
public sealed class InMemorySearchTests : SearchTestsBase
{
    private protected override TestHost CreateHost() => new();
}

/// <summary>The search on the PostgreSQL stores, under the application's role.</summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlSearchTests(PostgreSqlFixture database) : SearchTestsBase, IAsyncLifetime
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

/// <summary>The search on the SQL Server stores, under the application's identity.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SqlServerSearchTests(SqlServerFixture database) : SearchTestsBase, IAsyncLifetime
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
