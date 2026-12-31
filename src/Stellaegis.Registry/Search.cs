using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Stellaegis.Primitives;

namespace Stellaegis.Registry;

/// <summary>
/// Reads the compartments, the users and the members of a compartment a page at a time, however many there are: all of
/// them, or those whose words begin with the words of a search. The next page starts after the last row of this one
/// rather than at a count of rows, so that the last page costs what the first does.
/// </summary>
/// <remarks>
/// A text finds what has, for each of its words, a word that begins with it, whatever the case and the accents
/// (<see cref="RegistrySearchTerms"/>): the rules of the search of the accounts of <c>Stellaegis.Identity</c>. What is
/// found comes in the order of the word found. The size of a page, the length of a text and the token are checked here:
/// <see cref="RegistryErrors.InvalidPage"/>, <see cref="RegistryErrors.InvalidSearch"/>, <see cref="RegistryErrors.InvalidContinuationToken"/>.
/// </remarks>
public interface IRegistrySearch
{
    /// <summary>The most rows a page holds.</summary>
    public const int MaxTake = 500;

    /// <summary>The longest text a search takes.</summary>
    public const int MaxTextLength = 200;

    /// <summary>The most words a search takes.</summary>
    public const int MaxWords = 8;

    /// <summary>A page of the compartments, terminated ones included: all of them by name, or those found by their name or their display name.</summary>
    /// <param name="text">What to look for; blank for all of them.</param>
    /// <param name="continuationToken">The token of the previous page, given with the same text; none for the first page.</param>
    /// <param name="take">How many at most, 1 to <see cref="MaxTake"/>.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    Task<Result<SearchPage<CompartmentRecord>>> CompartmentsAsync(string? text, string? continuationToken, int take, CancellationToken cancellationToken = default);

    /// <summary>A page of the users, deactivated ones included: all of them by e-mail, or those found by their display name or their e-mail.</summary>
    /// <param name="text">What to look for; blank for all of them.</param>
    /// <param name="continuationToken">The token of the previous page, given with the same text; none for the first page.</param>
    /// <param name="take">How many at most, 1 to <see cref="MaxTake"/>.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    Task<Result<SearchPage<UserRecord>>> UsersAsync(string? text, string? continuationToken, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// A page of the members of a compartment, each with who they are and their roles: all of them by e-mail, or those
    /// found by their display name or their e-mail. <see cref="RegistryErrors.CompartmentNotFound"/> when there is no such compartment.
    /// </summary>
    /// <param name="compartment">The compartment.</param>
    /// <param name="text">What to look for; blank for all of them.</param>
    /// <param name="continuationToken">The token of the previous page, given with the same compartment and text; none for the first page.</param>
    /// <param name="take">How many at most, 1 to <see cref="MaxTake"/>.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    Task<Result<SearchPage<MemberRecord>>> MembersAsync(Compartment compartment, string? text, string? continuationToken, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// The compartments with those names, for a screen that shows what people call them; one that does not exist is left
    /// out. <see cref="MaxTake"/> names at most: <see cref="RegistryErrors.InvalidPage"/> beyond.
    /// </summary>
    Task<Result<IReadOnlyList<CompartmentRecord>>> LookupCompartmentsAsync(IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default);
}

/// <summary>A page of what was listed or found.</summary>
/// <param name="Items">The rows of the page.</param>
/// <param name="TotalCount">How many there are in all, whatever the text, when the first page was read.</param>
/// <param name="ContinuationToken">The opaque token that asks for the next page, or <see langword="null"/> when this one is the last.</param>
public sealed record SearchPage<T>(IReadOnlyList<T> Items, int TotalCount, string? ContinuationToken);

/// <summary>A member of a compartment: who they are, and their membership.</summary>
/// <param name="User">The user.</param>
/// <param name="Membership">Their membership, with their roles in the compartment.</param>
public sealed record MemberRecord(UserRecord User, Membership Membership);

