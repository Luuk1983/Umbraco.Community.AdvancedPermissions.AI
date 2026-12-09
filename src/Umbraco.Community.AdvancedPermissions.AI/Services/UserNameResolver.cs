using System.Text.RegularExpressions;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Default <see cref="IUserNameResolver"/>, over Umbraco's own user filter — the one behind the Users
/// section's user list.
/// </summary>
/// <remarks>
/// <see cref="IUserService.FilterAsync"/> runs as the asker and applies Umbraco's visibility rules (only
/// administrators see administrators, disabled users can be hidden), so the lookup finds exactly the users
/// the asker could find in the Users section. It matches names and usernames but not emails, so an email is
/// also looked up on its own — and kept only when the filter, run on that user's username, shows the asker
/// that user too, so the email lookup never gets round the visibility rules.
/// </remarks>
/// <param name="userService">Umbraco's user service.</param>
/// <param name="lookupGuard">Refuses the lookup without Users-section access: it is a lookup of others.</param>
/// <param name="backOfficeSecurityAccessor">Resolves the asker, whom the search runs as.</param>
internal sealed class UserNameResolver(
    IUserService userService,
    IPermissionLookupGuard lookupGuard,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor)
    : IUserNameResolver
{
    /// <summary>
    /// How many users are read. Enough to find every exact match behind a common first name, while a vague
    /// name is still answered with a short list.
    /// </summary>
    private const int SearchSize = 100;

    /// <inheritdoc />
    public async Task<UserLookup> ResolveAsync(string nameOrEmail)
    {
        // Checked before anything is read: finding out whether a user exists is already a lookup of others.
        if (!lookupGuard.CanInspectOthers())
        {
            return new UserLookup(null, null, PermissionLookupGuard.OtherSubjectRefusal);
        }

        if (backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key is not { } asker)
        {
            return new UserLookup(null, null, "Could not determine the current user.");
        }

        var wanted = nameOrEmail.Trim();
        var found = (await SearchAsync(asker, wanted)).ToList();

        if (wanted.Contains('@')
            && !found.Any(u => Same(u.Email, wanted))
            && userService.GetByEmail(wanted) is { } byEmail
            && (await SearchAsync(asker, byEmail.Username)).Any(u => u.Key == byEmail.Key))
        {
            found.RemoveAll(u => u.Key == byEmail.Key);
            found.Insert(0, byEmail);
        }

        var exact = found.Where(u => Same(u.Name, wanted) || Same(u.Username, wanted) || Same(u.Email, wanted)).ToList();
        if (exact.Count == 1)
        {
            return new UserLookup(exact[0].Key, null, null);
        }

        if (exact.Count > 1)
        {
            return Choose(
                $"Several users are called '{wanted}'. Ask the editor which person they mean, then call again with their userKey.",
                exact);
        }

        // Editors name colleagues by first name ("Rita" for "Rita Jansen"). One user whose name holds the text
        // as a whole word is that user; "Margarita" does not count as "Rita". Two or more are never guessed.
        var byWord = found.Where(u => HasWord(u.Name, wanted)).ToList();
        if (byWord.Count == 1)
        {
            return new UserLookup(byWord[0].Key, null, null);
        }

        if (byWord.Count > 1)
        {
            return Choose(
                $"Several users have '{wanted}' in their name. Ask the editor which person they mean, then call again with their userKey.",
                byWord);
        }

        if (found.Count > 0)
        {
            return Choose(
                $"There is no user called '{wanted}'. These have a similar name: ask the editor which person they mean, then call again with their userKey.",
                found);
        }

        return new UserLookup(null, null, $"There is no user called '{wanted}'.");
    }

    /// <summary>Runs Umbraco's user filter as the asker, matching names and usernames that contain the text.</summary>
    /// <param name="asker">The user asking, whose visibility rules apply.</param>
    /// <param name="text">The text to match.</param>
    /// <returns>The users found; none when the filter fails.</returns>
    private async Task<IEnumerable<IUser>> SearchAsync(Guid asker, string text)
    {
        var attempt = await userService.FilterAsync(asker, new UserFilter { NameFilters = new HashSet<string> { text } }, 0, SearchSize);
        return attempt.Success ? attempt.Result.Items : [];
    }

    /// <summary>Whether a user's field equals the text, ignoring case and surrounding spaces.</summary>
    /// <param name="value">The field's value.</param>
    /// <param name="wanted">The trimmed text the editor used.</param>
    /// <returns><see langword="true"/> when they match.</returns>
    private static bool Same(string? value, string wanted) =>
        string.Equals(value?.Trim(), wanted, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a user's name holds the text as whole words, ignoring case: "Rita" is in "Rita Jansen" and in
    /// "Anna-Rita de Vries", but not in "Margarita Smit".
    /// </summary>
    /// <param name="name">The user's name.</param>
    /// <param name="wanted">The trimmed text the editor used.</param>
    /// <returns><see langword="true"/> when the name holds the text as whole words.</returns>
    private static bool HasWord(string? name, string wanted) =>
        !string.IsNullOrWhiteSpace(name)
        && Regex.IsMatch(
            name,
            $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(wanted)}(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));

    /// <summary>Builds the candidates answer, with each user's username and email to tell them apart.</summary>
    /// <param name="message">What happened and what to do next.</param>
    /// <param name="matches">The matching users.</param>
    /// <returns>The lookup carrying the candidates.</returns>
    private static UserLookup Choose(string message, IReadOnlyList<IUser> matches) =>
        new(
            null,
            new UserCandidates(
                message,
                matches
                    .Take(UserCandidates.MaxCandidates)
                    .Select(u => new UserCandidate(u.Name ?? string.Empty, u.Username, u.Email, u.Key))
                    .ToList()),
            null);
}
