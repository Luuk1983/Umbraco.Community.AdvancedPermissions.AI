using Umbraco.Cms.Core;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Abstractions.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// The recycle bin answers both explain tools give. The recycle bin is not a node, so the base package
/// checks its actions against the Default permissions row, after the start nodes. Which permission each
/// action needs, and every sentence here, is taken from the base package's <c>help-docs/en/concepts.md</c>
/// ("The Default permissions row", base 76aba98) and its enforcement (base PR #76, the
/// <c>AuthorizeBinAccessAsync</c> checks): emptying the recycle bin or deleting from it permanently needs
/// Delete; restoring an item needs Move, plus Read to look up where it came from.
/// </summary>
internal static class RecycleBinAnswers
{
    /// <summary>
    /// The only path a place is resolved along: the virtual root, which holds the Default permissions row.
    /// The same path the base package's root and recycle bin checks resolve with.
    /// </summary>
    public static readonly IReadOnlyList<Guid> RootPath = [AdvancedPermissionsConstants.VirtualRootNodeKey];

    /// <summary>The refusal for Insert Options in the recycle bin, where nothing is ever created.</summary>
    public const string TypeCreateNotApplicable =
        "Nothing is created in the recycle bin, so aspect=type-create does not apply there. Ask about the recycle " +
        "bin with aspect=node, or about creating at the top of the tree with place=root.";

    /// <summary>The recycle bin actions, by the base package's words, with the permissions each one needs.</summary>
    private static readonly (string Action, string[] ContentVerbs, string[] LibraryVerbs)[] Actions =
    [
        ("Empty the recycle bin", [AdvancedPermissionsConstants.VerbDelete], [AdvancedPermissionsConstants.VerbElementDelete]),
        ("Delete permanently", [AdvancedPermissionsConstants.VerbDelete], [AdvancedPermissionsConstants.VerbElementDelete]),
        ("Restore",
            [AdvancedPermissionsConstants.VerbMove, AdvancedPermissionsConstants.VerbRead],
            [AdvancedPermissionsConstants.VerbElementMove, AdvancedPermissionsConstants.VerbElementRead]),
    ];

    /// <summary>The key Umbraco gives a tree's recycle bin, which the start-node path is read for.</summary>
    /// <param name="domain">The tree.</param>
    /// <returns>The recycle bin's key.</returns>
    public static Guid Key(PermissionDomain domain) =>
        domain == PermissionDomain.Library ? Constants.System.RecycleBinElementKey : Constants.System.RecycleBinContentKey;

    /// <summary>The permissions the recycle bin actions need, in a fixed order: Delete, Move, Read.</summary>
    /// <param name="domain">The tree, whose own permissions apply.</param>
    /// <returns>The permissions to resolve on the Default permissions row.</returns>
    public static IReadOnlyList<string> Verbs(PermissionDomain domain) =>
        domain == PermissionDomain.Library
            ? [AdvancedPermissionsConstants.VerbElementDelete, AdvancedPermissionsConstants.VerbElementMove, AdvancedPermissionsConstants.VerbElementRead]
            : [AdvancedPermissionsConstants.VerbDelete, AdvancedPermissionsConstants.VerbMove, AdvancedPermissionsConstants.VerbRead];

    /// <summary>The recycle bin's editor-facing name.</summary>
    /// <param name="domain">The tree.</param>
    /// <returns>"Recycle bin" or "Library recycle bin".</returns>
    public static string Place(PermissionDomain domain) =>
        domain == PermissionDomain.Library ? "Library recycle bin" : "Recycle bin";

    /// <summary>
    /// How the recycle bin is checked, in the base package's words (<c>concepts.md</c>, "The Default
    /// permissions row"). The last sentence says what "start nodes are still checked first" means for the
    /// bin: Umbraco's <c>HasPathAccess</c>, which the base's check calls, lets only users with root access in.
    /// </summary>
    /// <param name="domain">The tree.</param>
    /// <returns>The rule.</returns>
    public static string Rule(PermissionDomain domain) =>
        domain == PermissionDomain.Library
            ? "The Library recycle bin is not in the Library tree, so there is no node to set an entry on: its " +
              "actions are checked against the Library's Default permissions row. Emptying the recycle bin or " +
              "deleting from it permanently needs the Delete permission; restoring an item needs the Move " +
              "permission, plus Read to look up where it came from. Start nodes are still checked first: only " +
              "users whose combined Library start nodes include the root (the whole Library) can reach the Library " +
              "recycle bin, and no permission entry can change that."
            : "The recycle bin is not in the content tree, so there is no node to set an entry on: its actions " +
              "are checked against the Default permissions row. Emptying the recycle bin or deleting from it " +
              "permanently needs the Delete permission; restoring an item needs the Move permission, plus Read " +
              "to look up where it came from. Start nodes are still checked first: only users whose combined " +
              "start nodes include the root of the content tree can reach the recycle bin, and no permission " +
              "entry can change that.";