/// <summary>
/// Reads the compartments, the users and the members in order, each page after the last row of the previous one. The
/// stores of <see cref="ICompartmentStore"/> and <see cref="IUserStore"/> implement it: they keep the words of each
/// compartment and of each user (<see cref="RegistrySearchTerms"/>) up to date in the transaction that writes it.
/// </summary>
/// <remarks>
/// Each of the three readings takes the words of a search, the longest first, as <see cref="RegistrySearchTerms.Parse"/>
/// gives them. Without any, it lists every row, ordered by its key — the name of a compartment, the e-mail of a
/// person — then by its id. With some, it lists the rows having, for each, a word that begins with it: each row once,
/// under the first of its words that begins with the first one, ordered by that word then by id. A
/// <see cref="SearchMatch{T}"/> says the key or the word it is ordered by, and the reading resumes after it.
/// </remarks>
public interface IRegistrySearchStore
{
    /// <summary>How many compartments there are, terminated ones included.</summary>
    Task<int> CountCompartmentsAsync(CancellationToken cancellationToken = default);

    /// <summary>At most <paramref name="limit"/> compartments, after <paramref name="after"/> when given.</summary>
    Task<IReadOnlyList<SearchMatch<CompartmentRecord>>> ReadCompartmentsAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>The compartments with those names; one that does not exist is left out.</summary>
    Task<IReadOnlyList<CompartmentRecord>> LookupCompartmentsAsync(IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default);

    /// <summary>How many users there are, deactivated ones included.</summary>
    Task<int> CountUsersAsync(CancellationToken cancellationToken = default);

    /// <summary>At most <paramref name="limit"/> users, after <paramref name="after"/> when given.</summary>
    Task<IReadOnlyList<SearchMatch<UserRecord>>> ReadUsersAsync(IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>How many members the compartment has.</summary>
    Task<int> CountMembersAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>At most <paramref name="limit"/> members of the compartment, with their roles, after <paramref name="after"/> when given.</summary>
    Task<IReadOnlyList<SearchMatch<MemberRecord>>> ReadMembersAsync(Compartment compartment, IReadOnlyList<string> prefixes, SearchCursor? after, int limit, CancellationToken cancellationToken = default);
}

/// <summary>A row listed or found, with what it is ordered by.</summary>
/// <param name="Key">The key of the row in a list, the word found in a search.</param>
/// <param name="Id">The name of the compartment, or the subject of the person: it orders the rows of the same key.</param>
/// <param name="Item">The row.</param>
public sealed record SearchMatch<T>(string Key, string Id, T Item);

/// <summary>A position in the rows read, ordered by <see cref="Key"/> then by <see cref="Id"/>: a store reads those after it.</summary>
/// <param name="Key">The key, or the word, of the last row already returned.</param>
/// <param name="Id">Its id.</param>
public sealed record SearchCursor(string Key, string Id);

/// <summary>
/// The words a compartment or a user is found by, and the words of a search. A person is looked for by their last name,
/// which a display name rarely starts with, and an index serves the beginning of a value only: so each word is a value
/// of its own, which a store keeps beside the row and searches by its beginning.
/// </summary>
/// <remarks>
/// Both sides are folded the same way — lowercase, without accents —, so that <c>helene</c> finds Hélène. The rules are
/// those of the accounts of <c>Stellaegis.Identity</c>, <c>AccountSearchTerms</c>: a person is found by the same words in
/// both.
/// </remarks>
public static class RegistrySearchTerms
{
    /// <summary>
    /// The words of a user: their e-mail, its domain, the words before the <c>@</c>, and each part of their display name,
    /// whole and cut at its hyphens and apostrophes. Each once, in no order.
    /// </summary>
    public static IReadOnlyCollection<string> OfUser(string email, string displayName)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        var address = Fold(Guard.NotNull(email));
        terms.Add(address);
        var at = address.LastIndexOf('@');
        if (at >= 0)
            terms.Add(address[(at + 1)..]);
        AddWords(terms, at >= 0 ? address[..at] : address);
        AddParts(terms, Guard.NotNull(displayName));
        terms.Remove(string.Empty);
        return terms;
    }

