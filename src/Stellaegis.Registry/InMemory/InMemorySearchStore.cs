using Stellaegis.Primitives;

namespace Stellaegis.Registry.InMemory;

/// <summary>The readings of <see cref="IRegistrySearchStore"/> over the dictionaries: the words are computed at each search.</summary>
internal sealed class InMemorySearchStore(InMemoryRegistryData data, IMembershipStore memberships) : IRegistrySearchStore
{
    public Task<int> CountCompartmentsAsync(CancellationToken cancellationToken = default) => Task.FromResult(data.Compartments.Count);

    public Task<IReadOnlyList<SearchMatch<CompartmentRecord>>> ReadCompartmentsAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken = default)
        => Task.FromResult(Read(data.Compartments.Values, record => record.Compartment.Value, record => record.Compartment.Value,
            record => RegistrySearchTerms.OfCompartment(record.Compartment, record.DisplayName), prefixes, after, limit));

    public Task<IReadOnlyList<CompartmentRecord>> LookupCompartmentsAsync(IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CompartmentRecord>>(compartments.Select(data.Compartments.GetValueOrDefault).OfType<CompartmentRecord>().ToList());

    public Task<int> CountUsersAsync(CancellationToken cancellationToken = default) => Task.FromResult(data.Users.Count);

    public Task<IReadOnlyList<SearchMatch<UserRecord>>> ReadUsersAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken = default)
        => Task.FromResult(Read(data.Users.Values, user => user.Email, user => user.Subject, TermsOf, prefixes, after, limit));

    public Task<int> CountMembersAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Memberships.Keys.Count(key => key.Compartment == compartment));

    public async Task<IReadOnlyList<SearchMatch<MemberRecord>>> ReadMembersAsync(Compartment compartment, IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken = default)
    {
        var members = (await memberships.ListByCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false))
            .Where(membership => data.Users.ContainsKey(membership.Subject))
            .Select(membership => new MemberRecord(data.Users[membership.Subject], membership));
        return Read(members, member => member.User.Email, member => member.User.Subject, member => TermsOf(member.User), prefixes, after, limit);
    }

    private static IReadOnlyCollection<string> TermsOf(UserRecord user) => RegistrySearchTerms.OfUser(user.Email, user.DisplayName);

    private static IReadOnlyList<SearchMatch<T>> Read<T>(
        IEnumerable<T> rows, Func<T, string> keyOf, Func<T, string> idOf, Func<T, IReadOnlyCollection<string>> termsOf,
        IReadOnlyList<string> prefixes, SearchCursor? after, int limit)
    {
        var matches = new List<SearchMatch<T>>();
        foreach (var row in rows)
        {
            if (prefixes.Count == 0)
            {
                matches.Add(new SearchMatch<T>(keyOf(row), idOf(row), row));
                continue;
            }
            var terms = termsOf(row);
            if (prefixes.All(prefix => terms.Any(term => term.StartsWith(prefix, StringComparison.Ordinal))))
                matches.Add(new SearchMatch<T>(terms.Where(term => term.StartsWith(prefixes[0], StringComparison.Ordinal)).Min(StringComparer.Ordinal)!, idOf(row), row));
        }
        return matches
            .Where(match => after is null || string.CompareOrdinal(match.Key, after.Key) is var order && (order > 0 || (order == 0 && string.CompareOrdinal(match.Id, after.Id) > 0)))
            .OrderBy(match => match.Key, StringComparer.Ordinal).ThenBy(match => match.Id, StringComparer.Ordinal)
            .Take(limit)
            .ToList();
    }
}