    /// <summary>
    /// Builds a single subject's recycle bin answer from its permissions on the Default permissions row. An
    /// action is allowed only when every permission it needs is. When start nodes keep the subject out of
    /// the bin, every action and permission is "Blocked (start nodes)", with the permission-only result
    /// kept, and nothing carries a fix.
    /// </summary>
    /// <param name="domain">The tree.</param>
    /// <param name="resolved">The subject's resolved permissions, keyed by verb.</param>
    /// <param name="reach">Why start nodes keep the subject out of the bin, or <see langword="null"/>.</param>
    /// <param name="presenter">This call's presenter, bound to the tree.</param>
    /// <param name="format">How much reasoning to keep per permission.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The answer.</returns>
    public static async Task<RecycleBinExplanation> ExplainAsync(
        PermissionDomain domain,
        IReadOnlyDictionary<string, EffectivePermission> resolved,
        StartNodeReach? reach,
        IPermissionPresenter presenter,
        ExplainResponseFormat format,
        CancellationToken cancellationToken)
    {
        var verdicts = new List<AccessVerdict>();
        foreach (var verb in Verbs(domain))
        {
            if (!resolved.TryGetValue(verb, out var permission))
            {
                continue;
            }

            var verdict = await presenter.ToVerdictAsync(permission, cancellationToken);
            if (format == ExplainResponseFormat.Concise && verdict.Reasons.Count > 1)
            {
                verdict = verdict with { Reasons = [verdict.Reasons[0]] };
            }

            verdicts.Add(reach is null
                ? verdict
                : verdict with { Result = StartNodeReach.BlockedResult, IfInsideStartNodes = verdict.Result, Remediations = null });
        }

        var actions = Actions
            .Select(a =>
            {
                var verbs = domain == PermissionDomain.Library ? a.LibraryVerbs : a.ContentVerbs;

                // A permission the resolver did not answer for is not counted as allowed.
                var result = verbs.All(v => resolved.TryGetValue(v, out var p) && p.IsAllowed) ? "Allowed" : "Denied";
                return new RecycleBinAction(
                    a.Action,
                    verbs.Select(presenter.GetVerbDisplayName).ToList(),
                    reach is null ? result : StartNodeReach.BlockedResult,
                    reach is null ? null : result);
            })
            .ToList();

        return new RecycleBinExplanation(Place(domain), actions, verdicts, Rule(domain), reach);
    }

    /// <summary>
    /// Wraps the per-permission rosters on the Default permissions row into a recycle bin roster. The action
    /// lines name only the permissions: a user's permissions combine across their groups, so no per-group
    /// verdict for a two-permission action would hold for every member.
    /// </summary>
    /// <param name="domain">The tree.</param>
    /// <param name="report">The rosters for the bin's permissions, checked against the bin's start-node path.</param>
    /// <param name="presenter">This call's presenter, bound to the tree.</param>
    /// <returns>The roster.</returns>
    public static RecycleBinRoster ToRoster(PermissionDomain domain, AccessRosterReport report, IPermissionPresenter presenter)
    {
        // Delete, Move, Read — the same order as a single subject's answer, whatever order they resolved in.
        var order = Verbs(domain).Select(presenter.GetVerbDisplayName).ToList();

        return new RecycleBinRoster(
            Place(domain),
            Actions
                .Select(a => new RecycleBinAction(
                    a.Action,
                    (domain == PermissionDomain.Library ? a.LibraryVerbs : a.ContentVerbs).Select(presenter.GetVerbDisplayName).ToList()))
                .ToList(),
            report.Permissions.OrderBy(r => order.IndexOf(r.Permission)).ToList(),
            Rule(domain));
    }
}