    /// <summary>
    /// The words of a compartment: its name, whole and cut at its hyphens, and each part of its display name, whole and cut
    /// at its hyphens and apostrophes. Each once, in no order.
    /// </summary>
    public static IReadOnlyCollection<string> OfCompartment(Compartment compartment, string displayName)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal) { Guard.NotNull(compartment).Value };
        AddWords(terms, compartment.Value);
        AddParts(terms, Guard.NotNull(displayName));
        return terms;
    }

    /// <summary>
    /// The words of a search, each the beginning of a word a row must have, the longest first: the most selective, by
    /// which a store walks its index. Empty when <paramref name="text"/> holds no letter nor digit.
    /// </summary>
    public static IReadOnlyList<string> Parse(string text)
        => Parts(Guard.NotNull(text)).Distinct(StringComparer.Ordinal).OrderByDescending(part => part.Length).ThenBy(part => part, StringComparer.Ordinal).ToList();

    private static void AddParts(HashSet<string> terms, string text)
    {
        foreach (var part in Parts(text))
        {
            terms.Add(part);
            AddWords(terms, part);
        }
    }

    // Cut at the spaces, without the punctuation around: "Dupont," is dupont, "@acme.test" is acme.test.
    private static IEnumerable<string> Parts(string text)
        => Fold(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Trim).Where(part => part.Length > 0);

    private static string Trim(string part)
    {
        var start = 0;
        var end = part.Length;
        while (start < end && !IsWord(part[start]))
            start++;
        while (end > start && !IsWord(part[end - 1]))
            end--;
        return part[start..end];
    }

    private static void AddWords(HashSet<string> terms, string text)
    {
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && IsWord(text[i]))
                continue;
            if (i > start)
                terms.Add(text[start..i]);
            start = i + 1;
        }
    }

    // A mark belongs to its word in the scripts that write vowels so, and a surrogate is half of a character.
    private static bool IsWord(char c)
        => char.IsLetterOrDigit(c) || char.IsSurrogate(c)
           || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    // Lowercase, without the combining accents U+0300 to U+036F, recomposed. The scripts 0005 of the adapters fold the
    // rows already there the same way. Read rune by rune first: Normalize throws on half a surrogate pair.
    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var rune in string.Concat(text.EnumerateRunes()).Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (rune.Value is >= 0x0300 and <= 0x036F)
                continue;
            folded.Append(rune.Value == 0x2019 ? "'" : Rune.ToLowerInvariant(rune).ToString());   // the typographic apostrophe
        }
        return folded.ToString().Normalize(NormalizationForm.FormC);
    }
}

internal sealed class RegistrySearch(ICompartmentStore compartments, IRegistrySearchStore? store = null) : IRegistrySearch
{
    // The key of a cursor is an e-mail, a name or a word of one, and no column holding any is longer.
    private const int MaxKeyLength = 320;
    private const int MaxIdLength = 63;
    private const int HeaderLength = sizeof(int) + 1;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private IRegistrySearchStore Store => store ?? throw new InvalidOperationException(
        $"No {nameof(IRegistrySearchStore)} is registered: stores of the host's own implement it beside {nameof(ICompartmentStore)} and {nameof(IUserStore)}.");

    public Task<Result<SearchPage<CompartmentRecord>>> CompartmentsAsync(string? text, string? continuationToken, int take, CancellationToken cancellationToken = default)
        => ReadAsync(text, continuationToken, take, Store.CountCompartmentsAsync, Store.ReadCompartmentsAsync, cancellationToken);

    public Task<Result<SearchPage<UserRecord>>> UsersAsync(string? text, string? continuationToken, int take, CancellationToken cancellationToken = default)
        => ReadAsync(text, continuationToken, take, Store.CountUsersAsync, Store.ReadUsersAsync, cancellationToken);

