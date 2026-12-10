using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Abstractions.Interfaces;
using Umbraco.Community.AdvancedPermissions.Abstractions.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Tools;

/// <summary>
/// The single, parameterized "explain effective access" tool. It answers "what is the effective
/// permission decision, and why" for a content node, for one of four subjects selected by
/// <see cref="ExplainAccessArgs.Subject"/>: the current backoffice user, a specific user, a single user
/// group, or all user groups. The three former tools (<c>uap_explain_user_access</c>,
/// <c>uap_explain_role_access</c>, <c>uap_who_can</c>) collapse into this one because they are the same
/// operation differing only by subject. Every result is projected through <see cref="IPermissionPresenter"/>
/// so the model only ever sees friendly labels — never role aliases, verb identifiers, scope/state enum
/// names, or node GUIDs.
/// </summary>
/// <param name="permissions">The permission service used to resolve effective node permissions.</param>
/// <param name="pathResolver">The resolver that builds the root-to-node ancestor key path.</param>
/// <param name="presenters">Creates the presenter that maps raw permission data to friendly labels, once per call.</param>
/// <param name="userGroupService">The Umbraco user group service, read once per call into a <see cref="UserGroupDirectory"/>.</param>
/// <param name="backOfficeSecurityAccessor">Accessor used to resolve the current backoffice user for the current-user subject.</param>
/// <param name="docTypePermissions">The doc-type permission service used to resolve "Insert Options" (type-create) decisions.</param>
/// <param name="contentTypeService">The Umbraco content-type service used to enumerate candidate document types and resolve allowed children.</param>
/// <param name="entityService">The Umbraco entity service used to resolve the parent node's content type for the structural allowed-children check.</param>
/// <param name="remediation">The remediation service used to compute confirmed denial-to-allow changes when <see cref="ExplainAccessArgs.SuggestFix"/> is set.</param>
/// <param name="userService">The Umbraco user service used to resolve a user's group memberships when building the remediation role set for the user/current-user subjects.</param>
/// <param name="lookupGuard">Refuses lookups of anyone other than the asker unless the asker has Users-section access.</param>
/// <param name="startNodeReach">Works out whether the subject's start nodes block it from the node, which Umbraco checks before any permission.</param>
/// <param name="nodeNames">Finds a content node by name, for when the copilot has no key (away from a document it has none).</param>
/// <param name="userNames">Finds a user by name, username or email, so the model never has to ask an editor for a user key.</param>
[AITool("uap_explain_access", "Explain access", ScopeId = "advanced-permissions:read")]
internal sealed class ExplainAccessTool(
    IAdvancedPermissionService permissions,
    IContentPathResolver pathResolver,
    IPermissionPresenterFactory presenters,
    IUserGroupService userGroupService,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    IDocTypePermissionService docTypePermissions,
    IContentTypeService contentTypeService,
    IEntityService entityService,
    IPermissionRemediationService remediation,
    IUserService userService,
    IPermissionLookupGuard lookupGuard,
    IStartNodeReachResolver startNodeReach,
    IContentNodeNameResolver nodeNames,
    IUserNameResolver userNames)
    : AIToolBase<ExplainAccessArgs>
{
    /// <summary>
    /// The error for the user subject without a user. Shared by the node and type-create paths so both
    /// name the same two ways to identify one.
    /// </summary>
    private const string UserRequired =
        "A user (their name, username or email) or a userKey is required when explaining access for a specific user.";

    /// <summary>
    /// The path the top of the tree is resolved along: the virtual root alone, which holds the Default
    /// permissions row — the same path the base package's root check resolves with.
    /// </summary>
    private static readonly Guid[] VirtualRootPath = [AdvancedPermissionsConstants.VirtualRootNodeKey];

    /// <inheritdoc />
    public override string Description =>
        "Answer 'what is the effective permission decision, and why' for a content node. " +
        "Set `subject`: `current-user` (the editor asking about themselves — 'why can't I publish/delete/edit this?'), " +
        "`user` (one specific user), `user-group` (one user group, or 'All Users' — 'what can Editors do here?'), " +
        "or `all-user-groups` (every user group — 'who can publish/edit/delete here?'). " +
        "Name the content node with `nodeKey` when you have it (the page the editor has open), or else with `nodeName`, " +
        "its name as shown in the content tree ('Blog'). Name a `user` with `userKey`, or else with `user`: their name, " +
        "username or email as the editor gave it ('Rita'). Names are all you need — never ask the editor for a key. " +
        "A name that matches several pages or people, or only similar names, returns candidates (where each page " +
        "sits, or each person's username and email): ask the editor which one they mean, then call again with its key. " +
        "Call this FIRST whenever someone can't perform an action or the editor looks restricted: " +
        "fields read-only / can't save, can't trash/delete, Publish/Unpublish disabled, can't move/copy/sort/rollback, " +
        "can't set notifications / culture & hostnames / public access, or Create is missing. " +
        "A Deny entry or the user's start nodes are the common, invisible causes — check this before " +
        "attributing a block to anything else. " +
        "A `Blocked (start nodes)` result means Umbraco blocks the node before any permission is checked " +
        "(`ifInsideStartNodes` is what the permissions alone would give); relay its `startNodes` and never " +
        "suggest a permission entry as the fix. " +
        "Start nodes are always checked: a result with no `startNodes` means they don't block the subject here, " +
        "so the result stands as given — never say start nodes were not taken into account. " +
        "Creating a Document Blueprint also needs Document Blueprint access, which no permission entry controls: the " +
        "Create Document Blueprint result then carries `documentBlueprintAccess` (a roster lists the user groups without " +
        "it in `noDocumentBlueprintAccessUserGroups`). Relay it; when it says the action won't appear, never tell the " +
        "editor they can create a Document Blueprint, and never suggest a permission entry as the fix. " +
        "Returns each permission's Allowed/Denied result with the reason (which user group and node, and whether the " +
        "entry is set directly on the node or inherited). " +
        "Set suggestFix=true (with a single `permission`, node aspect, and the `current-user`/`user`/`user-group` subject) to also get " +
        "the concrete, confirmed changes that would grant a denied permission — computed by simulating them against " +
        "the resolver, so do NOT guess fixes yourself (a plain Allow entry cannot beat a Deny entry on the same node). " +
        "Looking up another user, a user group, or every user group needs access to the Users section " +
        "(the base package's Access Viewer has the same rule); asking about your own access (`current-user`) never does. " +
        "This is READ-ONLY: it describes the entries a human must add in the backoffice Permissions Editor; it never " +
        "applies them, and you cannot apply or change permissions — never offer to. " +
        "Permissions are independent of publishing, so this works on any content node whether it is published, a " +
        "draft, or never published — if another tool fails to resolve a node, that says nothing about this one. " +
        "To compare two nodes ('why can I delete this but not its parent?'), call this once per node and compare " +
        "the deciding entries; the `ancestors` on the result gives you each parent's name and key to pass straight " +
        "back in, so you never need the content tools to walk the tree. " +
        "Set aspect=type-create for 'why can't I create/insert document type X here?', 'what document types can I create here?', " +
        "or 'who can create type X here?' — this covers the Insert Options / allowed-child-types restrictions " +
        "(for type-create, the node is the PARENT node; set contentTypeKey to focus a single document type, or omit it for the full roster). " +
        "Set `place` for the two places that have no node, and pass no node with them: `root` for the top of the content " +
        "tree ('can't create at the top of the tree', or can't move, copy, publish or sort at the top level; with " +
        "aspect=type-create, which document types can be created there) and `recycle-bin` for the recycle bin " +
        "('can't empty the recycle bin', can't delete it permanently, 'can't restore'). Both are checked against the " +
        "Default permissions row, after the start nodes: only users whose start nodes include the root reach them, so a " +
        "`Blocked (start nodes)` result there is never fixed by a permission entry. `recycle-bin` returns each action " +
        "with the permissions it needs (Delete; Move plus Read to restore) and carries no fix: for a confirmed fix, ask " +
        "again with place=root, that permission and suggestFix=true, because the same row decides both.";

    /// <inheritdoc />
    protected override async Task<object> ExecuteAsync(ExplainAccessArgs args, CancellationToken cancellationToken = default)
    {
        if (args.Subject != ExplainSubject.CurrentUser && !lookupGuard.CanInspectOthers())
        {
            return new AccessError(PermissionLookupGuard.OtherSubjectRefusal);
        }

        // One read of the user groups and one presenter for this call, handed down to every step: the
        // tool is a singleton, so anything it kept between calls would outlive a renamed or added group.
        var groups = await UserGroupDirectory.LoadAsync(userGroupService, cancellationToken);
        var presenter = presenters.Create(PermissionDomain.Content, groups);

        if (args.Subject == ExplainSubject.UserGroup && !string.IsNullOrWhiteSpace(args.UserGroup))
        {
            var match = groups.Resolve(args.UserGroup);
            if (match.Alias is null)
            {
                return new AccessError(match.Error!);
            }

            args = args with { UserGroup = match.Alias };
        }

        // Names are resolved to keys here, once, and everything below runs exactly as for a call by keys. A
        // key always wins over a name. Anything but a single match goes back to the editor as candidates.
        if (args.Subject == ExplainSubject.User && args.UserKey is null && !string.IsNullOrWhiteSpace(args.User))
        {
            var user = await userNames.ResolveAsync(args.User);
            if (user.UserKey is null)
            {
                return (object?)user.Candidates ?? new AccessError(user.Error ?? "That user could not be found.");
            }

            args = args with { UserKey = user.UserKey };
        }

        // The top of the tree and the recycle bin have no node: the place itself is the target, so a node key
        // or name given alongside it is ignored, never looked up.
        if (args.Place == ExplainPlace.RecycleBin)
        {
            return await ExplainRecycleBinAsync(args, presenter, groups, cancellationToken);
        }

        if (args.Place == ExplainPlace.Root)
        {
            var root = AdvancedPermissionsConstants.VirtualRootNodeKey;
            var rootPath = startNodeReach.GetNodePath(root, PermissionDomain.Content);
            return args.Aspect == ExplainAspect.TypeCreate
                ? await ExplainTypeCreateAsync(args, root, VirtualRootPath, rootPath, presenter, groups, cancellationToken)
                : await ExplainNodeAsync(args, root, VirtualRootPath, rootPath, presenter, groups, cancellationToken);
        }

        if (args.NodeKey is null && !string.IsNullOrWhiteSpace(args.NodeName))
        {
            var node = await nodeNames.ResolveAsync(args.NodeName);
            if (node.NodeKey is null)
            {
                return (object?)node.Candidates ?? new AccessError(node.Error ?? "That content node could not be found.");
            }

            args = args with { NodeKey = node.NodeKey };
        }

        if (args.NodeKey is not { } nodeKey)
        {
            return new AccessError("A nodeKey or nodeName is required to explain access at a content node.");
        }

        var path = pathResolver.GetPathFromRoot(nodeKey);

        // Read once and handed to every start-node check: a roster checks each user group against the same
        // node, and used to read its path again for every group.
        var nodePath = startNodeReach.GetNodePath(nodeKey, PermissionDomain.Content);

        return args.Aspect == ExplainAspect.TypeCreate
            ? await ExplainTypeCreateAsync(args, nodeKey, path, nodePath, presenter, groups, cancellationToken)
            : await ExplainNodeAsync(args, nodeKey, path, nodePath, presenter, groups, cancellationToken);
    }

    /// <summary>
    /// Dispatches the node-permission aspect (the default, unchanged behaviour) to the appropriate
    /// subject handler.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The content node, resolved from its key or its name.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="groups">This call's user groups.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict/roster, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainNodeAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken) =>
        args.Subject switch
        {
            ExplainSubject.CurrentUser => await ExplainCurrentUserAsync(args, nodeKey, path, nodePath, presenter, cancellationToken),
            ExplainSubject.User => await ExplainUserAsync(args, nodeKey, path, nodePath, presenter, cancellationToken),
            ExplainSubject.UserGroup => await ExplainRoleAsync(args, nodeKey, path, nodePath, presenter, cancellationToken),
            ExplainSubject.AllUserGroups => await ExplainAllRolesAsync(
                args,
                nodeKey,
                path,
                nodePath,
                presenter,
                groups,
                string.IsNullOrWhiteSpace(args.Permission) ? null : [args.Permission],
                cancellationToken),
            _ => new AccessError("Unknown subject."),
        };

    /// <summary>
    /// Explains the recycle bin. It is not in the tree, so, as in the base package's own check, its actions
    /// are resolved on the Default permissions row — only the permissions they need (Delete, Move, Read) —
    /// and the start nodes are checked against the bin's own path, which only root access reaches. The
    /// focused permission and <see cref="ExplainAccessArgs.SuggestFix"/> do not apply: the answer covers every
    /// bin action, and a fix for the same row is computed with <see cref="ExplainPlace.Root"/>.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="groups">This call's user groups, for the all-user-groups roster.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A <see cref="RecycleBinExplanation"/>, a <see cref="RecycleBinRoster"/>, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainRecycleBinAsync(
        ExplainAccessArgs args,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        if (args.Aspect == ExplainAspect.TypeCreate)
        {
            return new AccessError(RecycleBinAnswers.TypeCreateNotApplicable);
        }

        const PermissionDomain domain = PermissionDomain.Content;
        var root = AdvancedPermissionsConstants.VirtualRootNodeKey;
        var verbs = RecycleBinAnswers.Verbs(domain);
        var binPath = startNodeReach.GetNodePath(RecycleBinAnswers.Key(domain), domain);

        switch (args.Subject)
        {
            case ExplainSubject.CurrentUser or ExplainSubject.User:
                var userKey = args.Subject == ExplainSubject.CurrentUser
                    ? backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key
                    : args.UserKey;
                if (userKey is null)
                {
                    return new AccessError(args.Subject == ExplainSubject.CurrentUser ? "Could not determine the current user." : UserRequired);
                }

                return await RecycleBinAnswers.ExplainAsync(
                    domain,
                    await permissions.ResolveAllAsync(userKey.Value, root, RecycleBinAnswers.RootPath, verbs, cancellationToken),
                    await startNodeReach.ForUserAsync(userKey.Value, binPath, domain),
                    presenter,
                    args.ResponseFormat,
                    cancellationToken);

            case ExplainSubject.UserGroup:
                if (string.IsNullOrWhiteSpace(args.UserGroup))
                {
                    return new AccessError("A userGroup is required when explaining access for a single user group.");
                }

                return await RecycleBinAnswers.ExplainAsync(
                    domain,
                    await permissions.ResolveForRoleAsync(args.UserGroup, root, RecycleBinAnswers.RootPath, verbs, cancellationToken),
                    await startNodeReach.ForUserGroupAsync(args.UserGroup, binPath, domain),
                    presenter,
                    args.ResponseFormat,
                    cancellationToken);

            case ExplainSubject.AllUserGroups:
                var report = (AccessRosterReport)await ExplainAllRolesAsync(
                    args with { Permission = null }, root, RecycleBinAnswers.RootPath, binPath, presenter, groups, verbs, cancellationToken);
                return RecycleBinAnswers.ToRoster(domain, report, presenter);

            default:
                return new AccessError("Unknown subject.");
        }
    }

    /// <summary>
    /// Resolves the current backoffice user from the security accessor and explains their access, or
    /// returns a friendly error when no user is in context.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The content node.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainCurrentUserAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var userKey = backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;
        if (userKey is null)
        {
            return new AccessError("Could not determine the current user.");
        }

        return await ResolveForUserAsync(userKey.Value, args, nodeKey, path, nodePath, presenter, cancellationToken);
    }

    /// <summary>
    /// Explains a specific user's access, or returns a friendly error when the user key is missing.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The content node.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainUserAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (args.UserKey is null)
        {
            return new AccessError(UserRequired);
        }

        return await ResolveForUserAsync(args.UserKey.Value, args, nodeKey, path, nodePath, presenter, cancellationToken);
    }

    /// <summary>
    /// Resolves and presents a single user's effective access: one verdict per verb, or a single verdict
    /// when a verb is focused.
    /// </summary>
    /// <param name="userKey">The user to resolve for.</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The content node.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly verdict or explanation.</returns>
    private async Task<object> ResolveForUserAsync(
        Guid userKey,
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var reach = await startNodeReach.ForUserAsync(userKey, nodePath, PermissionDomain.Content);

        if (!string.IsNullOrWhiteSpace(args.Permission))
        {
            var single = await permissions.ResolveAsync(userKey, nodeKey, path, args.Permission, cancellationToken);
            var verdict = Format(await presenter.ToVerdictAsync(single, cancellationToken), args.ResponseFormat)
                with { Ancestors = BuildAncestors(nodeKey, path, presenter) };
            if (reach is not null)
            {
                return Block(verdict, reach);
            }

            var roleAliases = await GetUserRoleAliasesAsync(userKey);
            var remediated = await AttachRemediationAsync(verdict, single, args, nodeKey, path, roleAliases, presenter, cancellationToken);
            return await AddBlueprintNoteAsync(remediated, single, userKey, null);
        }

        var all = await permissions.ResolveAllAsync(userKey, nodeKey, path, null, cancellationToken);
        var explanation = Block(
            Format(
                await presenter.ToExplanationAsync(all, nodeKey, BuildAncestors(nodeKey, path, presenter), cancellationToken),
                args.ResponseFormat),
            reach);
        return reach is null ? await AddBlueprintNoteAsync(explanation, all, presenter, userKey, null) : explanation;
    }

    /// <summary>
    /// Explains a single user group's access, or returns a friendly error when the user group alias is
    /// missing.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The content node.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainRoleAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(args.UserGroup))
        {
            return new AccessError("A userGroup is required when explaining access for a single user group.");
        }

        var verbs = string.IsNullOrWhiteSpace(args.Permission) ? null : new[] { args.Permission };
        var resolved = await permissions.ResolveForRoleAsync(args.UserGroup, nodeKey, path, verbs, cancellationToken);
        var reach = await startNodeReach.ForUserGroupAsync(args.UserGroup, nodePath, PermissionDomain.Content);

        if (!string.IsNullOrWhiteSpace(args.Permission) && resolved.TryGetValue(args.Permission, out var single))
        {
            var verdict = Format(await presenter.ToVerdictAsync(single, cancellationToken), args.ResponseFormat)
                with { Ancestors = BuildAncestors(nodeKey, path, presenter) };
            if (reach is not null)
            {
                return Block(verdict, reach);
            }

            // Node-level role resolution uses ONLY the role itself — $everyone is excluded (mirrors
            // AdvancedPermissionService.ResolveForRoleAsync). The remediation must simulate with the same
            // single-role set or its baseline would not match the verdict being explained.
            IReadOnlyList<string> roleAliases = [args.UserGroup];
            var remediated = await AttachRemediationAsync(verdict, single, args, nodeKey, path, roleAliases, presenter, cancellationToken);
            return await AddBlueprintNoteAsync(remediated, single, null, args.UserGroup);
        }

        var explanation = Block(
            Format(
                await presenter.ToExplanationAsync(resolved, nodeKey, BuildAncestors(nodeKey, path, presenter), cancellationToken),
                args.ResponseFormat),
            reach);
        return reach is null ? await AddBlueprintNoteAsync(explanation, resolved, presenter, null, args.UserGroup) : explanation;
    }

    /// <summary>
    /// Builds the evaluated node's ancestor chain — root first, parent last — from the path the resolver
    /// already needed. The node itself and the virtual-root sentinel are excluded, so a root-level node
    /// yields an empty chain rather than a parent that does not exist.
    /// </summary>
    /// <param name="nodeKey">The evaluated node, excluded from its own ancestor chain.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="presenter">This call's presenter, which names the ancestors.</param>
    /// <returns>The named ancestor chain, empty when the node sits at the root.</returns>
    private static IReadOnlyList<NodeRef> BuildAncestors(Guid nodeKey, IReadOnlyList<Guid> path, IPermissionPresenter presenter) =>
        path
            .Where(k => k != nodeKey && k != AdvancedPermissionsConstants.VirtualRootNodeKey)
            .Select(k => new NodeRef(presenter.GetNodeName(k), k))
            .ToList();

    /// <summary>
    /// Builds a "who can do this here" roster across every assignable role. With a focused verb it returns
    /// a single <see cref="AccessRoster"/>; without one it returns a per-action <see cref="AccessRosterReport"/>.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The content node.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="groups">This call's user groups, every one of which (plus All Users) gets a roster line.</param>
    /// <param name="verbs">The permissions to resolve; <see langword="null"/> for all of them.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>An <see cref="AccessRoster"/> (single verb) or <see cref="AccessRosterReport"/> (all verbs).</returns>
    private async Task<object> ExplainAllRolesAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        IReadOnlyList<string>? verbs,
        CancellationToken cancellationToken)
    {
        var node = presenter.GetNodeName(nodeKey);

        // verb -> (allowed roles, denied roles, roles blocked by a start node elsewhere, roles with no start
        // node), preserving first-seen verb order.
        var rosters = new Dictionary<string, (List<string> Allowed, List<string> Denied, List<string> Blocked, List<string> NoStartNode)>(StringComparer.Ordinal);
        var verbOrder = new List<string>();

        // Groups with no Document Blueprint start node of their own, for the Create Document Blueprint line.
        var noBlueprintAccess = new List<string>();

        foreach (var roleAlias in groups.AliasesWithEveryone)
        {
            var resolved = await permissions.ResolveForRoleAsync(roleAlias, nodeKey, path, verbs, cancellationToken);
            if (resolved.Count == 0)
            {
                continue;
            }

            var displayName = await presenter.GetRoleDisplayNameAsync(roleAlias, cancellationToken);

            // A group whose own start node does not reach the node is flagged, but keeps its permission
            // result: users combine the start nodes of all their groups, so the group's permission still
            // applies to members who reach the node another way.
            var flag = ClassifyReach(await startNodeReach.ForUserGroupAsync(roleAlias, nodePath, PermissionDomain.Content));
            // All Users has no start nodes of its own, so it is never asked about (the viewer says nothing for it).
            if (resolved.ContainsKey(AdvancedPermissionsConstants.VerbCreateBlueprint)
                && !string.Equals(roleAlias, AdvancedPermissionsConstants.EveryoneRoleAlias, StringComparison.OrdinalIgnoreCase)
                && await startNodeReach.HasDocumentBlueprintAccessAsync(null, roleAlias) == false)
            {
                noBlueprintAccess.Add(displayName);
            }

            foreach (var permission in resolved.Values)
            {
                if (!rosters.TryGetValue(permission.Verb, out var bucket))
                {
                    bucket = (new List<string>(), new List<string>(), new List<string>(), new List<string>());
                    rosters[permission.Verb] = bucket;
                    verbOrder.Add(permission.Verb);
                }

                (permission.IsAllowed ? bucket.Allowed : bucket.Denied).Add(displayName);
                if (flag == StartNodeFlag.Blocked)
                {
                    bucket.Blocked.Add(displayName);
                }
                else if (flag == StartNodeFlag.NoStartNode)
                {
                    bucket.NoStartNode.Add(displayName);
                }
            }
        }

        var actions = verbOrder
            .Select(verb => new AccessRoster(
                presenter.GetVerbDisplayName(verb),
                node,
                rosters[verb].Allowed,
                rosters[verb].Denied,
                rosters[verb].Blocked.Count > 0 ? rosters[verb].Blocked : null,
                rosters[verb].Blocked.Count > 0 ? StartNodeReach.RosterNote : null,
                rosters[verb].NoStartNode.Count > 0 ? rosters[verb].NoStartNode : null,
                rosters[verb].NoStartNode.Count > 0 ? StartNodeReach.NoStartNodeRosterNote : null,
                IsBlueprintVerb(verb) && noBlueprintAccess.Count > 0 ? noBlueprintAccess : null,
                IsBlueprintVerb(verb) && noBlueprintAccess.Count > 0 ? DocumentBlueprintAnswers.RosterNote : null))
            .ToList();

        // A focused verb yields exactly one roster — return it directly for a tighter answer.
        if (!string.IsNullOrWhiteSpace(args.Permission))
        {
            return actions.Count == 1
                ? actions[0]
                : new AccessRoster(presenter.GetVerbDisplayName(args.Permission), node, [], []);
        }

        return new AccessRosterReport(node, actions);
    }

    /// <summary>Whether a verb is Create Document Blueprint, the one permission that also needs Document Blueprint access.</summary>
    /// <param name="verb">The verb.</param>
    /// <returns><see langword="true"/> for Create Document Blueprint.</returns>
    private static bool IsBlueprintVerb(string verb) =>
        string.Equals(verb, AdvancedPermissionsConstants.VerbCreateBlueprint, StringComparison.Ordinal);

    /// <summary>
    /// Adds the Document Blueprint access note to a Create Document Blueprint verdict that start nodes do not
    /// block, as the base Access Viewer does. Any other verdict is returned unchanged, without asking.
    /// </summary>
    /// <param name="verdict">The verdict, after start nodes and remediation.</param>
    /// <param name="permission">The resolved permission the verdict was built from.</param>
    /// <param name="userKey">The user, when the subject is a user.</param>
    /// <param name="userGroupAlias">The user group alias, when the subject is a user group.</param>
    /// <returns>The verdict, with the note when one applies.</returns>
    private async Task<AccessVerdict> AddBlueprintNoteAsync(AccessVerdict verdict, EffectivePermission permission, Guid? userKey, string? userGroupAlias)
    {
        if (!IsBlueprintVerb(permission.Verb))
        {
            return verdict;
        }

        var hasAccess = await startNodeReach.HasDocumentBlueprintAccessAsync(userKey, userGroupAlias);
        return verdict with
        {
            DocumentBlueprintAccess = DocumentBlueprintAnswers.ForVerdict(hasAccess, permission.IsAllowed, isUserGroup: userKey is null),
        };
    }

    /// <summary>
    /// Adds the Document Blueprint access note to the Create Document Blueprint verdict of an unblocked
    /// all-permissions answer. The access is read only when that verdict is there.
    /// </summary>
    /// <param name="explanation">The unblocked explanation.</param>
    /// <param name="resolved">The resolved permissions it was built from, by verb.</param>
    /// <param name="presenter">This call's presenter, which names the verdict.</param>
    /// <param name="userKey">The user, when the subject is a user.</param>
    /// <param name="userGroupAlias">The user group alias, when the subject is a user group.</param>
    /// <returns>The explanation, with the note when one applies.</returns>
    private async Task<AccessExplanation> AddBlueprintNoteAsync(
        AccessExplanation explanation,
        IReadOnlyDictionary<string, EffectivePermission> resolved,
        IPermissionPresenter presenter,
        Guid? userKey,
        string? userGroupAlias)
    {
        if (!resolved.TryGetValue(AdvancedPermissionsConstants.VerbCreateBlueprint, out var blueprint))
        {
            return explanation;
        }

        var hasAccess = await startNodeReach.HasDocumentBlueprintAccessAsync(userKey, userGroupAlias);
        var note = DocumentBlueprintAnswers.ForVerdict(hasAccess, blueprint.IsAllowed, isUserGroup: userKey is null);
        if (note is null)
        {
            return explanation;
        }

        var name = presenter.GetVerbDisplayName(AdvancedPermissionsConstants.VerbCreateBlueprint);
        return explanation with
        {
            Permissions = explanation.Permissions
                .Select(v => v.Permission == name ? v with { DocumentBlueprintAccess = note } : v)
                .ToList(),
        };
    }

    /// <summary>
    /// Applies the requested response format to a single verdict: <see cref="ExplainResponseFormat.Concise"/>
    /// keeps only the highest-priority reason; <see cref="ExplainResponseFormat.Detailed"/> keeps the full chain.
    /// </summary>
    /// <param name="verdict">The friendly verdict to format.</param>
    /// <param name="format">The requested response format.</param>
    /// <returns>The formatted verdict.</returns>
    private static AccessVerdict Format(AccessVerdict verdict, ExplainResponseFormat format) =>
        format == ExplainResponseFormat.Detailed || verdict.Reasons.Count <= 1
            ? verdict
            : verdict with { Reasons = [verdict.Reasons[0]] };

    /// <summary>
    /// Applies the requested response format to a full explanation by formatting each contained verdict.
    /// </summary>
    /// <param name="explanation">The friendly explanation to format.</param>
    /// <param name="format">The requested response format.</param>
    /// <returns>The formatted explanation.</returns>
    private static AccessExplanation Format(AccessExplanation explanation, ExplainResponseFormat format) =>
        format == ExplainResponseFormat.Detailed
            ? explanation
            : explanation with { Permissions = explanation.Permissions.Select(v => Format(v, format)).ToList() };

    /// <summary>
    /// Marks a verdict as blocked by start nodes: the result becomes "Blocked (start nodes)", the
    /// permission-only result moves to <see cref="AccessVerdict.IfInsideStartNodes"/>, and any fix is
    /// dropped — no permission entry can change a start-node block.
    /// </summary>
    /// <param name="verdict">The permission-only verdict.</param>
    /// <param name="reach">Why start nodes block the subject; <see langword="null"/> when nested inside an explanation that carries it.</param>
    /// <returns>The blocked verdict.</returns>
    private static AccessVerdict Block(AccessVerdict verdict, StartNodeReach? reach) =>
        verdict with
        {
            Result = StartNodeReach.BlockedResult,
            IfInsideStartNodes = verdict.Result,
            StartNodes = reach,
            Remediations = null,
        };

    /// <summary>
    /// Marks every verdict of an explanation as blocked when start nodes block the subject, carrying the
    /// reason once at the top; returns the explanation unchanged otherwise.
    /// </summary>
    /// <param name="explanation">The permission-only explanation.</param>
    /// <param name="reach">Why start nodes block the subject, or <see langword="null"/> when they do not.</param>
    /// <returns>The explanation, blocked or unchanged.</returns>
    private static AccessExplanation Block(AccessExplanation explanation, StartNodeReach? reach) =>
        reach is null
            ? explanation
            : explanation with
            {
                Permissions = explanation.Permissions.Select(v => Block(v, reach: null)).ToList(),
                StartNodes = reach,
            };

    // ----------------------------------------------------------------------------------------------
    // Remediation ("suggest fix"). Opt-in via ExplainAccessArgs.SuggestFix. Computed ONLY for a single
    // focused verb (the all-verbs explanation path attaches nothing — keeping the work bounded), only
    // for the node aspect, and only for the current-user / user / user-group subjects (never
    // all-user-groups, which has no single role set to simulate against). Each suggestion is a
    // CONFIRMED change: the remediation
    // service has already re-resolved the package's pure resolver against the change and kept only the
    // mutations that flip the verdict to Allowed.
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Attaches confirmed remediations to a single denied verdict when remediation was requested. When
    /// <see cref="ExplainAccessArgs.SuggestFix"/> is unset, the verb is allowed, or no bounded change
    /// flips it, the verdict is returned unchanged.
    /// </summary>
    /// <param name="verdict">The friendly verdict produced for the focused verb.</param>
    /// <param name="permission">The raw effective permission backing the verdict.</param>
    /// <param name="args">The tool arguments (carries the focused permission and the SuggestFix flag).</param>
    /// <param name="nodeKey">The content node.</param>
    /// <param name="path">The resolved root-to-node ancestor key path.</param>
    /// <param name="roleAliases">
    /// The exact role set the verdict used — the user's groups plus <c>$everyone</c> for a user subject,
    /// or the single user group alias for a user-group subject.
    /// </param>
    /// <param name="presenter">This call's presenter, which words the remediations.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The verdict, possibly enriched with confirmed remediations.</returns>
    private async Task<AccessVerdict> AttachRemediationAsync(
        AccessVerdict verdict,
        EffectivePermission permission,
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        IReadOnlyList<string> roleAliases,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        // Gate: opt-in, denied only, single verb only, and a usable role set.
        if (!args.SuggestFix || permission.IsAllowed || string.IsNullOrWhiteSpace(args.Permission) || roleAliases.Count == 0)
        {
            return verdict;
        }

        var resolvePath = path.Count > 0 ? path : [AdvancedPermissionsConstants.VirtualRootNodeKey];

        var options = await remediation.SuggestAsync(
            nodeKey,
            resolvePath,
            roleAliases,
            args.Permission,
            PermissionState.Deny,
            // Stated explicitly rather than left to the default: this tool serves the content tree only,
            // and the Library sibling passes its own domain at the mirror-image call site.
            PermissionDomain.Content,
            cancellationToken);

        if (options.Count == 0)
        {
            return verdict;
        }

        // Only the current-user subject is the asker themselves, so only there may the grant be phrased in
        // the second person. The role set used above is exactly that user's groups, so any granting group
        // in the confirmed result is one that applies to them.
        var forAsker = args.Subject == ExplainSubject.CurrentUser;

        var friendly = new List<AccessRemediation>(options.Count);
        foreach (var option in options)
        {
            friendly.Add(await presenter.ToRemediationAsync(option, forAsker, cancellationToken));
        }

        return verdict with { Remediations = friendly };
    }

    /// <summary>
    /// Builds the role set used to resolve a user's node permissions: every user group alias the user
    /// belongs to, plus the virtual <c>$everyone</c> role. Mirrors
    /// <c>AdvancedPermissionService.BuildUserContextAsync</c> so the remediation baseline matches the
    /// verdict's ground truth. Returns an empty list when the user cannot be resolved.
    /// </summary>
    /// <param name="userKey">The user whose group memberships to resolve.</param>
    /// <returns>The user's role aliases plus <c>$everyone</c>, or an empty list when unresolved.</returns>
    private async Task<IReadOnlyList<string>> GetUserRoleAliasesAsync(Guid userKey)
    {
        var user = await userService.GetAsync(userKey);
        if (user is null)
        {
            return [];
        }

        var aliases = new List<string>();
        aliases.AddRange(user.Groups.Select(g => g.Alias));
        aliases.Add(AdvancedPermissionsConstants.EveryoneRoleAlias);
        return aliases;
    }

    // ----------------------------------------------------------------------------------------------
    // Type-create ("Insert Options") aspect.
    //
    // Mirrors the doc-type permission system used by the backoffice Create menu: the verb is
    // Umb.Document.CreateOfType, it DEFAULTS to Allow (entries narrow by exception), and it is keyed
    // per (parent node, role, content type). A document type can additionally be structurally
    // "Not applicable" when Umbraco's own allowed-children configuration disallows it under the parent
    // — independent of any permission entry. Element types are never creatable content and are excluded.
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Resolves the type-create ("Insert Options") aspect: whether the chosen subject may create document
    /// types under the parent node. With a focused <see cref="ExplainAccessArgs.ContentTypeKey"/> a single
    /// verdict/roster is returned; without one the full per-type roster for the node is returned.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The parent node, resolved from its key or its name.</param>
    /// <param name="path">The resolved root-to-parent ancestor key path (the path passed to the resolver).</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="groups">This call's user groups.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly type-create verdict/explanation/roster, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainTypeCreateAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        // The path resolver returns an empty list for the virtual root or an unresolvable node; the
        // resolver expects at least the virtual-root sentinel, matching the controller's behaviour.
        var resolvePath = path.Count > 0 ? path : [AdvancedPermissionsConstants.VirtualRootNodeKey];
        var allowedChildren = GetAllowedChildrenKeys(nodeKey);

        return args.Subject switch
        {
            ExplainSubject.AllUserGroups => await TypeCreateAllRolesAsync(args, nodeKey, resolvePath, nodePath, allowedChildren, presenter, groups, cancellationToken),
            ExplainSubject.UserGroup => await TypeCreateForRoleAsync(args, nodeKey, resolvePath, nodePath, allowedChildren, presenter, cancellationToken),
            ExplainSubject.User => await TypeCreateForUserSubjectAsync(args, args.UserKey, nodeKey, resolvePath, nodePath, allowedChildren, presenter, cancellationToken),
            ExplainSubject.CurrentUser => await TypeCreateForCurrentUserAsync(args, nodeKey, resolvePath, nodePath, allowedChildren, presenter, cancellationToken),
            _ => new AccessError("Unknown subject."),
        };
    }

    /// <summary>
    /// Resolves the type-create aspect for the current backoffice user, or returns a friendly error when
    /// no user is in context.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The parent node.</param>
    /// <param name="path">The resolved root-to-parent ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="allowedChildren">The set of structurally allowed child content-type keys under the parent.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly verdict/explanation, or an <see cref="AccessError"/>.</returns>
    private async Task<object> TypeCreateForCurrentUserAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        ISet<Guid> allowedChildren,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var userKey = backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;
        if (userKey is null)
        {
            return new AccessError("Could not determine the current user.");
        }

        return await TypeCreateForUserAsync(userKey.Value, args, nodeKey, path, nodePath, allowedChildren, presenter, cancellationToken);
    }

    /// <summary>
    /// Validates the user key for the user subject and resolves the type-create aspect for that user.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="userKey">The user key supplied on the arguments.</param>
    /// <param name="nodeKey">The parent node.</param>
    /// <param name="path">The resolved root-to-parent ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="allowedChildren">The set of structurally allowed child content-type keys under the parent.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly verdict/explanation, or an <see cref="AccessError"/>.</returns>
    private async Task<object> TypeCreateForUserSubjectAsync(
        ExplainAccessArgs args,
        Guid? userKey,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        ISet<Guid> allowedChildren,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (userKey is null)
        {
            return new AccessError(UserRequired);
        }

        return await TypeCreateForUserAsync(userKey.Value, args, nodeKey, path, nodePath, allowedChildren, presenter, cancellationToken);
    }

    /// <summary>
    /// Resolves the type-create aspect for a specific user. With a focused content type returns a single
    /// verdict; without one returns the per-type roster for the parent node.
    /// </summary>
    /// <param name="userKey">The user to resolve for.</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The parent node.</param>
    /// <param name="path">The resolved root-to-parent ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="allowedChildren">The set of structurally allowed child content-type keys under the parent.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A <see cref="TypeCreateVerdict"/> (focused) or <see cref="TypeCreateExplanation"/> (roster).</returns>
    private async Task<object> TypeCreateForUserAsync(
        Guid userKey,
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        ISet<Guid> allowedChildren,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        // Creating under a node needs access to that node, so the parent is what start nodes are checked against.
        var reach = await startNodeReach.ForUserAsync(userKey, nodePath, PermissionDomain.Content);

        if (args.ContentTypeKey is { } focused)
        {
            var permission = await docTypePermissions.ResolveCreateAsync(userKey, nodeKey, path, focused, cancellationToken);
            var verdict = await presenter.ToTypeCreateVerdictAsync(focused, permission, allowedChildren.Contains(focused), cancellationToken);
            return BlockTypeCreate(verdict, allowedChildren.Contains(focused), reach, attachReach: true);
        }

        var verdicts = new List<TypeCreateVerdict>();
        foreach (var candidate in GetCandidateContentTypes())
        {
            var permission = await docTypePermissions.ResolveCreateAsync(userKey, nodeKey, path, candidate.Key, cancellationToken);
            var verdict = await presenter.ToTypeCreateVerdictAsync(candidate.Key, permission, allowedChildren.Contains(candidate.Key), cancellationToken);
            verdicts.Add(BlockTypeCreate(verdict, allowedChildren.Contains(candidate.Key), reach, attachReach: false));
        }

        return new TypeCreateExplanation(presenter.GetNodeName(nodeKey), verdicts, reach);
    }

    /// <summary>
    /// Resolves the type-create aspect for a single role (the role plus <c>$everyone</c>). With a focused
    /// content type returns a single verdict; without one returns the per-type roster for the parent node.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The parent node.</param>
    /// <param name="path">The resolved root-to-parent ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="allowedChildren">The set of structurally allowed child content-type keys under the parent.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A <see cref="TypeCreateVerdict"/> (focused) or <see cref="TypeCreateExplanation"/> (roster), or an <see cref="AccessError"/>.</returns>
    private async Task<object> TypeCreateForRoleAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        ISet<Guid> allowedChildren,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(args.UserGroup))
        {
            return new AccessError("A userGroup is required when explaining access for a single user group.");
        }

        IReadOnlyList<string> roleAliases = [args.UserGroup, AdvancedPermissionsConstants.EveryoneRoleAlias];

        var reach = await startNodeReach.ForUserGroupAsync(args.UserGroup, nodePath, PermissionDomain.Content);

        if (args.ContentTypeKey is { } focused)
        {
            var permission = await docTypePermissions.ResolveCreateForRolesAsync(roleAliases, path, focused, AdvancedPermissionsConstants.VerbCreateOfType, cancellationToken);
            var verdict = await presenter.ToTypeCreateVerdictAsync(focused, permission, allowedChildren.Contains(focused), cancellationToken);
            return BlockTypeCreate(verdict, allowedChildren.Contains(focused), reach, attachReach: true);
        }

        var verdicts = new List<TypeCreateVerdict>();
        foreach (var candidate in GetCandidateContentTypes())
        {
            var permission = await docTypePermissions.ResolveCreateForRolesAsync(roleAliases, path, candidate.Key, AdvancedPermissionsConstants.VerbCreateOfType, cancellationToken);
            var verdict = await presenter.ToTypeCreateVerdictAsync(candidate.Key, permission, allowedChildren.Contains(candidate.Key), cancellationToken);
            verdicts.Add(BlockTypeCreate(verdict, allowedChildren.Contains(candidate.Key), reach, attachReach: false));
        }

        return new TypeCreateExplanation(presenter.GetNodeName(nodeKey), verdicts, reach);
    }

    /// <summary>
    /// Resolves the type-create aspect across every assignable role. With a focused content type returns a
    /// single <see cref="TypeCreateRoster"/> (who can create that type here); without one returns a
    /// per-type <see cref="TypeCreateRosterReport"/>.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The parent node.</param>
    /// <param name="path">The resolved root-to-parent ancestor key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="allowedChildren">The set of structurally allowed child content-type keys under the parent.</param>
    /// <param name="presenter">This call's presenter.</param>
    /// <param name="groups">This call's user groups, every one of which (plus All Users) gets a roster line.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A <see cref="TypeCreateRoster"/> (focused) or <see cref="TypeCreateRosterReport"/> (all types).</returns>
    private async Task<object> TypeCreateAllRolesAsync(
        ExplainAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        ISet<Guid> allowedChildren,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        var node = presenter.GetNodeName(nodeKey);
        var roleAliases = groups.AliasesWithEveryone;

        // Precompute friendly role display names once, and which groups their own start node keeps away
        // from the parent (creating under a node needs access to it, whatever the entries say).
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new Dictionary<string, StartNodeFlag>(StringComparer.Ordinal);
        foreach (var alias in roleAliases)
        {
            displayNames[alias] = await presenter.GetRoleDisplayNameAsync(alias, cancellationToken);
            flags[alias] = ClassifyReach(await startNodeReach.ForUserGroupAsync(alias, nodePath, PermissionDomain.Content));
        }

        var candidates = args.ContentTypeKey is { } focused
            ? [focused]
            : GetCandidateContentTypes().Select(ct => ct.Key).ToList();

        var rosters = new List<TypeCreateRoster>(candidates.Count);
        foreach (var contentTypeKey in candidates)
        {
            var name = presenter.GetContentTypeName(contentTypeKey);

            if (!allowedChildren.Contains(contentTypeKey))
            {
                rosters.Add(new TypeCreateRoster(name, node, IsApplicable: false, [], []));
                continue;
            }

            var allowed = new List<string>();
            var denied = new List<string>();
            var blocked = new List<string>();
            var noStartNode = new List<string>();
            foreach (var alias in roleAliases)
            {
                // Flagged, but still resolved: the group's entries apply to members who reach the parent
                // through another group's start node.
                if (flags[alias] == StartNodeFlag.Blocked)
                {
                    blocked.Add(displayNames[alias]);
                }
                else if (flags[alias] == StartNodeFlag.NoStartNode)
                {
                    noStartNode.Add(displayNames[alias]);
                }

                // Resolve per role with just that role + $everyone, matching the single-role semantics.
                IReadOnlyList<string> roles = alias == AdvancedPermissionsConstants.EveryoneRoleAlias
                    ? [AdvancedPermissionsConstants.EveryoneRoleAlias]
                    : [alias, AdvancedPermissionsConstants.EveryoneRoleAlias];

                var permission = await docTypePermissions.ResolveCreateForRolesAsync(roles, path, contentTypeKey, AdvancedPermissionsConstants.VerbCreateOfType, cancellationToken);
                (permission.IsAllowed ? allowed : denied).Add(displayNames[alias]);
            }

            rosters.Add(new TypeCreateRoster(
                name,
                node,
                IsApplicable: true,
                allowed,
                denied,
                blocked.Count > 0 ? blocked : null,
                blocked.Count > 0 ? StartNodeReach.RosterNote : null,
                noStartNode.Count > 0 ? noStartNode : null,
                noStartNode.Count > 0 ? StartNodeReach.NoStartNodeRosterNote : null));
        }

        // A focused type yields exactly one roster — return it directly for a tighter answer.
        return args.ContentTypeKey is not null && rosters.Count == 1
            ? rosters[0]
            : new TypeCreateRosterReport(node, rosters);
    }

    /// <summary>
    /// Marks a type-create verdict as blocked by start nodes when they keep the subject away from the
    /// parent. A type that is structurally not an allowed child stays "Not applicable": it could not be
    /// created there even with access, so blocking it would hide the more fundamental reason.
    /// </summary>
    /// <param name="verdict">The permission-only verdict.</param>
    /// <param name="isApplicable">Whether the type is an allowed child of the parent.</param>
    /// <param name="reach">Why start nodes block the subject, or <see langword="null"/> when they do not.</param>
    /// <param name="attachReach">Whether this verdict is the top-level result and so carries the reach itself.</param>
    /// <returns>The verdict, blocked or unchanged.</returns>
    private static TypeCreateVerdict BlockTypeCreate(
        TypeCreateVerdict verdict,
        bool isApplicable,
        StartNodeReach? reach,
        bool attachReach) =>
        reach is null || !isApplicable
            ? verdict
            : verdict with
            {
                Result = StartNodeReach.BlockedResult,
                IfInsideStartNodes = verdict.Result,
                StartNodes = attachReach ? reach : null,
            };

    /// <summary>
    /// Enumerates the candidate document types for the type-create aspect: every non-element content type,
    /// ordered by name, matching the doc-type editor and audit endpoints.
    /// </summary>
    /// <returns>The candidate content types.</returns>
    private IReadOnlyList<IContentType> GetCandidateContentTypes() =>
        contentTypeService.GetAll()
            .Where(ct => !ct.IsElement)
            .OrderBy(ct => ct.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Resolves the set of document-type keys structurally allowed as children of the supplied parent,
    /// mirroring the management API's <c>AuditForNode</c> logic. For the virtual root (or an unresolvable
    /// node) the allowed set is the document types flagged <c>IsAllowedAsRoot</c>; under a content node it
    /// is the parent content type's configured allowed-children list.
    /// </summary>
    /// <param name="parentNodeKey">The parent node key, or the virtual-root sentinel.</param>
    /// <returns>A set of content-type keys structurally permitted under the parent.</returns>
    private ISet<Guid> GetAllowedChildrenKeys(Guid parentNodeKey)
    {
        if (parentNodeKey == AdvancedPermissionsConstants.VirtualRootNodeKey)
        {
            return contentTypeService.GetAll()
                .Where(ct => !ct.IsElement && ct.AllowedAsRoot)
                .Select(ct => ct.Key)
                .ToHashSet();
        }

        var parent = entityService.Get(parentNodeKey, UmbracoObjectTypes.Document);
        if (parent is not IContentEntitySlim slim)
        {
            return new HashSet<Guid>();
        }

        var parentContentType = contentTypeService.Get(slim.ContentTypeAlias);
        if (parentContentType?.AllowedContentTypes is null)
        {
            return new HashSet<Guid>();
        }

        return parentContentType.AllowedContentTypes
            .Select(c => c.Key)
            .Where(k => k != Guid.Empty)
            .ToHashSet();
    }

    /// <summary>How a user group's own start node affects a roster entry.</summary>
    private enum StartNodeFlag
    {
        /// <summary>The group's own start node reaches the node.</summary>
        None,

        /// <summary>The group has a start node, but elsewhere: flagged with the full combined-start-nodes caveat.</summary>
        Blocked,

        /// <summary>
        /// The group has no start node at all, so it is blocked everywhere by design (the stock "Sensitive
        /// data" group, which only adds rights): flagged apart, with a shorter note.
        /// </summary>
        NoStartNode,
    }

    /// <summary>
    /// Classifies a user group's reach for a roster. A blocked group with no start node in effect is a
    /// group without a start node; any other blocked group has its start node elsewhere.
    /// </summary>
    /// <remarks>
    /// Content rosters only. The Library tool keeps the full note for groups without an element start node,
    /// because there that is every group but Administrators after an upgrade — the key fact, not noise.
    /// </remarks>
    /// <param name="reach">The group's reach, or <see langword="null"/> when it is not blocked.</param>
    /// <returns>The roster flag.</returns>
    private static StartNodeFlag ClassifyReach(StartNodeReach? reach) => reach switch
    {
        null => StartNodeFlag.None,
        { StartNodes.Count: 0 } => StartNodeFlag.NoStartNode,
        _ => StartNodeFlag.Blocked,
    };
}
