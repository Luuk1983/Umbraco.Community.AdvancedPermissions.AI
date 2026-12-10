using Umbraco.AI.Core.Tools;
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
/// The Library counterpart to <see cref="ExplainAccessTool"/>: answers "what is the effective permission
/// decision, and why" for the <b>Library</b> tree — its items and folders, and which element types may be
/// created in it.
/// </summary>
/// <remarks>
/// <para>
/// A sibling tool rather than two more aspects on the content tool, because the two trees differ in
/// arguments and reasoning, not merely in data. Library element-type creation takes <b>no node at all</b>
/// (Umbraco supplies no parent when creating in the Library, so the decision is section-wide), Library
/// nodes come in two kinds with different applicable permissions, and folding all four combinations into
/// one tool would double a description that is already at the limit of useful length — a cost paid on
/// every agent run. Naming the tool by domain also matches how editors think: the Library is a separate
/// section.
/// </para>
/// <para>
/// Everything shared is shared: the same four subjects, the same Concise/Detailed formats, the same
/// confirmed-remediation path, and the same presenter and remediator — bound to
/// <see cref="PermissionDomain.Library"/> so node names resolve against the Library tree and the
/// simulation reads the Library's own entries. As with the content tool, every result is projected through
/// <see cref="IPermissionPresenter"/> so the model only ever sees friendly labels.
/// </para>
/// </remarks>
/// <param name="permissions">The Library node permission service used to resolve effective item/folder permissions.</param>
/// <param name="treeResolver">The Library tree reader: the root-to-node key path, and whether a key is an item or a folder.</param>
/// <param name="presenters">Creates the presenter, bound to the Library domain, once per call.</param>
/// <param name="userGroupService">The Umbraco user group service, read once per call into a <see cref="UserGroupDirectory"/>.</param>
/// <param name="backOfficeSecurityAccessor">Accessor used to resolve the current backoffice user for the current-user subject.</param>
/// <param name="docTypePermissions">The create-filter service, used with the element-type create verb for the section-wide aspect.</param>
/// <param name="elementTypes">Provider for the element types creatable in the Library.</param>
/// <param name="remediation">The remediation service used to compute confirmed denial-to-allow changes when <see cref="ExplainLibraryAccessArgs.SuggestFix"/> is set.</param>
/// <param name="userService">The Umbraco user service used to resolve a user's group memberships.</param>
/// <param name="lookupGuard">Refuses lookups of anyone other than the asker unless the asker has Users-section access.</param>
/// <param name="startNodeReach">Works out whether the subject's element start nodes block it, which Umbraco checks before any Library permission.</param>
/// <param name="itemNames">Finds a Library item or folder by name, for when the copilot has no key.</param>
/// <param name="userNames">Finds a user by name, username or email, so the model never has to ask an editor for a user key.</param>
[AITool("uap_explain_library_access", "Explain Library access", ScopeId = "advanced-permissions:read")]
internal sealed class ExplainLibraryAccessTool(
    IElementNodePermissionService permissions,
    IElementTreeResolver treeResolver,
    IPermissionPresenterFactory presenters,
    IUserGroupService userGroupService,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    IDocTypePermissionService docTypePermissions,
    ILibraryElementTypeProvider elementTypes,
    IPermissionRemediationService remediation,
    IUserService userService,
    IPermissionLookupGuard lookupGuard,
    IStartNodeReachResolver startNodeReach,
    ILibraryItemNameResolver itemNames,
    IUserNameResolver userNames)
    : AIToolBase<ExplainLibraryAccessArgs>
{
    /// <summary>
    /// The section-wide path used for element-type creation. Umbraco supplies no parent when creating in
    /// the Library, so the decision is resolved at the virtual root — mirroring the base package's own
    /// element-type audit endpoint.
    /// </summary>
    private static readonly Guid[] SectionWidePath = [AdvancedPermissionsConstants.VirtualRootNodeKey];

    /// <summary>
    /// The error for the user subject without a user — the content tool's wording, naming both ways to
    /// identify one.
    /// </summary>
    private const string UserRequired =
        "A user (their name, username or email) or a userKey is required when explaining access for a specific user.";

    /// <inheritdoc />
    public override string Description =>
        "Answer 'what is the effective permission decision, and why' for the LIBRARY — the reusable items " +
        "and folders that live outside the content tree, managed in the Library Permissions Editor and " +
        "Library Access Viewer. Use this INSTEAD OF uap_explain_access whenever the thing in question is a " +
        "library item, a library folder, or an element type: uap_explain_access covers the content tree only, " +
        "and the two are stored and resolved separately, so an answer from the wrong one is simply about the " +
        "wrong thing. " +
        "Set `subject`: `current-user` (the editor asking about themselves — 'why can't I delete this library item?'), " +
        "`user` (one specific user), `user-group` (one user group, or 'All Users'), or `all-user-groups` " +
        "(every user group — 'who can update library items here?'). " +
        "Name a `user` with `userKey`, or else with `user`: their name, username or email as the editor gave it ('Rita'). " +
        "Text that matches several people, or only similar names, returns candidates with each person's username and " +
        "email: ask the editor which one they mean, then call again with the userKey. " +
        "With aspect=node (the default) `nodeKey` is a library item or folder — or pass `nodeName`, its name as " +
        "shown in the Library, when you don't have the key (you usually won't: never ask the editor for a key). " +
        "A name that matches several nodes, or only similar names, returns candidates with their folder: ask the " +
        "editor which one they mean and call again with its nodeKey. It returns each Library " +
        "permission's Allowed/Denied result with the reason (which user group and item, and whether the entry " +
        "is set directly or inherited). Some permissions are reported 'Not applicable' rather than allowed or " +
        "denied, because they have no meaning for that kind of node — Create on a single item, and " +
        "Publish/Unpublish/Duplicate/Rollback on a folder (those apply to the items inside it). Report that as " +
        "not applicable; do NOT describe it as denied or hunt for an entry causing it. " +
        "Set aspect=element-type-create for 'which element types can I create in the Library?' or 'why can't I " +
        "add element type X in the Library?'. That decision is SECTION-WIDE: pass NO nodeKey, because Umbraco " +
        "gives no parent when you create in the Library. Element types are creatable by DEFAULT, so a type with " +
        "no entries anywhere shows as allowed, and a Deny is what hides one — but only for someone who can reach " +
        "the Library at all: a user or user group with no element start node is `Blocked (start nodes)`, which " +
        "is the state of every group except Administrators right after an upgrade from Umbraco 17 or earlier. " +
        "Umbraco checks element start nodes before any Library permission, so a `Blocked (start nodes)` result " +
        "(`ifInsideStartNodes` is what the permissions alone would give) is never fixed by a permission entry — " +
        "relay its `startNodes` instead. A permission that is 'Not applicable' stays not applicable even then. " +
        "Element start nodes are always checked: a result with no `startNodes` means they don't block the subject " +
        "here, so the result stands as given — never say start nodes were not taken into account. " +
        "Set suggestFix=true (with a single permission, aspect=node, and the `current-user`/`user`/`user-group` " +
        "subject) to also get the concrete, confirmed changes that would grant a denied permission — computed by " +
        "simulating them against the resolver, so do NOT guess fixes yourself (a plain Allow entry cannot beat a " +
        "Deny entry on the same node). " +
        "Looking up another user, a user group, or every user group needs access to the Users section " +
        "(the base package's Access Viewer has the same rule); asking about your own access (`current-user`) never does. " +
        "Set `place` (aspect=node only) for the two places that have no node, and pass no node with them: `root` for " +
        "the top of the Library ('can't create a folder or item at the top of the Library') and `recycle-bin` for the " +
        "Library recycle bin ('can't empty the recycle bin', can't delete it permanently, 'can't restore'). Both are " +
        "checked against the Library's Default permissions row, after the element start nodes: only users whose element " +
        "start nodes include the root (the whole Library) reach them, so a `Blocked (start nodes)` result there is " +
        "never fixed by a permission entry. `recycle-bin` returns each action with the permissions it needs (Delete; " +
        "Move plus Read to restore) and carries no fix: for a confirmed fix, ask again with place=root, that permission " +
        "and suggestFix=true, because the same row decides both. " +
        "This is READ-ONLY: it describes the entries a human must add in the backoffice; it never applies them, " +
        "and you cannot apply or change permissions — never offer to.";

    /// <inheritdoc />
    protected override async Task<object> ExecuteAsync(
        ExplainLibraryAccessArgs args,
        CancellationToken cancellationToken = default)
    {
        if (args.Subject != ExplainSubject.CurrentUser && !lookupGuard.CanInspectOthers())
        {
            return new AccessError(PermissionLookupGuard.OtherSubjectRefusal);
        }

        // One read of the user groups and one presenter for this call, bound to the Library so every
        // projection resolves node keys against the Library tree and labels the virtual root as the
        // Library's Default permissions row. Handed down rather than kept: the tool is a singleton, so
        // anything it held between calls would outlive a renamed or added group.
        var groups = await UserGroupDirectory.LoadAsync(userGroupService, cancellationToken);
        var presenter = presenters.Create(PermissionDomain.Library, groups);

        if (args.Subject == ExplainSubject.UserGroup && !string.IsNullOrWhiteSpace(args.UserGroup))
        {
            var match = groups.Resolve(args.UserGroup);
            if (match.Alias is null)
            {
                return new AccessError(match.Error!);
            }

            args = args with { UserGroup = match.Alias };
        }

        // A user's name is resolved to a key here, once, with the content tool's rules: a key always wins, the
        // name is read only for the user subject, and anything but a single match goes back to the editor.
        if (args.Subject == ExplainSubject.User && args.UserKey is null && !string.IsNullOrWhiteSpace(args.User))
        {
            var user = await userNames.ResolveAsync(args.User);
            if (user.UserKey is null)
            {
                return (object?)user.Candidates ?? new AccessError(user.Error ?? "That user could not be found.");
            }

            args = args with { UserKey = user.UserKey };
        }

        return args.Aspect == LibraryAspect.ElementTypeCreate
            ? await ExplainElementTypeCreateAsync(args, presenter, groups, cancellationToken)
            : await ExplainNodeAsync(args, presenter, groups, cancellationToken);
    }

    // ----------------------------------------------------------------------------------------------
    // Node aspect: permissions on a Library item or folder. Mirrors the content tool's node aspect —
    // denied unless something allows it, resolved along the tree with scopes — with one addition the
    // content tree does not need: applicability. The Library holds two kinds of node, and some
    // permissions are meaningless for one of them.
    // ----------------------------------------------------------------------------------------------

    /// <summary>Dispatches the Library node aspect to the appropriate subject handler.</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="groups">This call's user groups.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict/roster, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainNodeAsync(
        ExplainLibraryAccessArgs args,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        // The top of the Library and its recycle bin have no node: the place itself is the target, so a node
        // key or name given alongside it is ignored, never looked up.
        if (args.Place == ExplainPlace.RecycleBin)
        {
            return await ExplainRecycleBinAsync(args, presenter, groups, cancellationToken);
        }

        if (args.Place == ExplainPlace.Root)
        {
            // The root is neither an item nor a folder, so no permission is claimed "Not applicable" there.
            var root = AdvancedPermissionsConstants.VirtualRootNodeKey;
            return await ExplainAtAsync(
                args,
                root,
                SectionWidePath,
                startNodeReach.GetNodePath(root, PermissionDomain.Library),
                LibraryNodeKind.Unknown,
                presenter,
                groups,
                cancellationToken);
        }

        if (args.NodeKey is null && !string.IsNullOrWhiteSpace(args.NodeName))
        {
            // The copilot is not offered in the Library section, so it rarely has a key: the editor's
            // name for the node is looked up, and anything but a single match goes back to the editor.
            var lookup = await itemNames.ResolveAsync(args.NodeName);
            if (lookup.NodeKey is null)
            {
                return (object?)lookup.Candidates ?? new AccessError(lookup.Error ?? "That Library item or folder could not be found.");
            }

            args = args with { NodeKey = lookup.NodeKey };
        }

        if (args.NodeKey is not { } nodeKey)
        {
            return new AccessError("A nodeKey or nodeName is required to explain permissions on a library item or folder.");
        }

        var path = treeResolver.GetPathFromRoot(nodeKey);
        var kind = treeResolver.GetNodeKind(nodeKey);

        // Read once and handed to every start-node check: a roster checks each user group against the same
        // node, and used to read its path again for every group (twice for a folder).
        var nodePath = startNodeReach.GetNodePath(nodeKey, PermissionDomain.Library);

        return await ExplainAtAsync(args, nodeKey, path, nodePath, kind, presenter, groups, cancellationToken);
    }

    /// <summary>Dispatches the node aspect at a resolved node, or at the Library root, to the subject handler.</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder, or the virtual root for the top of the Library.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="kind">Whether the node is an item or a folder; unknown for the root.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="groups">This call's user groups.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict/roster, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainAtAsync(
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        LibraryNodeKind kind,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken) =>
        args.Subject switch
        {
            ExplainSubject.CurrentUser => await ExplainCurrentUserAsync(args, nodeKey, path, nodePath, kind, presenter, cancellationToken),
            ExplainSubject.User => await ExplainUserAsync(args, nodeKey, path, nodePath, kind, presenter, cancellationToken),
            ExplainSubject.UserGroup => await ExplainRoleAsync(args, nodeKey, path, nodePath, kind, presenter, cancellationToken),
            ExplainSubject.AllUserGroups => await ExplainAllRolesAsync(
                args,
                nodeKey,
                path,
                nodePath,
                kind,
                presenter,
                groups,
                string.IsNullOrWhiteSpace(args.Permission) ? null : [args.Permission],
                cancellationToken),
            _ => new AccessError("Unknown subject."),
        };

    /// <summary>
    /// Explains the Library recycle bin. It is not in the tree, so, as in the base package's own check, its
    /// actions are resolved on the Library's Default permissions row — only the permissions they need
    /// (Delete, Move, Read) — and the element start nodes are checked against the bin's own path, which only
    /// access to the whole Library reaches. The focused permission and
    /// <see cref="ExplainLibraryAccessArgs.SuggestFix"/> do not apply: the answer covers every bin action, and
    /// a fix for the same row is computed with <see cref="ExplainPlace.Root"/>.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="groups">This call's user groups, for the all-user-groups roster.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A <see cref="RecycleBinExplanation"/>, a <see cref="RecycleBinRoster"/>, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainRecycleBinAsync(
        ExplainLibraryAccessArgs args,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        const PermissionDomain domain = PermissionDomain.Library;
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
                    args with { Permission = null },
                    root,
                    RecycleBinAnswers.RootPath,
                    binPath,
                    LibraryNodeKind.Unknown,
                    presenter,
                    groups,
                    verbs,
                    cancellationToken);
                return RecycleBinAnswers.ToRoster(domain, report, presenter);

            default:
                return new AccessError("Unknown subject.");
        }
    }

    /// <summary>Resolves the current backoffice user and explains their Library access.</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="kind">Whether the node is an item or a folder.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainCurrentUserAsync(
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        LibraryNodeKind kind,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var userKey = backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key;
        return userKey is null
            ? new AccessError("Could not determine the current user.")
            : await ResolveForUserAsync(userKey.Value, args, nodeKey, path, nodePath, kind, presenter, cancellationToken);
    }

    /// <summary>Explains a specific user's Library access.</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="kind">Whether the node is an item or a folder.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainUserAsync(
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        LibraryNodeKind kind,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken) =>
        args.UserKey is null
            ? new AccessError(UserRequired)
            : await ResolveForUserAsync(args.UserKey.Value, args, nodeKey, path, nodePath, kind, presenter, cancellationToken);

    /// <summary>
    /// Resolves and presents a single user's effective Library access: one verdict per permission, or a
    /// single verdict when one permission is focused.
    /// </summary>
    /// <param name="userKey">The user to resolve for.</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="kind">Whether the node is an item or a folder.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly verdict or explanation.</returns>
    private async Task<object> ResolveForUserAsync(
        Guid userKey,
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        LibraryNodeKind kind,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(args.Permission))
        {
            // Applicability is checked BEFORE resolving: the resolver would return a perfectly ordinary
            // Allow/Deny for a combination the product shows as N/A, and relaying that is the error.
            if (!LibraryVerbApplicability.Applies(args.Permission, kind))
            {
                return presenter.ToNotApplicableVerdict(args.Permission) with
                {
                    Ancestors = BuildAncestors(nodeKey, path, presenter),
                };
            }

            var single = await permissions.ResolveAsync(userKey, nodeKey, path, args.Permission, cancellationToken);
            var verdict = Format(await presenter.ToVerdictAsync(single, cancellationToken), args.ResponseFormat)
                with { Ancestors = BuildAncestors(nodeKey, path, presenter) };
            if (await startNodeReach.ForUserAsync(userKey, nodePath, PermissionDomain.Library) is { } blocked)
            {
                return Block(verdict, blocked);
            }

            var roleAliases = await GetUserRoleAliasesAsync(userKey);
            return await AttachRemediationAsync(verdict, single, args, nodeKey, path, roleAliases, presenter, cancellationToken);
        }

        var all = await permissions.ResolveAllAsync(userKey, nodeKey, path, null, cancellationToken);
        return Format(
            await ToExplanationAsync(all, nodeKey, path, kind, await startNodeReach.ForUserAsync(userKey, nodePath, PermissionDomain.Library), presenter, cancellationToken),
            args.ResponseFormat);
    }

    /// <summary>Explains a single user group's Library access.</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="kind">Whether the node is an item or a folder.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly explanation/verdict, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainRoleAsync(
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        LibraryNodeKind kind,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(args.UserGroup))
        {
            return new AccessError("A userGroup is required when explaining access for a single user group.");
        }

        if (!string.IsNullOrWhiteSpace(args.Permission)
            && !LibraryVerbApplicability.Applies(args.Permission, kind))
        {
            return presenter.ToNotApplicableVerdict(args.Permission) with
            {
                Ancestors = BuildAncestors(nodeKey, path, presenter),
            };
        }

        var verbs = string.IsNullOrWhiteSpace(args.Permission) ? null : new[] { args.Permission };
        var resolved = await permissions.ResolveForRoleAsync(args.UserGroup, nodeKey, path, verbs, cancellationToken);

        var reach = await startNodeReach.ForUserGroupAsync(args.UserGroup, nodePath, PermissionDomain.Library);

        if (!string.IsNullOrWhiteSpace(args.Permission) && resolved.TryGetValue(args.Permission, out var single))
        {
            var verdict = Format(await presenter.ToVerdictAsync(single, cancellationToken), args.ResponseFormat)
                with { Ancestors = BuildAncestors(nodeKey, path, presenter) };
            if (reach is not null)
            {
                return Block(verdict, reach);
            }

            // Single-group resolution uses ONLY that group — $everyone is excluded, mirroring the base
            // package's ResolveForRoleAsync. The remediation must simulate with the same single-role set
            // or its baseline would not match the verdict being explained.
            IReadOnlyList<string> roleAliases = [args.UserGroup];
            return await AttachRemediationAsync(verdict, single, args, nodeKey, path, roleAliases, presenter, cancellationToken);
        }

        return Format(await ToExplanationAsync(resolved, nodeKey, path, kind, reach, presenter, cancellationToken), args.ResponseFormat);
    }

    /// <summary>
    /// Builds a "who can do this here" roster across every assignable user group for a Library node.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="nodePath">The node's materialised path, read once for the whole call, for every start-node check.</param>
    /// <param name="kind">Whether the node is an item or a folder.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="groups">This call's user groups, every one of which (plus All Users) gets a roster line.</param>
    /// <param name="verbs">The permissions to resolve; <see langword="null"/> for all of them.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>An <see cref="AccessRoster"/> (single permission) or <see cref="AccessRosterReport"/> (all).</returns>
    private async Task<object> ExplainAllRolesAsync(
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        string? nodePath,
        LibraryNodeKind kind,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        IReadOnlyList<string>? verbs,
        CancellationToken cancellationToken)
    {
        var node = presenter.GetNodeName(nodeKey);

        if (!string.IsNullOrWhiteSpace(args.Permission)
            && !LibraryVerbApplicability.Applies(args.Permission, kind))
        {
            // No group can hold a permission that does not apply, so both rosters are empty rather than
            // one of them being populated with a meaningless verdict.
            return new AccessRoster(presenter.GetVerbDisplayName(args.Permission), node, [], []);
        }

        // verb -> (allowed groups, denied groups, groups blocked by start nodes), preserving first-seen verb order.
        var rosters = new Dictionary<string, (List<string> Allowed, List<string> Denied, List<string> Blocked)>(StringComparer.Ordinal);
        var verbOrder = new List<string>();

        foreach (var roleAlias in groups.AliasesWithEveryone)
        {
            var resolved = await permissions.ResolveForRoleAsync(roleAlias, nodeKey, path, verbs, cancellationToken);
            if (resolved.Count == 0)
            {
                continue;
            }

            var displayName = await presenter.GetRoleDisplayNameAsync(roleAlias, cancellationToken);

            // A group whose own element start node does not reach the node is flagged, but keeps its
            // permission result: users combine the start nodes of all their groups.
            var blocked = await startNodeReach.ForUserGroupAsync(roleAlias, nodePath, PermissionDomain.Library) is not null;
            foreach (var permission in resolved.Values)
            {
                // Inapplicable permissions are dropped from the roster entirely: listing every group as
                // "denied Publish" on a folder would be a misleading answer, not a useful one.
                if (!LibraryVerbApplicability.Applies(permission.Verb, kind))
                {
                    continue;
                }

                if (!rosters.TryGetValue(permission.Verb, out var bucket))
                {
                    bucket = (new List<string>(), new List<string>(), new List<string>());
                    rosters[permission.Verb] = bucket;
                    verbOrder.Add(permission.Verb);
                }

                (permission.IsAllowed ? bucket.Allowed : bucket.Denied).Add(displayName);
                if (blocked)
                {
                    bucket.Blocked.Add(displayName);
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
                rosters[verb].Blocked.Count > 0 ? StartNodeReach.RosterNote : null))
            .ToList();

        if (!string.IsNullOrWhiteSpace(args.Permission))
        {
            return actions.Count == 1
                ? actions[0]
                : new AccessRoster(presenter.GetVerbDisplayName(args.Permission), node, [], []);
        }

        return new AccessRosterReport(node, actions);
    }

    /// <summary>
    /// Projects a resolved permission set to a friendly explanation, substituting a "not applicable"
    /// verdict for every permission that has no meaning for this kind of Library node.
    /// </summary>
    /// <param name="resolved">The resolved permissions keyed by verb.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="kind">Whether the node is an item or a folder.</param>
    /// <param name="reach">Why element start nodes block the subject, or null when they do not; applicable verdicts are then blocked.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The friendly explanation.</returns>
    private async Task<AccessExplanation> ToExplanationAsync(
        IReadOnlyDictionary<string, EffectivePermission> resolved,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        LibraryNodeKind kind,
        StartNodeReach? reach,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var verdicts = new List<AccessVerdict>(resolved.Count);
        foreach (var permission in resolved.Values)
        {
            // N/A wins over blocked: a permission that never applies to this kind of node stays N/A even
            // outside the start nodes, exactly as the Library Access Viewer shows it.
            if (!LibraryVerbApplicability.Applies(permission.Verb, kind))
            {
                verdicts.Add(presenter.ToNotApplicableVerdict(permission.Verb));
                continue;
            }

            var verdict = await presenter.ToVerdictAsync(permission, cancellationToken);
            verdicts.Add(reach is null ? verdict : Block(verdict, reach: null));
        }

        return new AccessExplanation(presenter.GetNodeName(nodeKey), verdicts, BuildAncestors(nodeKey, path, presenter), reach);
    }

    /// <summary>
    /// Marks a verdict as blocked by element start nodes: the result becomes "Blocked (start nodes)", the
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

    // ----------------------------------------------------------------------------------------------
    // Element-type create aspect: which element types may be created in the Library.
    //
    // Works the opposite way round from node permissions — a type is creatable by DEFAULT and entries
    // narrow by exception — and, unlike the document-type filter, it is SECTION-WIDE: Umbraco supplies
    // no parent when creating in the Library, so it is resolved at the virtual root and takes no node.
    // There is therefore no structural "not an allowed child here" case to report.
    // ----------------------------------------------------------------------------------------------

    /// <summary>Dispatches the section-wide element-type create aspect to the appropriate subject handler.</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="groups">This call's user groups, for the all-user-groups roster.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly verdict/explanation/roster, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ExplainElementTypeCreateAsync(
        ExplainLibraryAccessArgs args,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken) =>
        args.Subject switch
        {
            ExplainSubject.CurrentUser => backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key is { } key
                ? await ElementTypeCreateForUserAsync(key, args, presenter, cancellationToken)
                : new AccessError("Could not determine the current user."),
            ExplainSubject.User => args.UserKey is { } userKey
                ? await ElementTypeCreateForUserAsync(userKey, args, presenter, cancellationToken)
                : new AccessError(UserRequired),
            ExplainSubject.UserGroup => string.IsNullOrWhiteSpace(args.UserGroup)
                ? new AccessError("A userGroup is required when explaining access for a single user group.")
                : await ElementTypeCreateForRolesAsync(
                    [args.UserGroup, AdvancedPermissionsConstants.EveryoneRoleAlias],
                    args,
                    await startNodeReach.ForLibraryCreateAsync(null, args.UserGroup),
                    presenter,
                    cancellationToken),
            ExplainSubject.AllUserGroups => await ElementTypeCreateAllRolesAsync(args, presenter, groups, cancellationToken),
            _ => new AccessError("Unknown subject."),
        };

    /// <summary>Explains element-type creation for one user, using their groups plus the All Users baseline.</summary>
    /// <param name="userKey">The user to resolve for.</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>A friendly verdict or explanation, or an <see cref="AccessError"/>.</returns>
    private async Task<object> ElementTypeCreateForUserAsync(
        Guid userKey,
        ExplainLibraryAccessArgs args,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var roleAliases = await GetUserRoleAliasesAsync(userKey);
        return roleAliases.Count == 0
            ? new AccessError("Could not resolve that user's user groups.")
            : await ElementTypeCreateForRolesAsync(
                roleAliases, args, await startNodeReach.ForLibraryCreateAsync(userKey, null), presenter, cancellationToken);
    }

    /// <summary>
    /// Resolves element-type creation for an explicit role set: one verdict for a focused element type, or
    /// one per creatable element type.
    /// </summary>
    /// <param name="roleAliases">The role set to resolve with (the caller includes <c>$everyone</c> where appropriate).</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="reach">Why the subject cannot reach the Library at all, or null when it can; every type is then blocked.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>An <see cref="ElementTypeCreateVerdict"/> or <see cref="ElementTypeCreateExplanation"/>.</returns>
    private async Task<object> ElementTypeCreateForRolesAsync(
        IReadOnlyList<string> roleAliases,
        ExplainLibraryAccessArgs args,
        StartNodeReach? reach,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        if (args.ElementTypeKey is { } focused)
        {
            var verdict = await ToElementTypeVerdictAsync(focused, roleAliases, presenter, cancellationToken);
            return reach is null ? verdict : BlockElementType(verdict) with { StartNodes = reach };
        }

        var candidates = elementTypes.GetLibraryElementTypes();
        var verdicts = new List<ElementTypeCreateVerdict>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var verdict = await ToElementTypeVerdictAsync(candidate.Key, roleAliases, presenter, cancellationToken);
            verdicts.Add(reach is null ? verdict : BlockElementType(verdict));
        }

        return new ElementTypeCreateExplanation(verdicts, reach);
    }

    /// <summary>
    /// Marks an element-type verdict as blocked because the subject has no element start node at all, so
    /// it cannot create anything in the Library whatever the create filter says.
    /// </summary>
    /// <param name="verdict">The filter-only verdict.</param>
    /// <returns>The blocked verdict, with the filter-only result kept in <see cref="ElementTypeCreateVerdict.IfInsideStartNodes"/>.</returns>
    private static ElementTypeCreateVerdict BlockElementType(ElementTypeCreateVerdict verdict) =>
        verdict with { Result = StartNodeReach.BlockedResult, IfInsideStartNodes = verdict.Result };

    /// <summary>Resolves and presents one element type's create verdict for a role set.</summary>
    /// <param name="elementTypeKey">The element type to evaluate.</param>
    /// <param name="roleAliases">The role set to resolve with.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The friendly verdict.</returns>
    private async Task<ElementTypeCreateVerdict> ToElementTypeVerdictAsync(
        Guid elementTypeKey,
        IReadOnlyList<string> roleAliases,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
        var permission = await docTypePermissions.ResolveCreateForRolesAsync(
            roleAliases,
            SectionWidePath,
            elementTypeKey,
            // The element-type create verb, NOT the document one: both live in the same store and are
            // told apart only by the verb, so passing the wrong one would resolve document entries.
            AdvancedPermissionsConstants.VerbElementCreateOfType,
            cancellationToken);

        var verdict = await presenter.ToTypeCreateVerdictAsync(
            elementTypeKey,
            permission,
            // Always applicable: there is no parent, so there is no allowed-children check to fail.
            isInAllowedChildren: true,
            cancellationToken);

        return new ElementTypeCreateVerdict(verdict.DocumentType, verdict.Result, verdict.Reasons);
    }

    /// <summary>
    /// Builds the "who can create this element type in the Library" roster across every assignable user
    /// group.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="groups">This call's user groups, every one of which (plus All Users) gets a roster line.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>An <see cref="ElementTypeCreateRoster"/> (focused type) or <see cref="ElementTypeCreateRosterReport"/>.</returns>
    private async Task<object> ElementTypeCreateAllRolesAsync(
        ExplainLibraryAccessArgs args,
        IPermissionPresenter presenter,
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        var candidates = args.ElementTypeKey is { } focused
            ? [focused]
            : elementTypes.GetLibraryElementTypes().Select(ct => ct.Key).ToArray();

        var roleAliases = groups.AliasesWithEveryone;
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var blockedAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var alias in roleAliases)
        {
            displayNames[alias] = await presenter.GetRoleDisplayNameAsync(alias, cancellationToken);

            // A group with no element start node gives no Library access on its own; it is flagged, and
            // still resolved, because members may reach the Library through another group.
            if (await startNodeReach.ForLibraryCreateAsync(null, alias) is not null)
            {
                blockedAliases.Add(alias);
            }
        }

        var rosters = new List<ElementTypeCreateRoster>(candidates.Length);
        foreach (var elementTypeKey in candidates)
        {
            var allowed = new List<string>();
            var denied = new List<string>();
            var blocked = new List<string>();

            foreach (var alias in roleAliases)
            {
                if (blockedAliases.Contains(alias))
                {
                    blocked.Add(displayNames[alias]);
                }

                // Resolve per group with just that group + $everyone, matching the single-group semantics
                // used elsewhere; $everyone alone for the All Users group itself.
                IReadOnlyList<string> roles = alias == AdvancedPermissionsConstants.EveryoneRoleAlias
                    ? [AdvancedPermissionsConstants.EveryoneRoleAlias]
                    : [alias, AdvancedPermissionsConstants.EveryoneRoleAlias];

                var permission = await docTypePermissions.ResolveCreateForRolesAsync(
                    roles,
                    SectionWidePath,
                    elementTypeKey,
                    AdvancedPermissionsConstants.VerbElementCreateOfType,
                    cancellationToken);

                (permission.IsAllowed ? allowed : denied).Add(displayNames[alias]);
            }

            rosters.Add(new ElementTypeCreateRoster(
                presenter.GetContentTypeName(elementTypeKey),
                allowed,
                denied,
                blocked.Count > 0 ? blocked : null,
                blocked.Count > 0 ? StartNodeReach.RosterNote : null));
        }

        return args.ElementTypeKey is not null && rosters.Count == 1
            ? rosters[0]
            : new ElementTypeCreateRosterReport(rosters);
    }

    // ----------------------------------------------------------------------------------------------
    // Shared helpers. Mirror the content tool's, so the two read alike.
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Builds the evaluated node's ancestor chain — root first, parent last — from the path the resolver
    /// already needed. The node itself and the virtual-root sentinel are excluded, so a root-level item
    /// yields an empty chain rather than a parent that does not exist.
    /// </summary>
    /// <param name="nodeKey">The evaluated node, excluded from its own ancestor chain.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="presenter">This call's presenter, which names the ancestors.</param>
    /// <returns>The named ancestor chain, empty when the item sits at the Library root.</returns>
    private static IReadOnlyList<NodeRef> BuildAncestors(Guid nodeKey, IReadOnlyList<Guid> path, IPermissionPresenter presenter) =>
        path
            .Where(k => k != nodeKey && k != AdvancedPermissionsConstants.VirtualRootNodeKey)
            .Select(k => new NodeRef(presenter.GetNodeName(k), k))
            .ToList();

    /// <summary>
    /// Attaches confirmed remediations to a single denied verdict when remediation was requested.
    /// </summary>
    /// <param name="verdict">The friendly verdict produced for the focused permission.</param>
    /// <param name="permission">The raw effective permission backing the verdict.</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="nodeKey">The Library item or folder.</param>
    /// <param name="path">The resolved root-to-node key path.</param>
    /// <param name="roleAliases">The exact role set the verdict used.</param>
    /// <param name="presenter">This call's presenter, bound to the Library.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The verdict, possibly enriched with confirmed remediations.</returns>
    private async Task<AccessVerdict> AttachRemediationAsync(
        AccessVerdict verdict,
        EffectivePermission permission,
        ExplainLibraryAccessArgs args,
        Guid nodeKey,
        IReadOnlyList<Guid> path,
        IReadOnlyList<string> roleAliases,
        IPermissionPresenter presenter,
        CancellationToken cancellationToken)
    {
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
            // The Library domain, so the simulation reads the Library's own entries. Reading the content
            // table here would confirm a fix that changes nothing.
            PermissionDomain.Library,
            cancellationToken);

        if (options.Count == 0)
        {
            return verdict;
        }

        var forAsker = args.Subject == ExplainSubject.CurrentUser;

        var friendly = new List<AccessRemediation>(options.Count);
        foreach (var option in options)
        {
            friendly.Add(await presenter.ToRemediationAsync(option, forAsker, cancellationToken));
        }

        return verdict with { Remediations = friendly };
    }

    /// <summary>
    /// Builds the role set used to resolve a user's permissions: every user group alias the user belongs
    /// to, plus the virtual <c>$everyone</c> role. Returns an empty list when the user cannot be resolved.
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

    /// <summary>Applies the requested response format to a single verdict.</summary>
    /// <param name="verdict">The friendly verdict to format.</param>
    /// <param name="format">The requested response format.</param>
    /// <returns>The formatted verdict.</returns>
    private static AccessVerdict Format(AccessVerdict verdict, ExplainResponseFormat format) =>
        format == ExplainResponseFormat.Detailed || verdict.Reasons.Count <= 1
            ? verdict
            : verdict with { Reasons = [verdict.Reasons[0]] };

    /// <summary>Applies the requested response format to a full explanation.</summary>
    /// <param name="explanation">The friendly explanation to format.</param>
    /// <param name="format">The requested response format.</param>
    /// <returns>The formatted explanation.</returns>
    private static AccessExplanation Format(AccessExplanation explanation, ExplainResponseFormat format) =>
        format == ExplainResponseFormat.Detailed
            ? explanation
            : explanation with { Permissions = explanation.Permissions.Select(v => Format(v, format)).ToList() };
}
