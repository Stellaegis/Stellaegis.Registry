using System.Data;
using Npgsql;
using NpgsqlTypes;
using Stellaegis.Primitives;

namespace Stellaegis.Registry.PostgreSQL;

/// <summary>
/// The lists of the compartments, of the users and of the members read a page at a time, and the words they are found
/// by, in <c>reg.compartment_search_terms</c> and <c>reg.user_search_terms</c>.
/// </summary>
/// <remarks>
/// The index of the words is walked in its order from the first prefix, so a page of a search of one word costs what it
/// returns, however many rows match; with several, it may walk every row the first one finds. A row whose several words begin with it is returned at the first of them only, on this page or on
/// another. A further word is looked up for each row walked, one at most: written as an "exists", the planner gathers
/// every row of both words, and sorts them, to return one page. A word begins with a prefix when it is between the
/// prefix and the prefix followed by the last character there is, which an index serves whatever the plan, where a
/// "like" needs its pattern known.
/// </remarks>
internal sealed class SearchRepository(NpgsqlConnection connection, Func<NpgsqlTransaction?> transaction)
{
    private const string CompartmentColumns = "c.compartment, c.display_name, c.status, c.created_at, c.created_by, c.modified_at, c.modified_by, c.owner_subject";
    private const string UserColumns = "u.subject, u.email, u.display_name, u.status, u.created_at, u.created_by, u.modified_at, u.modified_by";

    public Task<int> CountCompartmentsAsync(CancellationToken cancellationToken)
        => CountAsync("select count(*) from reg.compartments", null, cancellationToken);

    public Task<int> CountUsersAsync(CancellationToken cancellationToken)
        => CountAsync("select count(*) from reg.users", null, cancellationToken);

    public Task<int> CountMembersAsync(string compartment, CancellationToken cancellationToken)
        => CountAsync("select count(*) from reg.memberships where compartment = @member_of", compartment, cancellationToken);

