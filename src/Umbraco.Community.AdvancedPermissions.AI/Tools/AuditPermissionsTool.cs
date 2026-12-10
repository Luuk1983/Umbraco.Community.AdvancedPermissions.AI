using System.Globalization;
using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Abstractions.Interfaces;
using Umbraco.Community.AdvancedPermissions.Abstractions.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Tools;

/// <summary>
/// Scans stored permission entries for misconfigurations, conflicts, and risks and reports them in a
/// fully friendly form (role display names, friendly actions, node names, identifier-free messages —
/// never raw aliases/verbs/GUIDs). The slice that is audited is selected by
/// <see cref="AuditPermissionsArgs.Scope"/>:
/// <list type="bullet">
/// <item><description><b>UserGroup</b> — every entry for one user group across the tree, via <see cref="INodePermissionRepository.GetByRoleAsync"/>.</description></item>
/// <item><description><b>Subtree</b> — every entry on a node and its descendant nodes; descendant keys are gathered from <see cref="IEntityService"/> (for the Library, by comparing each node's own path with the root's id) and entries loaded via <see cref="INodePermissionRepository.GetByNodesAsync"/>.</description></item>
/// <item><description><b>All</b> — the whole configuration: every user group's entries (All Users included) via <see cref="INodePermissionRepository.GetByRoleAsync"/>, keeping those on the virtual-root sentinel and on nodes that still exist, checked in one batched entity lookup. A trashed node still exists, so its entries are kept, as the earlier whole-site sweep kept them. The document-types domain keeps the same node set; the section-wide Library element-type domain keeps every entry.</description></item>
/// </list>
/// In every case the entries are handed to the analyzer, the findings are optionally filtered to a
/// minimum severity, and the report is projected through the presenter.
/// <para>
/// The two create-filter domains (<see cref="AuditDomain.DocumentTypes"/>,
/// <see cref="AuditDomain.LibraryElementTypes"/>) take a separate path, because their entries carry a
/// content type as well as a node: they are grouped by content type and analyzed one type at a time, and
/// each finding is stamped with the type it came from. See <c>AnalyzeCreateFilterAsync</c>.
/// </para>
/// </summary>
/// <param name="repository">The content repository used to load stored content-tree permission entries.</param>
/// <param name="elementRepository">The Library repository used to load stored element/folder permission entries.</param>
/// <param name="docTypeRepository">
/// The create-filter repository. Holds BOTH document-type and Library element-type entries in one store,
/// told apart only by the verb, so the element-type audit reads it filtered to
/// <see cref="AdvancedPermissionsConstants.VerbElementCreateOfType"/>.
/// </param>
/// <param name="analyzer">The analyzer that inspects the entries and produces findings.</param>
/// <param name="presenters">Creates the presenter that maps the raw report to friendly labels, once per call.</param>
/// <param name="entityService">
/// The Umbraco entity service: it enumerates the nodes of a subtree, and tells which of the nodes the
/// entries sit on still exist for the whole-configuration audit.
/// </param>
/// <param name="userGroupService">
/// The Umbraco user group service, read once per call into a <see cref="UserGroupDirectory"/>: it names the
/// user groups in the findings, resolves the one the model asks about, and lists every group when reading
/// the whole configuration of any domain. Entries are keyed per user group, and short of paging through
/// every node on the site, the only way to gather them all is to ask for each group's entries in turn.
/// </param>
/// <param name="lookupGuard">Refuses the audit unless the asker has Users-section access, as the base package's audit endpoints do.</param>
/// <param name="startNodeReach">
/// Tells whether a user group has any element start node, for the Library-only check that flags Library
/// entries a group cannot benefit from.
/// </param>
[AITool("uap_audit_permissions", "Audit permissions", ScopeId = "advanced-permissions:read")]
internal sealed class AuditPermissionsTool(
    IAdvancedPermissionRepository repository,
    IElementPermissionRepository elementRepository,
    IDocTypePermissionRepository docTypeRepository,
    IPermissionAuditAnalyzer analyzer,
    IPermissionPresenterFactory presenters,
    IEntityService entityService,
    IUserGroupService userGroupService,
    IPermissionLookupGuard lookupGuard,
    IStartNodeReachResolver startNodeReach)
    : AIToolBase<AuditPermissionsArgs>
{
    /// <summary>The page size used when enumerating descendant document nodes.</summary>
    private const int PageSize = 500;

    /// <summary>
    /// The most node keys sent in one entity lookup. Each key is one SQL parameter, and SQL Server takes at
    /// most 2,100 in a statement; the entity service does not split the multi-type key lookup itself.
    /// </summary>
    private const int LookupChunkSize = 1000;

    /// <summary>The object types a content node can be.</summary>
    private static readonly UmbracoObjectTypes[] ContentObjectTypes = [UmbracoObjectTypes.Document];

    /// <summary>
    /// The object types a Library node can be: an item or a folder. Always read together, through the
    /// multi-type overloads, which (unlike the single-type <c>GetAll</c>) are safe for element containers.
    /// </summary>
    private static readonly UmbracoObjectTypes[] LibraryObjectTypes =
        [UmbracoObjectTypes.Element, UmbracoObjectTypes.ElementContainer];

    /// <summary>
    /// The maximum number of findings returned. Larger sweeps (notably <see cref="AuditScope.All"/>) can
    /// produce many findings; the report is capped to keep the answer readable and truncation is noted.
    /// </summary>
    private const int MaxFindings = 100;

    /// <inheritdoc />
    public override string Description =>
        "Scan stored permission configuration for risks and conflicts. Two checks run in every domain: an " +
        "Allow entry and a Deny entry for the same thing on the same node; and Priority Override entries. " +
        "For `content` and `library` there are two more: a user group able to manage permissions across a node " +
        "and its descendants; and All Users ALLOWED a write permission across the whole tree from the root. For " +
        "`document-types` and `library-element-types` there is one more: All Users DENIED creating a type " +
        "everywhere (an Allow there grants nothing, since a create filter can only narrow; and create filters " +
        "hold no manage-permissions entries, so that check does not apply). " +
        "In the `library` domain one more check runs: a user group with Library Allow entries but no element " +
        "start node, so on its own it gives no Library access and its entries only help members who reach the " +
        "Library through another group — the usual state of every group except Administrators right after an " +
        "upgrade from Umbraco 17 or earlier. " +
        "That is the WHOLE rule set — a clean result means these checks found nothing, not that the " +
        "configuration was verified correct, so do not present it as a broader all-clear, and do not claim a " +
        "check that is not in this list. " +
        "Set `scope`: `user-group` (every entry for one user group — the default, and it requires `userGroup`, its name as shown or its alias), " +
        "`subtree` (everything under a node, requires `nodeKey`), or `all` (the whole configuration, needs nothing else). " +
        "Optionally filter by minimum severity. " +
        "Use for 'audit/review the permissions for the Editors user group' (scope=user-group), 'any risks under /News?' " +
        "(scope=subtree), or 'is anything misconfigured?' / any site-wide question (scope=all — do not leave the " +
        "default in place for these, it will fail without a user group). " +
        "Set `domain` to choose WHICH configuration to scan: `content` (the content tree — the default), " +
        "`library` (the Library tree of reusable items and folders), `document-types` (the Insert Options " +
        "deciding which document types each user group may create where), or `library-element-types` (which " +
        "element types each user group may create in the Library). All four are stored separately, so each " +
        "audit says nothing about the others — when someone asks to audit 'everything', run it once per domain " +
        "and say which ones you covered. `library-element-types` is set once for the whole Library rather than " +
        "per node, so `scope=subtree` is not valid with it; the other three are per node and accept every scope. " +
        "A finding in either create-filter domain names the document type or element type it concerns — always " +
        "relay that, since a group can have entries for many types. " +
        "Needs access to the Users section, like the base package's own viewers. " +
        "Note: `all` is best-effort — it reads every current user group's entries (All Users included), and " +
        "in every per-node domain (`content`, `library`, `document-types`) it keeps those on the Default " +
        "permissions row and on nodes that still exist, including nodes in the recycle bin; entries left behind " +
        "on deleted nodes, or by a user group that has since been deleted, are not included. " +
        "`library-element-types` has no nodes and keeps every entry it reads.";

    /// <inheritdoc />
    protected override async Task<object> ExecuteAsync(AuditPermissionsArgs args, CancellationToken cancellationToken = default)
    {
        if (!lookupGuard.CanInspectOthers())
        {
            return new AccessError(PermissionLookupGuard.AuditRefusal);
        }

        // One read of the user groups for this call: it resolves the group asked about, lists every group
        // for the create-filter sweep, and names the groups in the findings. Never kept between calls — the
        // tool is a singleton, so anything it held would outlive a renamed or added group.
        var groups = await UserGroupDirectory.LoadAsync(userGroupService, cancellationToken);

        if (args.Scope == AuditScope.UserGroup && !string.IsNullOrWhiteSpace(args.UserGroup))
        {
            var match = groups.Resolve(args.UserGroup);
            if (match.Alias is null)
            {
                return new AccessError(match.Error!);
            }

            args = args with { UserGroup = match.Alias };
        }

        // The presenter needs a TREE so finding node names resolve correctly. The document-type filter is
        // keyed on content nodes, and the element-type filter's entries sit at the virtual root, so each
        // create-filter domain presents as the tree it belongs to.
        var tree = args.Domain is AuditDomain.Library or AuditDomain.LibraryElementTypes
            ? PermissionDomain.Library
            : PermissionDomain.Content;

        // The names of the nodes the loaders read anyway, so naming them in the findings needs no lookup.
        // Local to this call, like everything else here.
        var knownNames = new List<(Guid Key, string Name)>();

        var report = IsCreateFilter(args.Domain)
            ? await AnalyzeCreateFilterAsync(args, groups, knownNames, cancellationToken)
            : await AnalyzeNodePermissionsAsync(args, groups, knownNames, cancellationToken);

        if (report.Error is not null)
        {
            return report.Error;
        }

        var filtered = ApplyFilters(report.Report!, args.SeverityMin);
        var presenter = presenters.Create(tree, groups);
        presenter.RememberNames(knownNames);
        return await presenter.ToFriendlyAuditAsync(filtered, cancellationToken);
    }

    /// <summary>
    /// Whether a domain holds create-filter entries, which are keyed on a content type as well as a node
    /// and therefore have to be analyzed per content type.
    /// </summary>
    /// <param name="domain">The audited domain.</param>
    /// <returns><see langword="true"/> for the two create-filter domains.</returns>
    private static bool IsCreateFilter(AuditDomain domain) =>
        domain is AuditDomain.DocumentTypes or AuditDomain.LibraryElementTypes;

    /// <summary>Loads and analyzes a node-permission domain (content or Library).</summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="groups">This call's user groups, whose entries are all read for a whole-configuration audit.</param>
    /// <param name="knownNames">Collects the names of the nodes read along the way, for the presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The raw report, or an error describing a missing argument.</returns>
    private async Task<(AuditReport? Report, AccessError? Error)> AnalyzeNodePermissionsAsync(
        AuditPermissionsArgs args,
        UserGroupDirectory groups,
        ICollection<(Guid Key, string Name)> knownNames,
        CancellationToken cancellationToken)
    {
        var entriesResult = await LoadEntriesAsync(args, groups, knownNames, cancellationToken);
        if (entriesResult.Error is not null)
        {
            return (null, entriesResult.Error);
        }

        var report = analyzer.Analyze(entriesResult.Entries!, args.Domain);
        if (args.Domain != AuditDomain.Library)
        {
            return (report, null);
        }

        var startNodeFindings = await FindGroupsWithoutLibraryStartNodeAsync(entriesResult.Entries!);
        return (startNodeFindings.Count == 0 ? report : report with { Findings = [.. report.Findings, .. startNodeFindings] }, null);
    }

    /// <summary>
    /// Finds the user groups that hold Library Allow entries but have no element start node at all. Umbraco
    /// checks element start nodes before any Library permission, so those entries grant nothing until the
    /// group is given an element start node — the state of every group except Administrators right after an
    /// upgrade from Umbraco 17 or earlier. The All Users group has no start nodes of its own and is never checked.
    /// </summary>
    /// <param name="entries">The Library entries being audited.</param>
    /// <returns>One finding per affected user group.</returns>
    private async Task<IReadOnlyList<AuditFinding>> FindGroupsWithoutLibraryStartNodeAsync(IReadOnlyList<AdvancedPermissionEntry> entries)
    {
        var findings = new List<AuditFinding>();
        var aliases = entries
            .Where(e => e.State == PermissionState.Allow
                && !string.Equals(e.RoleAlias, AdvancedPermissionsConstants.EveryoneRoleAlias, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.RoleAlias)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var alias in aliases)
        {
            if (await startNodeReach.ForLibraryCreateAsync(null, alias) is not null)
            {
                findings.Add(new AuditFinding(
                    "library-no-start-node",
                    AuditSeverity.Warning,
                    $"User group '{alias}' has Library Allow entries but no element start node.",
                    RoleAlias: alias));
            }
        }

        return findings;
    }

    /// <summary>
    /// Loads the stored entries to audit for the requested scope, or returns a friendly error when a
    /// required argument for that scope is missing.
    /// </summary>
    /// <param name="args">The tool arguments.</param>
    /// <param name="groups">This call's user groups, whose entries are all read for a whole-configuration audit.</param>
    /// <param name="knownNames">Collects the names of the nodes read along the way, for the presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The loaded entries, or an <see cref="AccessError"/> describing the missing argument.</returns>
    private async Task<(IReadOnlyList<AdvancedPermissionEntry>? Entries, AccessError? Error)> LoadEntriesAsync(
        AuditPermissionsArgs args,
        UserGroupDirectory groups,
        ICollection<(Guid Key, string Name)> knownNames,
        CancellationToken cancellationToken)
    {
        var library = args.Domain == AuditDomain.Library;
        var source = library
            ? elementRepository
            : (INodePermissionRepository)repository;

        switch (args.Scope)
        {
            case AuditScope.UserGroup:
                if (string.IsNullOrWhiteSpace(args.UserGroup))
                {
                    return (null, new AccessError("A userGroup is required when auditing a single user group — or set scope to 'all' to audit the whole configuration."));
                }

                return (await source.GetByRoleAsync(args.UserGroup, cancellationToken), null);

            case AuditScope.Subtree:
                if (args.NodeKey is null)
                {
                    return (null, new AccessError("A nodeKey is required when auditing a subtree."));
                }

                var subtreeKeys = library
                    ? GatherLibrarySubtreeKeys(args.NodeKey.Value, knownNames)
                    : GatherSubtreeKeys(args.NodeKey.Value, knownNames);
                return (await source.GetByNodesAsync(subtreeKeys, cancellationToken), null);

            case AuditScope.All:
                // Every group's entries, then only those on a node that still exists (or on the Default
                // permissions row). The cost follows the configuration, not the size of the site.
                var stored = new List<AdvancedPermissionEntry>();
                foreach (var alias in groups.AliasesWithEveryone)
                {
                    stored.AddRange(await source.GetByRoleAsync(alias, cancellationToken));
                }

                var existing = FindExistingNodes(
                    stored.Select(e => e.NodeKey), library ? LibraryObjectTypes : ContentObjectTypes, knownNames);
                return (stored.Where(e => IsKept(e.NodeKey, existing)).ToList(), null);

            default:
                return (null, new AccessError("Unknown audit scope."));
        }
    }

    /// <summary>
    /// Loads and analyzes a create-filter domain, one content type at a time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Create-filter entries are keyed on (node, user group, <b>content type</b>, verb), and the analyzer
    /// reasons over (node, user group, verb). Two <i>different</i> content types with an Allow and a Deny
    /// at the same node for the same group therefore share every key the analyzer looks at, without being
    /// in conflict at all — analyzing them together would invent a conflict. So the entries are grouped by
    /// content type, each group is analyzed on its own, and every resulting finding is stamped with the
    /// content type it came from before the reports are merged.
    /// </para>
    /// <para>
    /// Both create-filter domains share one store and are told apart only by the verb, so the wrong verb
    /// here would silently audit the other domain's entries.
    /// </para>
    /// </remarks>
    /// <param name="args">The tool arguments.</param>
    /// <param name="groups">This call's user groups, whose entries are all read for a whole-configuration sweep.</param>
    /// <param name="knownNames">Collects the names of the nodes read along the way, for the presenter.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>The merged raw report, or an error describing an unusable scope or missing argument.</returns>
    private async Task<(AuditReport? Report, AccessError? Error)> AnalyzeCreateFilterAsync(
        AuditPermissionsArgs args,
        UserGroupDirectory groups,
        ICollection<(Guid Key, string Name)> knownNames,
        CancellationToken cancellationToken)
    {
        var verb = args.Domain == AuditDomain.LibraryElementTypes
            ? AdvancedPermissionsConstants.VerbElementCreateOfType
            : AdvancedPermissionsConstants.VerbCreateOfType;

        // Library element types are one decision for the whole Library, so there is no subtree to audit.
        // Document-type Insert Options ARE per node, so subtree is perfectly valid there.
        if (args.Scope == AuditScope.Subtree && args.Domain == AuditDomain.LibraryElementTypes)
        {
            return (null, new AccessError(
                "Library element-type permissions are set once for the whole Library, not per node, so there is no subtree to audit. Use scope 'user-group' or 'all' instead."));
        }

        if (args.Scope == AuditScope.UserGroup && string.IsNullOrWhiteSpace(args.UserGroup))
        {
            return (null, new AccessError("A userGroup is required when auditing a single user group — or set scope to 'all' to audit the whole configuration."));
        }

        if (args.Scope == AuditScope.Subtree && args.NodeKey is null)
        {
            return (null, new AccessError("A nodeKey is required when auditing a subtree."));
        }

        var stored = args.Scope == AuditScope.UserGroup
            ? await docTypeRepository.GetByRoleAsync(args.UserGroup!, cancellationToken)
            : await LoadCreateFilterEntriesForEveryRoleAsync(groups, cancellationToken);

        IEnumerable<DocTypePermissionEntry> relevant =
            stored.Where(e => string.Equals(e.Verb, verb, StringComparison.Ordinal)).ToList();

        if (args.Scope == AuditScope.Subtree)
        {
            var subtreeKeys = GatherSubtreeKeys(args.NodeKey!.Value, knownNames).ToHashSet();
            relevant = relevant.Where(e => subtreeKeys.Contains(e.NodeKey));
        }
        else if (args.Scope == AuditScope.All && args.Domain == AuditDomain.DocumentTypes)
        {
            // The same node set as the content audit: the store has no by-node read, so every group's
            // entries are read and those left behind on deleted nodes dropped here. They no longer decide
            // anything, and a finding on one points at a node nobody can find. The Library element-type
            // filter is section-wide (its entries sit at the virtual root), so it has no nodes to drop.
            var existing = FindExistingNodes(relevant.Select(e => e.NodeKey), ContentObjectTypes, knownNames);
            relevant = relevant.Where(e => IsKept(e.NodeKey, existing));
        }

        var findings = new List<AuditFinding>();
        var analyzed = 0;

        foreach (var group in relevant.GroupBy(e => e.ContentTypeKey))
        {
            // Projected onto the shared entry shape the analyzer works on. That shape has no room for a
            // content type, so it is re-attached to the findings below — which is exactly why the
            // grouping has to happen out here rather than inside the analyzer.
            var projected = group
                .Select(e => new AdvancedPermissionEntry(
                    e.Id, e.NodeKey, e.RoleAlias, e.Verb, e.State, e.Scope, e.IsPriorityOverride))
                .ToList();

            var report = analyzer.Analyze(projected, args.Domain);
            analyzed += report.EntriesAnalyzed;
            findings.AddRange(report.Findings.Select(f => f with { ContentTypeKey = group.Key }));
        }

        var ordered = findings.OrderByDescending(f => f.Severity).ToList();
        return (new AuditReport(ordered, analyzed), null);
    }

    /// <summary>
    /// Loads every stored create-filter entry by asking for each user group's entries in turn.
    /// </summary>
    /// <remarks>
    /// The repository exposes no "everything" read, and the obvious shortcut — discovering which content
    /// types exist from the All Users entries and then loading those — is <b>incomplete</b>: a content
    /// type configured only for a named group has no All Users entry and would be missed entirely. In a
    /// report an administrator reads as a risk assessment a silent under-report is the worst failure
    /// mode, so this enumerates the groups instead. Each entry belongs to exactly one group, so the union
    /// needs no de-duplication, and the call count is bounded by the number of user groups.
    /// </remarks>
    /// <param name="groups">This call's user groups; All Users and every group are read in turn.</param>
    /// <param name="cancellationToken">Token to support cancellation.</param>
    /// <returns>Every stored create-filter entry, across all groups, nodes and content types.</returns>
    private async Task<IReadOnlyList<DocTypePermissionEntry>> LoadCreateFilterEntriesForEveryRoleAsync(
        UserGroupDirectory groups,
        CancellationToken cancellationToken)
    {
        var all = new List<DocTypePermissionEntry>();

        foreach (var alias in groups.AliasesWithEveryone)
        {
            all.AddRange(await docTypeRepository.GetByRoleAsync(alias, cancellationToken));
        }

        return all;
    }

    /// <summary>
    /// Which of the given nodes still exist, read in batches of <see cref="LookupChunkSize"/> keys. The
    /// virtual root is not a node and is never looked up; the caller keeps its entries regardless.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This keeps exactly the node set the old whole-site sweep kept. That sweep read Umbraco's
    /// "descendants of root", which includes the recycle bin by default, so a <b>trashed</b> node counts as
    /// existing here too, and a key lookup finds trashed nodes just as it finds live ones. Only a node that
    /// is gone altogether, or is not of the domain's object types, is dropped.
    /// </para>
    /// <para>
    /// An empty key list is never sent: the entity service reads an empty list as "every entity of the type".
    /// </para>
    /// </remarks>
    /// <param name="nodeKeys">The node keys the entries sit on; repeats and the virtual root are fine.</param>
    /// <param name="objectTypes">The domain's object types, read through the multi-type overload.</param>
    /// <param name="knownNames">Collects the names of the nodes found, for the presenter.</param>
    /// <returns>The keys of the nodes that exist.</returns>
    private HashSet<Guid> FindExistingNodes(
        IEnumerable<Guid> nodeKeys,
        UmbracoObjectTypes[] objectTypes,
        ICollection<(Guid Key, string Name)> knownNames)
    {
        var distinct = nodeKeys
            .Where(k => k != AdvancedPermissionsConstants.VirtualRootNodeKey)
            .Distinct()
            .ToArray();

        var existing = new HashSet<Guid>();
        foreach (var chunk in distinct.Chunk(LookupChunkSize))
        {
            foreach (var entity in entityService.GetAll(objectTypes, chunk))
            {
                existing.Add(entity.Key);
                knownNames.Add((entity.Key, entity.Name ?? string.Empty));
            }
        }

        return existing;
    }

    /// <summary>Whether a whole-configuration audit keeps an entry on the given node.</summary>
    /// <param name="nodeKey">The entry's node.</param>
    /// <param name="existing">The nodes that exist, from <see cref="FindExistingNodes"/>.</param>
    /// <returns><see langword="true"/> for the Default permissions row and for a node that exists.</returns>
    private static bool IsKept(Guid nodeKey, HashSet<Guid> existing) =>
        nodeKey == AdvancedPermissionsConstants.VirtualRootNodeKey || existing.Contains(nodeKey);

    /// <summary>
    /// Gathers a Library node plus every item and folder under it, at any depth, so a Library subtree audit
    /// covers the whole branch.
    /// </summary>
    /// <remarks>
    /// A node is under the root when the root's id is one of the segments of the node's own materialised
    /// path, which the sweep returns with every node. Whole segments are compared, so a node with id
    /// <c>100</c> is never taken for one under node <c>10</c>. This used to rebuild every node's
    /// root-to-node path (two to three queries per node in the Library); the answer is the same.
    /// </remarks>
    /// <param name="nodeKey">The root of the Library subtree to audit.</param>
    /// <param name="knownNames">Collects the names of the nodes read, for the presenter.</param>
    /// <returns>The node key followed by every Library key under it.</returns>
    private IReadOnlyList<Guid> GatherLibrarySubtreeKeys(Guid nodeKey, ICollection<(Guid Key, string Name)> knownNames)
    {
        var keys = new List<Guid> { nodeKey };

        // One lookup for the root's id, through the multi-type overload since it may be an item or a folder.
        // A key that is not in the Library has no id, so nothing is under it, as before.
        if (entityService.GetAllPaths(LibraryObjectTypes, nodeKey).FirstOrDefault() is not { } root)
        {
            return keys;
        }

        var rootSegment = root.Id.ToString(CultureInfo.InvariantCulture);

        // Items and folders are separate object types, so both are swept. A folder key is meaningful in
        // its own right here: folders carry permission entries just as items do.
        foreach (var objectType in LibraryObjectTypes)
        {
            var pageIndex = 0L;
            long total;
            do
            {
                var page = entityService
                    .GetPagedDescendants(objectType, pageIndex, PageSize, out total)
                    .ToList();

                foreach (var entity in page.Where(e => (e.Path ?? string.Empty).Split(',').Contains(rootSegment)))
                {
                    keys.Add(entity.Key);
                    knownNames.Add((entity.Key, entity.Name ?? string.Empty));
                }

                pageIndex++;
            }
            while (pageIndex * PageSize < total);
        }

        return keys;
    }

    /// <summary>
    /// Gathers the node itself plus every descendant document node key, so the subtree audit covers the
    /// whole branch rooted at the node.
    /// </summary>
    /// <param name="nodeKey">The root of the subtree to audit.</param>
    /// <param name="knownNames">Collects the names of the nodes read, for the presenter.</param>
    /// <returns>The node key followed by all descendant document keys.</returns>
    private IReadOnlyList<Guid> GatherSubtreeKeys(Guid nodeKey, ICollection<(Guid Key, string Name)> knownNames)
    {
        var keys = new List<Guid> { nodeKey };
        foreach (var entity in EnumerateDescendants(nodeKey))
        {
            keys.Add(entity.Key);
            knownNames.Add((entity.Key, entity.Name ?? string.Empty));
        }

        return keys;
    }

    /// <summary>
    /// Enumerates all descendant document nodes of the given node, paging through the entity service
    /// until every descendant has been collected. The node is resolved to its integer id first so the
    /// unambiguous id-based descendants overload can be used.
    /// </summary>
    /// <param name="nodeKey">The node whose descendants to enumerate.</param>
    /// <returns>The descendant documents.</returns>
    private IEnumerable<IEntitySlim> EnumerateDescendants(Guid nodeKey)
    {
        var idAttempt = entityService.GetId(nodeKey, UmbracoObjectTypes.Document);
        if (!idAttempt.Success)
        {
            return [];
        }

        return EnumerateDescendants(idAttempt.Result);
    }

    /// <summary>
    /// Enumerates all descendant document nodes of the node with the given integer id, paging through
    /// the entity service until every descendant has been collected.
    /// </summary>
    /// <param name="nodeId">The integer id of the node whose descendants to enumerate.</param>
    /// <returns>The descendant documents.</returns>
    private IEnumerable<IEntitySlim> EnumerateDescendants(int nodeId)
    {
        var pageIndex = 0L;
        long total;
        do
        {
            var page = entityService
                .GetPagedDescendants(nodeId, UmbracoObjectTypes.Document, pageIndex, PageSize, out total)
                .ToList();

            foreach (var entity in page)
            {
                yield return entity;
            }

            pageIndex++;
        }
        while (pageIndex * PageSize < total);
    }

    /// <summary>
    /// Applies the optional minimum-severity filter and caps the number of findings, recording how many
    /// entries were analyzed (unchanged) so the friendly report still reports the true inspected count.
    /// </summary>
    /// <param name="report">The raw analyzer report.</param>
    /// <param name="severityMin">The optional minimum severity; <see langword="null"/> keeps all findings.</param>
    /// <returns>A report whose findings honour the severity filter and the findings cap.</returns>
    private static AuditReport ApplyFilters(AuditReport report, AuditSeverity? severityMin)
    {
        IEnumerable<AuditFinding> findings = report.Findings;

        if (severityMin is { } min)
        {
            findings = findings.Where(f => f.Severity >= min);
        }

        var capped = findings.Take(MaxFindings).ToList();
        return report with { Findings = capped };
    }
}
