namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// What the content explain tool says about Document Blueprint access on the Create Document Blueprint
/// permission. Since Umbraco 19, creating a Document Blueprint from a document needs that permission AND
/// Document Blueprint access (a Document Blueprint start node), which no permission entry controls.
/// </summary>
/// <remarks>
/// The verdict notes are the base package's own reasoning-dialog text (<c>en.ts</c>, base 19.0.0:
/// <c>startNodes_blueprintAccess</c>, <c>startNodes_blueprintNoAccess</c>,
/// <c>startNodes_blueprintNoAccessAllowed</c>), with the viewer's subject name replaced by "this user" or
/// "this user group", since the copilot names the subject itself. Which note applies follows the base's
/// <c>blueprint-access.ts</c>: none when the access is unknown or does not apply, a warning only when the
/// permission is allowed but the access is missing. The roster note has no base counterpart (the viewer has
/// no roster); it states only what the base docs say.
/// </remarks>
internal static class DocumentBlueprintAnswers
{
    /// <summary>
    /// The note on a roster's Create Document Blueprint line, for the user groups with no Document Blueprint
    /// start node of their own.
    /// </summary>
    public const string RosterNote =
        "These user groups have no Document Blueprint start node of their own. Creating a Document Blueprint also " +
        "needs Document Blueprint access, so where Create Document Blueprint is allowed, their members only see the " +
        "action if another of their groups, or their own account, gives that access.";

    /// <summary>Picks the note for a Create Document Blueprint verdict.</summary>
    /// <param name="hasAccess">The subject's Document Blueprint access; <see langword="null"/> when it cannot tell.</param>
    /// <param name="isAllowed">Whether the entries allow Create Document Blueprint at the node.</param>
    /// <param name="isUserGroup">
    /// Whether the subject is a single user group, which the access is judged on by its own start node; a
    /// missing access then carries the caveat that a user combines all their groups.
    /// </param>
    /// <returns>The note, or <see langword="null"/> when nothing can be said.</returns>
    public static string? ForVerdict(bool? hasAccess, bool isAllowed, bool isUserGroup)
    {
        if (hasAccess is not { } access)
        {
            return null;
        }

        var subject = isUserGroup ? "this user group" : "this user";
        var capitalised = isUserGroup ? "This user group" : "This user";
        if (access)
        {
            return $"Creating a Document Blueprint also needs Document Blueprint access. {capitalised} has it through a Document Blueprint start node.";
        }

        var note = isAllowed
            ? $"Allowed here, but {subject} has no Document Blueprint access, so the action won't appear in the backoffice. "
                + "Creating a Document Blueprint also needs a Document Blueprint start node, set on a user group or on the user."
            : $"{capitalised} also has no Document Blueprint access. Creating a Document Blueprint needs this permission and a Document Blueprint start node.";
        return isUserGroup ? $"{note} {StartNodeReachResolver.GroupNote}" : note;
    }
}
