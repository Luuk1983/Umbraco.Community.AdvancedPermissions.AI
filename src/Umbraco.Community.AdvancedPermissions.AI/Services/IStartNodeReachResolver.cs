using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Works out whether start nodes block a subject, using the base package's own start-node service, and
/// phrases the answer the way the base package's viewers do. The resolvers the tools call answer from
/// permission entries alone; Umbraco checks start nodes first, so without this an "Allowed" answer can be
/// about a node the user cannot even reach.
/// </summary>
/// <remarks>
/// Every method returns <see langword="null"/> when the subject is <b>not</b> blocked — and also when it
/// cannot tell (an unknown user or group, or a node whose path cannot be read), so an answer is never
/// changed on the strength of a restriction that was not verified. The All Users group has no start nodes
/// of its own and is never blocked.
/// <para>
/// The node is passed in as its materialised path, read once per tool call with <see cref="GetNodePath"/>:
/// a roster checks every user group against the same node, and reading the path again for each group cost
/// one query per group. A caller that already holds a node's path (a search result does) passes that.
/// </para>
/// </remarks>
internal interface IStartNodeReachResolver
{
    /// <summary>
    /// Reads a node's materialised path, the form every start-node check takes, in one lookup. A Library
    /// key may be an item or a folder, so both object types are read in the same query.
    /// </summary>
    /// <param name="nodeKey">
    /// The node; the virtual-root sentinel is the tree root, and the tree's recycle bin key
    /// (<c>Constants.System.RecycleBinContentKey</c> / <c>RecycleBinElementKey</c>) is its recycle bin.
    /// Neither is a node, so neither needs a lookup.
    /// </param>
    /// <param name="domain">Which tree the node is in.</param>
    /// <returns>
    /// The path (<c>-1</c> for the virtual root, Umbraco's <c>-1,-20</c> / <c>-1,-22</c> for the content /
    /// Library recycle bin), or <see langword="null"/> when the node cannot be found.
    /// <see langword="null"/> means "cannot tell", which the checks below never report as blocked.
    /// </returns>
    string? GetNodePath(Guid nodeKey, PermissionDomain domain);

    /// <summary>Whether a user's combined start nodes block them from a node.</summary>
    /// <param name="userKey">The user.</param>
    /// <param name="nodePath">The node's path from <see cref="GetNodePath"/>; <see langword="null"/> is never blocked.</param>
    /// <param name="domain">Which tree the node is in, and so which start nodes apply.</param>
    /// <returns>Why the user is blocked, or <see langword="null"/>.</returns>
    Task<StartNodeReach?> ForUserAsync(Guid userKey, string? nodePath, PermissionDomain domain);

    /// <summary>Whether one user group's own start node blocks it from a node.</summary>
    /// <param name="userGroupAlias">The user group alias.</param>
    /// <param name="nodePath">The node's path from <see cref="GetNodePath"/>; <see langword="null"/> is never blocked.</param>
    /// <param name="domain">Which tree the node is in, and so which start nodes apply.</param>
    /// <returns>Why the group is blocked, or <see langword="null"/>.</returns>
    Task<StartNodeReach?> ForUserGroupAsync(string userGroupAlias, string? nodePath, PermissionDomain domain);

    /// <summary>
    /// Whether a subject can create anything in the Library at all. Library creation is section-wide, so
    /// the only start-node block is having no element start node whatsoever — a subject with one can
    /// create inside it.
    /// </summary>
    /// <param name="userKey">The user, when the subject is a user.</param>
    /// <param name="userGroupAlias">The user group alias, when the subject is a user group.</param>
    /// <returns>Why the subject is blocked, or <see langword="null"/>.</returns>
    Task<StartNodeReach?> ForLibraryCreateAsync(Guid? userKey, string? userGroupAlias);

    /// <summary>
    /// Whether a subject has Document Blueprint access, which creating a Document Blueprint from a document
    /// needs as well as the Create Document Blueprint permission (Umbraco 19, base issue #69). Read exactly
    /// as the base Access Viewer reads it: the subject's Document Blueprint start-node state.
    /// </summary>
    /// <param name="userKey">The user, when the subject is a user (their combined start nodes count).</param>
    /// <param name="userGroupAlias">The user group alias, when the subject is a user group (its own start node counts).</param>
    /// <returns>
    /// <see langword="true"/> with root access or a Document Blueprint start node, <see langword="false"/>
    /// with none, and <see langword="null"/> when it cannot tell or it does not apply (an unknown subject, or
    /// the All Users group, which has no start nodes of its own).
    /// </returns>
    Task<bool?> HasDocumentBlueprintAccessAsync(Guid? userKey, string? userGroupAlias);
}