    public async Task<Result<SearchPage<MemberRecord>>> MembersAsync(Compartment compartment, string? text, string? continuationToken, int take, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(compartment);
        if (await compartments.GetAsync(compartment, cancellationToken).ConfigureAwait(false) is null)
            return Result.Failure<SearchPage<MemberRecord>>(RegistryErrors.CompartmentNotFound(compartment));
        return await ReadAsync(text, continuationToken, take,
            ct => Store.CountMembersAsync(compartment, ct),
            (prefixes, after, limit, ct) => Store.ReadMembersAsync(compartment, prefixes, after, limit, ct),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<IReadOnlyList<CompartmentRecord>>> LookupCompartmentsAsync(IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
    {
        var names = Guard.NotNull(compartments).Distinct().ToList();
        if (names.Count > IRegistrySearch.MaxTake)
            return Result.Failure<IReadOnlyList<CompartmentRecord>>(RegistryErrors.InvalidPage);
        return Result.Success(names.Count == 0 ? [] : await Store.LookupCompartmentsAsync(names, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<Result<SearchPage<T>>> ReadAsync<T>(
        string? text, string? continuationToken, int take,
        Func<CancellationToken, Task<int>> count,
        Func<IReadOnlyList<string>, SearchCursor?, int, CancellationToken, Task<IReadOnlyList<SearchMatch<T>>>> read,
        CancellationToken cancellationToken)
    {
        if (take is < 1 or > IRegistrySearch.MaxTake)
            return Result.Failure<SearchPage<T>>(RegistryErrors.InvalidPage);
        if (text is not null && (text.Length > IRegistrySearch.MaxTextLength || text.Any(char.IsControl)))
            return Result.Failure<SearchPage<T>>(RegistryErrors.InvalidSearch);
        (int Total, SearchCursor Cursor)? after = null;
        if (!string.IsNullOrEmpty(continuationToken) && (after = Decode(continuationToken)) is null)
            return Result.Failure<SearchPage<T>>(RegistryErrors.InvalidContinuationToken);

        IReadOnlyList<string> words = string.IsNullOrWhiteSpace(text) ? [] : RegistrySearchTerms.Parse(text);
        if (words.Count > IRegistrySearch.MaxWords)
            return Result.Failure<SearchPage<T>>(RegistryErrors.InvalidSearch);

        // Counted for the first page, and carried by the token: a count reads every row.
        var total = after?.Total ?? await count(cancellationToken).ConfigureAwait(false);
        if (words.Count == 0 && !string.IsNullOrWhiteSpace(text))
            return Result.Success(new SearchPage<T>([], total, null));   // punctuation alone finds nothing, rather than everything

        // One more than the page tells whether another follows.
        var rows = await read(words, after?.Cursor, take + 1, cancellationToken).ConfigureAwait(false);
        return Result.Success(new SearchPage<T>(rows.Take(take).Select(row => row.Item).ToList(), total, rows.Count > take ? Encode(total, rows[take - 1].Key, rows[take - 1].Id) : null));
    }

    // The token only positions a list the caller may read whole: altered, it moves the page and reaches nothing more.
    private static string Encode(int total, string key, string id)
    {
        var bytes = new byte[HeaderLength + id.Length + Utf8.GetByteCount(key)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, total);
        bytes[sizeof(int)] = (byte)Encoding.ASCII.GetBytes(id, bytes.AsSpan(HeaderLength));
        Utf8.GetBytes(key, bytes.AsSpan(HeaderLength + id.Length));
        return Base64Url.EncodeToString(bytes);
    }

    private static (int Total, SearchCursor Cursor)? Decode(string token)
    {
        try
        {
            var bytes = Base64Url.DecodeFromChars(token);
            if (bytes.Length <= HeaderLength || bytes[sizeof(int)] is 0 or > MaxIdLength || bytes.Length <= HeaderLength + bytes[sizeof(int)])
                return null;
            var total = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            var id = Utf8.GetString(bytes.AsSpan(HeaderLength, bytes[sizeof(int)]));
            var key = Utf8.GetString(bytes.AsSpan(HeaderLength + bytes[sizeof(int)]));
            return total < 0 || key.Length > MaxKeyLength || key.Any(char.IsControl) || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
                ? null
                : (total, new SearchCursor(key, id));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return null;
        }
    }
}
