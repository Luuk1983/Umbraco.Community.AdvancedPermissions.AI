using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Services.StartNodes;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Default <see cref="IStartNodeReachResolver"/>, over the base package's <see cref="IStartNodeAccessService"/>
/// — the same classification its Access Viewers use. Every editor-facing string is copied from the base
/// package's <c>localization/en.ts</c> (the <c>startNodes_*</c> keys) so the copilot uses the words the
/// editor sees in the grid.
/// </summary>
/// <param name="startNodes">The base package's start-node service.</param>
/// <param name="entityService">The Umbraco entity service, used to read a node's materialised path once per call.</param>
internal sealed class StartNodeReachResolver(IStartNodeAccessService startNodes, IEntityService entityService)
    : IStartNodeReachResolver
{
    /// <summary>The materialised path of a tree's root.</summary>
    private const string RootPath = "-1";

    /// <summary>
    /// The content recycle bin's path, from Umbraco's own prefix (<c>-1,-20,</c>). The bin is not a node, so
    /// it has no entity to look up; classifying this path is what keeps a user whose start nodes do not
    /// include the root out of it, exactly as Umbraco's <c>HasPathAccess</c> does.
    /// </summary>
    private static readonly string ContentRecycleBinPath = Constants.System.RecycleBinContentPathPrefix.TrimEnd(',');

    /// <summary>The Library recycle bin's path, from Umbraco's own prefix (<c>-1,-22,</c>).</summary>
    private static readonly string LibraryRecycleBinPath = Constants.System.RecycleBinElementPathPrefix.TrimEnd(',');

    /// <summary>The viewer's label for an ancestor of a start node (<c>startNodes_badgePathOnly</c>).</summary>
    private const string PathOnlyLabel = StartNodeReach.PathOnlyAccess;

    /// <summary>What <see cref="PathOnlyLabel"/> means (<c>startNodes_badgePathOnlyTitle</c>).</summary>
    private const string PathOnlyExplanation =
        "Above a start node. Umbraco shows it in the tree only so users can browse down to their start node; it can't be opened.";

    /// <summary>The viewer's label for a node outside every start node (<c>startNodes_badgeNotVisible</c>).</summary>
    private const string NotVisibleLabel = StartNodeReach.NotVisibleAccess;

    /// <summary>What <see cref="NotVisibleLabel"/> means (<c>startNodes_badgeNotVisibleTitle</c>).</summary>
    private const string NotVisibleExplanation = "Outside every start node, so Umbraco hides it from the tree.";

    /// <summary>A user without any content start node (<c>startNodes_introNoAccessUser</c>).</summary>
    private const string NoAccessUser = "This user has no start nodes, so they can't reach any content. Every node is blocked.";

    /// <summary>A user group without a content start node (<c>startNodes_introNoAccessRole</c>).</summary>
    private const string NoAccessGroup = "This user group has no start node, so on its own it gives no content access. Every node is blocked.";

    /// <summary>A user without any element start node (<c>startNodes_library_introNoAccessUser</c>).</summary>
    private const string LibraryNoAccessUser =
        "This user has no element start nodes, so they can't reach the Library at all. Everything is blocked.";

    /// <summary>A user group without an element start node (<c>startNodes_library_introNoAccessRole</c>).</summary>
    private const string LibraryNoAccessGroup =
        "This user group has no element start node, so on its own it gives no Library access. Everything is blocked.";

    /// <summary>
    /// The caveat for a single user group (<c>startNodes_roleModeNote</c>), with the viewer's "Pick a user"
    /// rephrased for a conversation, where there is no picker.
    /// </summary>
    internal const string GroupNote =
        "Users get the combined start nodes of all their groups, so ask about a specific user to see the real result.";

    /// <summary>Where content start nodes are changed, and that a permission entry cannot help.</summary>
    private const string ContentFix =
        "Start nodes are set in the Users section, on the user group or on the user account. No permission entry can change this.";

    /// <summary>Where element start nodes are changed, and that a permission entry cannot help.</summary>
    private const string LibraryFix =
        "Element start nodes are set in the Users section, on the user group or on the user account. No permission entry can change this.";

    /// <summary>A start node set on the user account (<c>startNodes_sourceUser</c>).</summary>
    private const string SetOnUser = "set on the user";

    /// <summary>The object types a content node is looked up as.</summary>
    private static readonly UmbracoObjectTypes[] ContentObjectTypes = [UmbracoObjectTypes.Document];

    /// <summary>
    /// The object types a Library node is looked up as: a key may be an item or a folder, and the
    /// multi-type <c>GetAllPaths</c> overload reads both in one query.
    /// </summary>
    private static readonly UmbracoObjectTypes[] LibraryObjectTypes =
        [UmbracoObjectTypes.Element, UmbracoObjectTypes.ElementContainer];

    /// <inheritdoc />
    public string? GetNodePath(Guid nodeKey, PermissionDomain domain)
    {
        if (nodeKey == AdvancedPermissionsConstants.VirtualRootNodeKey)
        {
            return RootPath;
        }

        // Each tree's own recycle bin, which is a place rather than a node.
        if (domain == PermissionDomain.Library
                ? nodeKey == Constants.System.RecycleBinElementKey
                : nodeKey == Constants.System.RecycleBinContentKey)
        {
            return domain == PermissionDomain.Library ? LibraryRecycleBinPath : ContentRecycleBinPath;
        }

        var objectTypes = domain == PermissionDomain.Library ? LibraryObjectTypes : ContentObjectTypes;

        // An empty path counts as not found: "cannot tell", never "blocked".
        return entityService.GetAllPaths(objectTypes, nodeKey).FirstOrDefault()?.Path is { Length: > 0 } path
            ? path
            : null;
    }

    /// <inheritdoc />
    public async Task<StartNodeReach?> ForUserAsync(Guid userKey, string? nodePath, PermissionDomain domain)
    {
        if (nodePath is null)
        {
            return null;
        }

        var tree = ToTree(domain);
        var access = Classify(await startNodes.GetScopeForUserAsync(userKey, tree), nodePath);
        return access is { } blocked
            ? Build(blocked.Access, blocked.State, await startNodes.GetForUserAsync(userKey, tree), domain, isGroup: false)
            : null;
    }

    /// <inheritdoc />
    public async Task<StartNodeReach?> ForUserGroupAsync(string userGroupAlias, string? nodePath, PermissionDomain domain)
    {
        if (nodePath is null || IsEveryone(userGroupAlias))
        {
            return null;
        }

        var tree = ToTree(domain);
        var access = Classify(await startNodes.GetScopeForUserGroupAsync(userGroupAlias, tree), nodePath);
        return access is { } blocked
            ? Build(blocked.Access, blocked.State, await startNodes.GetForUserGroupAsync(userGroupAlias, tree), domain, isGroup: true)
            : null;
    }

    /// <inheritdoc />
    public async Task<StartNodeReach?> ForLibraryCreateAsync(Guid? userKey, string? userGroupAlias)
    {
        if (userKey is { } user)
        {
            var scope = await startNodes.GetScopeForUserAsync(user, StartNodeTree.Element);
            return scope?.State == StartNodeSubjectState.NoAccess
                ? Build(StartNodeAccess.NotVisible, scope.State, await startNodes.GetForUserAsync(user, StartNodeTree.Element), PermissionDomain.Library, isGroup: false)
                : null;
        }

        if (string.IsNullOrWhiteSpace(userGroupAlias) || IsEveryone(userGroupAlias))
        {
            return null;
        }

        var groupScope = await startNodes.GetScopeForUserGroupAsync(userGroupAlias, StartNodeTree.Element);
        return groupScope?.State == StartNodeSubjectState.NoAccess
            ? Build(StartNodeAccess.NotVisible, groupScope.State, await startNodes.GetForUserGroupAsync(userGroupAlias, StartNodeTree.Element), PermissionDomain.Library, isGroup: true)
            : null;
    }

    /// <inheritdoc />
    public async Task<bool?> HasDocumentBlueprintAccessAsync(Guid? userKey, string? userGroupAlias)
    {
        StartNodeScope? scope;
        if (userKey is { } user)
        {
            scope = await startNodes.GetScopeForUserAsync(user, StartNodeTree.DocumentBlueprint);
        }
        else if (string.IsNullOrWhiteSpace(userGroupAlias) || IsEveryone(userGroupAlias))
        {
            return null;
        }
        else
        {
            scope = await startNodes.GetScopeForUserGroupAsync(userGroupAlias, StartNodeTree.DocumentBlueprint);
        }

        // Mirrors the base viewer's blueprint-access.ts: NoAccess is "no access", NotApplicable or an
        // unknown subject says nothing, and anything else (root access, or a start node) is access.
        return scope?.State switch
        {
            null or StartNodeSubjectState.NotApplicable => null,
            StartNodeSubjectState.NoAccess => false,
            _ => true,
        };
    }

    /// <summary>Whether an alias is the All Users group, which start nodes never apply to.</summary>
    /// <param name="alias">The alias.</param>
    /// <returns><see langword="true"/> for the All Users alias.</returns>
    private static bool IsEveryone(string alias) =>
        string.Equals(alias, AdvancedPermissionsConstants.EveryoneRoleAlias, StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps the package's tree to the base package's start-node tree.</summary>
    /// <param name="domain">The tree.</param>
    /// <returns>The matching start-node tree.</returns>
    private static StartNodeTree ToTree(PermissionDomain domain) =>
        domain == PermissionDomain.Library ? StartNodeTree.Element : StartNodeTree.Content;

    /// <summary>
    /// Classifies a node for a scope, returning the blocking access and the subject's state, or
    /// <see langword="null"/> when the node is reachable or cannot be verified.
    /// </summary>
    /// <param name="scope">The subject's scope; <see langword="null"/> for an unknown subject.</param>
    /// <param name="nodePath">The node's materialised path.</param>
    /// <returns>The blocking classification, or <see langword="null"/>.</returns>
    private (StartNodeAccess Access, StartNodeSubjectState State)? Classify(StartNodeScope? scope, string nodePath)
    {
        if (scope is null)
        {
            return null;
        }

        var access = startNodes.Classify(scope, nodePath);
        return access == StartNodeAccess.Accessible ? null : (access, scope.State);
    }

    /// <summary>Builds the friendly reach for a blocked subject.</summary>
    /// <param name="access">How the node is blocked.</param>
    /// <param name="state">The subject's overall start-node state.</param>
    /// <param name="snapshot">The subject's snapshot, for the start nodes in effect; may be missing.</param>
    /// <param name="domain">The tree.</param>
    /// <param name="isGroup">Whether the subject is a single user group.</param>
    /// <returns>The reach.</returns>
    private static StartNodeReach Build(
        StartNodeAccess access,
        StartNodeSubjectState state,
        StartNodeSnapshot? snapshot,
        PermissionDomain domain,
        bool isGroup)
    {
        var library = domain == PermissionDomain.Library;
        var explanation = state == StartNodeSubjectState.NoAccess
            ? (library, isGroup) switch
            {
                (true, true) => LibraryNoAccessGroup,
                (true, false) => LibraryNoAccessUser,
                (false, true) => NoAccessGroup,
                _ => NoAccessUser,
            }
            : access == StartNodeAccess.PathOnly ? PathOnlyExplanation : NotVisibleExplanation;

        return new StartNodeReach(
            access == StartNodeAccess.PathOnly ? PathOnlyLabel : NotVisibleLabel,
            explanation,
            snapshot is null ? [] : StartNodesInEffect(snapshot),
            library ? LibraryFix : ContentFix,
            isGroup ? GroupNote : null);
    }

    /// <summary>
    /// The start nodes in effect, one per node, with who set each. Configured start nodes that change
    /// nothing (covered, replaced, deleted) are left out, as on the viewer's card.
    /// </summary>
    /// <param name="snapshot">The subject's snapshot.</param>
    /// <returns>The start nodes in effect.</returns>
    private static IReadOnlyList<StartNodeRef> StartNodesInEffect(StartNodeSnapshot snapshot) =>
        snapshot.Sources
            .Where(s => s.Status == StartNodeSourceStatus.InUse && s.Source.StartNodeId is not null)
            .GroupBy(s => s.Source.StartNodeId!.Value)
            .Select(g => new StartNodeRef(
                snapshot.Nodes.TryGetValue(g.Key, out var info) && !string.IsNullOrEmpty(info.Name) ? info.Name : "the root",
                SetBy(g.Select(s => s.Source).ToList())))
            .ToList();

    /// <summary>Phrases who set a start node, in the viewer's words (<c>startNodes_source*</c>).</summary>
    /// <param name="sources">Every source that sets this start node.</param>
    /// <returns>"set on the user", "from Editors", or "set on the user and from Editors".</returns>
    private static string SetBy(IReadOnlyList<StartNodeSource> sources)
    {
        var onUser = sources.Any(s => s.Kind == StartNodeSourceKind.User);
        var groups = string.Join(", ", sources
            .Where(s => s.Kind == StartNodeSourceKind.UserGroup)
            .Select(s => s.UserGroupName ?? s.UserGroupAlias)
            .Where(n => !string.IsNullOrEmpty(n))
            .Distinct());

        return (onUser, groups.Length > 0) switch
        {
            (true, true) => $"set on the user and from {groups}",
            (true, false) => SetOnUser,
            _ => $"from {groups}",
        };
    }
}