    public Task<IReadOnlyList<SearchMatch<CompartmentRecord>>> ReadCompartmentsAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken)
        => ReadAsync(
            prefixes.Count == 0
                ? $"""
                   select c.compartment as search_key, {CompartmentColumns}
                   from reg.compartments c
                   {(after is null ? "" : "where c.compartment > @after_id")}
                   order by c.compartment
                   limit @limit
                   """
                : $"""
                   select w.term as search_key, {CompartmentColumns}
                   from reg.compartment_search_terms w
                   join reg.compartments c on c.compartment = w.compartment
                   {OtherWords("reg.compartment_search_terms", "compartment", prefixes)}
                   where {FirstWord("reg.compartment_search_terms", "compartment", after)}
                   order by w.term, w.compartment
                   limit @limit
                   """,
            null, prefixes, after, limit,
            row => (CompartmentRepository.Read(row), row.GetString("compartment")), cancellationToken);

    public Task<IReadOnlyList<SearchMatch<UserRecord>>> ReadUsersAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken)
        => ReadAsync(
            prefixes.Count == 0
                ? $"""
                   select u.email as search_key, {UserColumns}
                   from reg.users u
                   {(after is null ? "" : "where (u.email collate \"C\", u.subject) > (@after_key, @after_id)")}
                   order by u.email collate "C", u.subject
                   limit @limit
                   """
                : $"""
                   select w.term as search_key, {UserColumns}
                   from reg.user_search_terms w
                   join reg.users u on u.subject = w.subject
                   {OtherWords("reg.user_search_terms", "subject", prefixes)}
                   where {FirstWord("reg.user_search_terms", "subject", after)}
                   order by w.term, w.subject
                   limit @limit
                   """,
            null, prefixes, after, limit,
            row => (UserRepository.Read(row), row.GetString("subject")), cancellationToken);

    // From the members, "materialized" keeping it so, never from the index of the words or of the e-mails: the planner
    // supposes the members spread evenly along it, and walks the whole base when they are not. A page costs the size of
    // the compartment, however many people the base holds. Who they are and their roles are read for the page only.
    public Task<IReadOnlyList<SearchMatch<MemberRecord>>> ReadMembersAsync(Compartment compartment, IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken)
        => ReadAsync(
            $"""
            with members as materialized (
              select subject, granted_at, granted_by from reg.memberships where compartment = @member_of
            )
            select p.search_key, {UserColumns}, p.granted_at, p.granted_by,
                   array(select r.role from reg.member_roles r where r.subject = p.subject and r.compartment = @member_of order by r.role) as roles
            from (
              {(prefixes.Count == 0
                ? $"""
                   select e.email collate "C" as search_key, w.*
                   from members w
                   join reg.users e on e.subject = w.subject
                   {(after is null ? "" : "where (e.email collate \"C\", w.subject) > (@after_key, @after_id)")}
                   """
                : $"""
                   select f.term as search_key, w.*
                   from members w
                   cross join lateral (select t.term from reg.user_search_terms t where t.subject = w.subject and t.term >= @prefix and t.term < @prefix || chr(1114111) order by t.term limit 1) f
                   {OtherWords("reg.user_search_terms", "subject", prefixes)}
                   {(after is null ? "" : "where (f.term, w.subject) > (@after_key, @after_id)")}
                   """)}
              order by search_key, w.subject
              limit @limit
            ) p
            join reg.users u on u.subject = p.subject
            order by p.search_key, p.subject
            """,
            compartment.Value, prefixes, after, limit,
            row =>
            {
                var user = UserRepository.Read(row);
                var granted = new Stamp(Names.At(row.GetFieldValue<DateTimeOffset>("granted_at")), Actor.Parse(row.GetString("granted_by")));
                return (new MemberRecord(user, new Membership(user.Subject, compartment, row.GetFieldValue<string[]>("roles"), granted)), user.Subject);
            }, cancellationToken);

    public async Task<IReadOnlyList<CompartmentRecord>> LookupCompartmentsAsync(IReadOnlyCollection<string> compartments, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select {CompartmentColumns} from reg.compartments c where c.compartment = any(@compartments) order by c.compartment",
            connection, transaction());
        command.Parameters.Add("compartments", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = compartments.ToArray();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var records = new List<CompartmentRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            records.Add(CompartmentRepository.Read(reader));
        return records;
    }

    /// <summary>Replaces the words of a user, in the transaction that wrote them: the row it holds keeps two writers apart.</summary>
    public Task ReplaceUserTermsAsync(UserRecord user, CancellationToken cancellationToken)
        => ReplaceTermsAsync("reg.user_search_terms", "subject", user.Subject, RegistrySearchTerms.OfUser(user.Email, user.DisplayName), cancellationToken);

    /// <summary>Replaces the words of a compartment, in the transaction that wrote it.</summary>
    public Task ReplaceCompartmentTermsAsync(CompartmentRecord compartment, CancellationToken cancellationToken)
        => ReplaceTermsAsync("reg.compartment_search_terms", "compartment", compartment.Compartment.Value,
            RegistrySearchTerms.OfCompartment(compartment.Compartment, compartment.DisplayName), cancellationToken);

    private static string FirstWord(string table, string id, SearchCursor? after)
        => $"""
           w.term >= @prefix and w.term < @prefix || chr(1114111)
             and not exists (select 1 from {table} o where o.{id} = w.{id} and o.term >= @prefix and o.term < w.term)
             {(after is null ? "" : $"and (w.term, w.{id}) > (@after_key, @after_id)")}
           """;

    private static string OtherWords(string table, string id, IReadOnlyList<string> prefixes)
        => string.Concat(prefixes.Skip(1).Select((_, i) =>
            $"cross join lateral (select 1 from {table} e where e.{id} = w.{id} and e.term >= @other{i} and e.term < @other{i} || chr(1114111) limit 1) e{i} "));

    private async Task<IReadOnlyList<SearchMatch<T>>> ReadAsync<T>(
        string sql, string? memberOf, IReadOnlyList<string> prefixes, SearchCursor? after, int limit, Func<NpgsqlDataReader, (T Item, string Id)> read, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction());
        if (memberOf is not null)
            command.Parameters.Add("member_of", NpgsqlDbType.Text).Value = memberOf;
        if (prefixes.Count > 0)
            command.Parameters.Add("prefix", NpgsqlDbType.Text).Value = prefixes[0];
        for (var i = 1; i < prefixes.Count; i++)
            command.Parameters.Add($"other{i - 1}", NpgsqlDbType.Text).Value = prefixes[i];
        if (after is not null)
        {
            command.Parameters.Add("after_key", NpgsqlDbType.Text).Value = after.Key;
            command.Parameters.Add("after_id", NpgsqlDbType.Text).Value = after.Id;
        }
        command.Parameters.Add("limit", NpgsqlDbType.Integer).Value = limit;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var matches = new List<SearchMatch<T>>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var (item, id) = read(reader);
            matches.Add(new SearchMatch<T>(reader.GetString("search_key"), id, item));
        }
        return matches;
    }

    private async Task<int> CountAsync(string sql, string? memberOf, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction());
        if (memberOf is not null)
            command.Parameters.Add("member_of", NpgsqlDbType.Text).Value = memberOf;
        return checked((int)(long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!);
    }

    // The words already there are left alone: a change of status, or the same name recorded again, writes none.
    private async Task ReplaceTermsAsync(string table, string id, string value, IReadOnlyCollection<string> terms, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            delete from {table} where {id} = @id and term <> all(@terms);
            insert into {table} (term, {id}) select t.term, @id from unnest(@terms) as t (term) on conflict do nothing
            """,
            connection, transaction());
        command.Parameters.Add("id", NpgsqlDbType.Text).Value = value;
        command.Parameters.Add("terms", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = terms.ToArray();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
