namespace Umbraco.Community.AdvancedPermissions.AI.Models;

/// <summary>
/// One thing an editor does in a recycle bin, with the permissions it needs — the mapping the base
/// package's <c>concepts.md</c> states: emptying the recycle bin or deleting from it permanently needs the
/// Delete permission; restoring an item needs the Move permission, plus Read to look up where it came from.
/// </summary>
/// <param name="Action">What the editor does, e.g. "Empty the recycle bin" or "Restore".</param>
/// <param name="Permissions">The friendly permissions it needs, all of them, e.g. "Move" and "Read".</param>
/// <param name="Result">
/// For a single subject: "Allowed" when every needed permission is allowed, "Denied" otherwise, or
/// "Blocked (start nodes)" when the subject's start nodes keep it out of the recycle bin.
/// <see langword="null"/> in a roster, where each permission has its own list of user groups instead.
/// </param>
/// <param name="IfInsideStartNodes">
/// Set only when the result is "Blocked (start nodes)": what the permissions alone would give.
/// </param>
public sealed record RecycleBinAction(
    string Action,
    IReadOnlyList<string> Permissions,
    string? Result = null,
    string? IfInsideStartNodes = null);

/// <summary>
/// What one subject (the asker, a user or a user group) can do in a recycle bin, and why. The recycle bin
/// is not in the tree, so there is no node to set an entry on: its actions are checked against the Default
/// permissions row, after the start nodes.
/// </summary>
/// <param name="Place">The recycle bin, by its editor-facing name: "Recycle bin" or "Library recycle bin".</param>
/// <param name="Actions">Each recycle bin action with the permissions it needs and the subject's result.</param>
/// <param name="Permissions">
/// The verdict for each permission the actions need, on the Default permissions row, with its reasons.
/// </param>
/// <param name="Rule">How the recycle bin is checked, in the base package's own words.</param>
/// <param name="StartNodes">
/// Why start nodes keep the subject out of the recycle bin, when they do — in which case every action is
/// "Blocked (start nodes)" and no permission entry can change it. <see langword="null"/> otherwise.
/// </param>
public sealed record RecycleBinExplanation(
    string Place,
    IReadOnlyList<RecycleBinAction> Actions,
    IReadOnlyList<AccessVerdict> Permissions,
    string Rule,
    StartNodeReach? StartNodes = null);

/// <summary>
/// Which user groups can do what in a recycle bin: each action with the permissions it needs, and per
/// permission which user groups are allowed and denied on the Default permissions row.
/// </summary>
/// <remarks>
/// The action lines carry no user groups on purpose: a user's permissions combine across all their groups,
/// so a user can restore with the Move permission from one group and Read from another. A per-group verdict
/// for a two-permission action would be wrong for exactly those users.
/// </remarks>
/// <param name="Place">The recycle bin, by its editor-facing name: "Recycle bin" or "Library recycle bin".</param>
/// <param name="Actions">Each recycle bin action with the permissions it needs.</param>
/// <param name="Permissions">
/// One roster per needed permission. A user group whose own start nodes do not include the root is listed in
/// <see cref="AccessRoster.BlockedUserGroups"/> (or <see cref="AccessRoster.NoStartNodeUserGroups"/>): on its
/// own it gives no access to the recycle bin.
/// </param>
/// <param name="Rule">How the recycle bin is checked, in the base package's own words.</param>
public sealed record RecycleBinRoster(
    string Place,
    IReadOnlyList<RecycleBinAction> Actions,
    IReadOnlyList<AccessRoster> Permissions,
    string Rule);
