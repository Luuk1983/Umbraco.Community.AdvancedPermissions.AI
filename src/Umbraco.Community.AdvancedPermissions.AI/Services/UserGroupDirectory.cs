using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// One tool call's snapshot of the site's user groups: read once at the start of the call, and answering
/// every user group question that call has — which groups there are, what each is called, and which group
/// the model meant.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why per call.</b> Umbraco AI creates its tools once, so anything a tool or its presenter keeps between
/// calls outlives every change to the user groups: a group renamed after the first question kept its old
/// name, and a group added since showed its raw alias, until the site restarted (issue #20). A snapshot
/// that lives exactly one call is always current, and within the call every lookup agrees — the roster
/// and the names in it come from the same read. It also replaces up to three separate pagings per call
/// (name resolution, the alias list, the display names) with one.
/// </para>
/// <para>
/// <b>Resolving what the model calls a group.</b> Every answer shows the model user groups by display name
/// ("Writers"), never by alias ("writer"), so it naturally passes the name back. The base package treats an
/// unknown alias as a group with no entries, so that call silently resolves as "nothing allows it" — a
/// confidently wrong answer, found in the live copilot check. <see cref="Resolve"/> maps the name back to
/// the alias, by these rules, in this order:
/// </para>
/// <list type="number">
/// <item><description>The All Users group's alias or display name always means All Users.</description></item>
/// <item><description>A real group's alias means that group. Aliases are unique, so this settles any
/// ambiguous display name — which is what the ambiguity refusal tells the model to do.</description></item>
/// <item><description>A display name shared by more than one group is refused, listing the candidates with
/// their aliases. Picking the first match would answer about the wrong group without a word.</description></item>
/// <item><description>"everyone" is a convenience shorthand for All Users, used only when no real group
/// is called that, so it never hides a group that exists.</description></item>
/// <item><description>Anything else is refused with the list of real user groups.</description></item>
/// </list>
/// <para>Matching ignores case and surrounding whitespace.</para>
/// </remarks>
/// <param name="groups">The site's user groups, in the order the user group service returns them.</param>
internal sealed class UserGroupDirectory(IReadOnlyList<IUserGroup> groups)
{
    /// <summary>The page size used when enumerating user groups, mirroring the roles metadata endpoint.</summary>
    private const int PageSize = 100;

    /// <summary>The shorthand for All Users, honoured only when no real group answers to it.</summary>
    private const string EveryoneShorthand = "everyone";

    /// <summary>The All Users group's own names: its alias and display name.</summary>
    private static readonly string[] EveryoneNames =
        [AdvancedPermissionsConstants.EveryoneRoleAlias, AdvancedPermissionsConstants.EveryoneRoleDisplayName];

    /// <summary>
    /// Alias to display name, built once. Ordinal, like the aliases the base package stores; should the
    /// service ever return an alias twice, the last group wins, as the presenter's own map always did.
    /// </summary>
    private readonly Dictionary<string, string> _names = groups
        .GroupBy(g => g.Alias, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Last().Name ?? g.Key, StringComparer.Ordinal);

    /// <summary>
    /// Reads every user group, paging through the user group service once, and returns the snapshot for
    /// one tool call.
    /// </summary>
    /// <param name="userGroupService">The Umbraco user group service.</param>
    /// <param name="cancellationToken">Token to support cancellation; checked between pages.</param>
    /// <returns>The directory of the site's user groups as they are now.</returns>
    public static async Task<UserGroupDirectory> LoadAsync(
        IUserGroupService userGroupService,
        CancellationToken cancellationToken = default)
    {
        var all = new List<IUserGroup>();
        var skip = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = await userGroupService.GetAllAsync(skip, PageSize);
            all.AddRange(page.Items);

            skip += PageSize;
            if (skip >= page.Total)
            {
                return new UserGroupDirectory(all);
            }
        }
    }

    /// <summary>The site's user groups, in the order the user group service returned them.</summary>
    public IReadOnlyList<IUserGroup> Groups { get; } = groups;

    /// <summary>
    /// Every alias a permission entry can carry: the All Users group's <c>$everyone</c> first, as the base
    /// package's roles endpoint lists it, then each user group's alias in service order. This is the list
    /// the rosters and the whole-configuration audit walk.
    /// </summary>
    public IReadOnlyList<string> AliasesWithEveryone { get; } =
        [AdvancedPermissionsConstants.EveryoneRoleAlias, .. groups.Select(g => g.Alias)];

    /// <summary>
    /// Names a user group alias as the editor sees it: the "All Users" label for <c>$everyone</c>, a known
    /// group's name (or its alias when it has none), and the alias itself as a last resort for an alias
    /// this snapshot does not know — such as an entry left behind by a deleted group.
    /// </summary>
    /// <param name="alias">The user group alias.</param>
    /// <returns>The display name.</returns>
    public string DisplayName(string alias) =>
        alias == AdvancedPermissionsConstants.EveryoneRoleAlias
            ? AdvancedPermissionsConstants.EveryoneRoleDisplayName
            : _names.TryGetValue(alias, out var name) ? name : alias;

    /// <summary>Resolves a user group alias or display name to the real alias, by the rules in the remarks.</summary>
    /// <param name="aliasOrName">What the model passed.</param>
    /// <returns>The match: the alias, or an error listing the real user groups or the ambiguous candidates.</returns>
    public UserGroupMatch Resolve(string aliasOrName)
    {
        var wanted = aliasOrName.Trim();
        if (EveryoneNames.Any(n => Matches(n, wanted)))
        {
            return new UserGroupMatch(AdvancedPermissionsConstants.EveryoneRoleAlias, null);
        }

        if (Groups.FirstOrDefault(g => Matches(g.Alias, wanted)) is { } byAlias)
        {
            return new UserGroupMatch(byAlias.Alias, null);
        }

        var byName = Groups.Where(g => Matches(g.Name, wanted)).ToList();
        if (byName.Count == 1)
        {
            return new UserGroupMatch(byName[0].Alias, null);
        }

        if (byName.Count > 1)
        {
            var candidates = string.Join(", ", byName.Select(g => $"{g.Name} (alias '{g.Alias}')"));
            return new UserGroupMatch(
                null,
                $"More than one user group is called '{wanted}': {candidates}. Ask which one is meant, or pass its alias.");
        }

        if (Matches(EveryoneShorthand, wanted))
        {
            return new UserGroupMatch(AdvancedPermissionsConstants.EveryoneRoleAlias, null);
        }

        var names = Groups.Select(g => g.Name ?? g.Alias).Prepend(AdvancedPermissionsConstants.EveryoneRoleDisplayName);
        return new UserGroupMatch(
            null,
            $"There is no user group called '{wanted}'. The user groups are: {string.Join(", ", names)}.");
    }

    /// <summary>Whether a group's alias or name matches what was asked for, ignoring case.</summary>
    /// <param name="candidate">The alias or name; <see langword="null"/> never matches.</param>
    /// <param name="wanted">What was asked for, already trimmed.</param>
    /// <returns><see langword="true"/> on a match.</returns>
    private static bool Matches(string? candidate, string wanted) =>
        string.Equals(candidate, wanted, StringComparison.OrdinalIgnoreCase);
}
