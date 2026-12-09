using NSubstitute;
using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Persistence.Querying;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.AI.Tools;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Abstractions.Interfaces;
using Umbraco.Community.AdvancedPermissions.Abstractions.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Pins WHICH entries the whole-configuration and Library subtree audits look at, so the loader can be
/// rewritten for cost without changing the answer.
/// </summary>
/// <remarks>
/// <para>
/// These tests run against a small fake site rather than against call shapes: the entity service and the
/// three permission stores answer every read the way Umbraco and the base package would, so the same test
/// passes whichever reads the audit chooses to make. They were written, and passed, against the old
/// loader (which paged through every document or element on the site) before it was replaced.
/// </para>
/// <para>
/// What the old loader kept, and these tests therefore hold: entries on live nodes, entries on the
/// virtual root (the Default permissions row), and entries on <b>trashed</b> nodes — Umbraco's
/// "descendants of root" read includes the recycle bin by default (<c>includeTrashed = true</c>). It
/// dropped entries on nodes that no longer exist. The section-wide Library element-type filter keeps every
/// entry.
/// </para>
/// </remarks>
public sealed class AuditNodeSetTests
{
    /// <summary>The fake site the entity service answers from.</summary>
    private readonly List<FakeNode> _site = [];

    /// <summary>The content store.</summary>
    private readonly List<AdvancedPermissionEntry> _contentEntries = [];

    /// <summary>The Library store.</summary>
    private readonly List<AdvancedPermissionEntry> _libraryEntries = [];

    /// <summary>The create-filter store.</summary>
    private readonly List<DocTypePermissionEntry> _createEntries = [];

    /// <summary>The node keys of every entry the analyzer was handed.</summary>
    private readonly List<Guid> _analyzedNodes = [];

    /// <summary>The mocked content repository, answering from <see cref="_contentEntries"/>.</summary>
    private readonly IAdvancedPermissionRepository _repository = Substitute.For<IAdvancedPermissionRepository>();

    /// <summary>The mocked Library repository, answering from <see cref="_libraryEntries"/>.</summary>
    private readonly IElementPermissionRepository _elementRepository = Substitute.For<IElementPermissionRepository>();

    /// <summary>The mocked create-filter repository, answering from <see cref="_createEntries"/>.</summary>
    private readonly IDocTypePermissionRepository _docTypeRepository = Substitute.For<IDocTypePermissionRepository>();

    /// <summary>The mocked entity service, answering from <see cref="_site"/>.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The mocked user group service: Editors and Writers.</summary>
    private readonly IUserGroupService _userGroupService = Substitute.For<IUserGroupService>();

    /// <summary>An analyzer that records what it was handed and finds nothing.</summary>
    private readonly IPermissionAuditAnalyzer _analyzer = Substitute.For<IPermissionAuditAnalyzer>();

    /// <summary>Wires every mock to the fake site and stores.</summary>
    public AuditNodeSetTests()
    {
        IUserGroup[] groups = [Group("editors", "Editors"), Group("writers", "Writers")];
        _userGroupService.GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(groups.Length, groups));

        WireStore(_repository, _contentEntries);
        WireStore(_elementRepository, _libraryEntries);
        _docTypeRepository.GetByRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => _createEntries.Where(e => e.RoleAlias == c.ArgAt<string>(0)).ToList());

        _analyzer.Analyze(Arg.Any<IReadOnlyList<AdvancedPermissionEntry>>(), Arg.Any<AuditDomain>())
            .Returns(c =>
            {
                var entries = c.ArgAt<IReadOnlyList<AdvancedPermissionEntry>>(0);
                _analyzedNodes.AddRange(entries.Select(e => e.NodeKey));
                return new AuditReport([], entries.Count);
            });

        WireSite();
    }

    /// <summary>A node of the fake site.</summary>
    /// <param name="Key">Its key.</param>
    /// <param name="Id">Its id.</param>
    /// <param name="Type">Its object type.</param>
    /// <param name="Path">Its materialised path.</param>
    /// <param name="Trashed">Whether it is in the recycle bin.</param>
    private sealed record FakeNode(Guid Key, int Id, UmbracoObjectTypes Type, string Path, bool Trashed = false);

    /// <summary>Adds a node to the fake site.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="type">Its object type.</param>
    /// <param name="path">Its materialised path.</param>
    /// <param name="trashed">Whether it is in the recycle bin.</param>
    /// <returns>Its key.</returns>
    private Guid Node(int id, UmbracoObjectTypes type, string path, bool trashed = false)
    {
        var key = Guid.NewGuid();
        _site.Add(new FakeNode(key, id, type, path, trashed));
        return key;
    }

    /// <summary>Builds a user group.</summary>
    /// <param name="alias">The alias.</param>
    /// <param name="name">The name.</param>
    /// <returns>The group.</returns>
    private static IUserGroup Group(string alias, string name)
    {
        var group = Substitute.For<IUserGroup>();
        group.Alias.Returns(alias);
        group.Name.Returns(name);
        return group;
    }

    /// <summary>Answers a node store's by-role and by-nodes reads from a list.</summary>
    /// <param name="repository">The store.</param>
    /// <param name="entries">Its entries.</param>
    private static void WireStore(INodePermissionRepository repository, List<AdvancedPermissionEntry> entries)
    {
        repository.GetByRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => entries.Where(e => e.RoleAlias == c.ArgAt<string>(0)).ToList());
        repository.GetByNodesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                var keys = c.ArgAt<IEnumerable<Guid>>(0).ToHashSet();
                return entries.Where(e => keys.Contains(e.NodeKey)).ToList();
            });
    }

    /// <summary>Turns a fake node into the slim entity Umbraco would return.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The entity.</returns>
    private static IEntitySlim ToEntity(FakeNode node)
    {
        var entity = Substitute.For<IEntitySlim>();
        entity.Key.Returns(node.Key);
        entity.Id.Returns(node.Id);
        entity.Path.Returns(node.Path);
        entity.Trashed.Returns(node.Trashed);
        entity.Name.Returns($"Node {node.Id}");
        return entity;
    }

    /// <summary>
    /// Answers every entity-service read the audit could make from <see cref="_site"/>, as Umbraco does:
    /// the root descendants read includes trashed nodes unless told otherwise, and a key or id lookup with
    /// an empty list returns everything of the type.
    /// </summary>
    private void WireSite()
    {
        _entityService
            .GetPagedDescendants(
                Arg.Any<UmbracoObjectTypes>(), Arg.Any<long>(), Arg.Any<int>(), out Arg.Any<long>(),
                Arg.Any<IQuery<IUmbracoEntity>?>(), Arg.Any<Ordering?>(), Arg.Any<bool>())
            .Returns(c =>
            {
                var matching = _site
                    .Where(n => n.Type == c.ArgAt<UmbracoObjectTypes>(0) && (c.ArgAt<bool>(6) || !n.Trashed))
                    .ToList();
                c[3] = (long)matching.Count;
                return matching
                    .Skip((int)(c.ArgAt<long>(1) * c.ArgAt<int>(2)))
                    .Take(c.ArgAt<int>(2))
                    .Select(ToEntity)
                    .ToList();
            });

        _entityService.GetAll(Arg.Any<IEnumerable<UmbracoObjectTypes>>(), Arg.Any<Guid[]>())
            .Returns(c => ByKeys(c.ArgAt<IEnumerable<UmbracoObjectTypes>>(0), c.ArgAt<Guid[]>(1)));
        _entityService.GetAll(Arg.Any<UmbracoObjectTypes>(), Arg.Any<Guid[]>())
            .Returns(c => ByKeys([c.ArgAt<UmbracoObjectTypes>(0)], c.ArgAt<Guid[]>(1)));
        _entityService.GetAll(Arg.Any<IEnumerable<UmbracoObjectTypes>>(), Arg.Any<int[]>())
            .Returns(c =>
            {
                var types = c.ArgAt<IEnumerable<UmbracoObjectTypes>>(0).ToHashSet();
                var ids = c.ArgAt<int[]>(1);
                return _site.Where(n => types.Contains(n.Type) && (ids.Length == 0 || ids.Contains(n.Id))).Select(ToEntity).ToList();
            });

        _entityService.GetAllPaths(Arg.Any<UmbracoObjectTypes>(), Arg.Any<Guid[]>())
            .Returns(c => PathsByKeys([c.ArgAt<UmbracoObjectTypes>(0)], c.ArgAt<Guid[]>(1)));
        _entityService.GetAllPaths(Arg.Any<IEnumerable<UmbracoObjectTypes>>(), Arg.Any<Guid[]>())
            .Returns(c => PathsByKeys(c.ArgAt<IEnumerable<UmbracoObjectTypes>>(0), c.ArgAt<Guid[]>(1)));
    }

    /// <summary>The site's entities of the given types with the given keys; every one of them for no keys.</summary>
    /// <param name="types">The object types.</param>
    /// <param name="keys">The keys.</param>
    /// <returns>The entities.</returns>
    private List<IEntitySlim> ByKeys(IEnumerable<UmbracoObjectTypes> types, Guid[] keys)
    {
        var typeSet = types.ToHashSet();
        return _site.Where(n => typeSet.Contains(n.Type) && (keys.Length == 0 || keys.Contains(n.Key))).Select(ToEntity).ToList();
    }

    /// <summary>The paths of the site's nodes of the given types with the given keys.</summary>
    /// <param name="types">The object types.</param>
    /// <param name="keys">The keys.</param>
    /// <returns>The paths.</returns>
    private List<TreeEntityPath> PathsByKeys(IEnumerable<UmbracoObjectTypes> types, Guid[] keys)
    {
        var typeSet = types.ToHashSet();
        return _site
            .Where(n => typeSet.Contains(n.Type) && (keys.Length == 0 || keys.Contains(n.Key)))
            .Select(n => new TreeEntityPath { Id = n.Id, Key = n.Key, Path = n.Path })
            .ToList();
    }

    /// <summary>Builds a node-permission entry.</summary>
    /// <param name="node">The node.</param>
    /// <param name="role">The user group alias.</param>
    /// <param name="verb">The verb.</param>
    /// <returns>The entry.</returns>
    private static AdvancedPermissionEntry Entry(Guid node, string role, string verb) =>
        new(Guid.NewGuid(), node, role, verb, PermissionState.Allow, PermissionScope.ThisNodeOnly);

    /// <summary>Builds a create-filter entry.</summary>
    /// <param name="node">The node.</param>
    /// <param name="role">The user group alias.</param>
    /// <param name="verb">The create verb.</param>
    /// <returns>The entry.</returns>
    private static DocTypePermissionEntry CreateEntry(Guid node, string role, string verb) =>
        new(Guid.NewGuid(), node, Guid.NewGuid(), role, verb, PermissionState.Allow, PermissionScope.ThisNodeOnly, false);

    /// <summary>Runs the audit with a real presenter and a nobody-is-blocked start-node resolver.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The report.</returns>
    private async Task<FriendlyAuditReport> RunAsync(AuditPermissionsArgs args)
    {
        var tool = new AuditPermissionsTool(
            _repository,
            _elementRepository,
            _docTypeRepository,
            _analyzer,
            new PermissionPresenterFactory(_entityService, Substitute.For<IContentTypeService>()),
            _entityService,
            _userGroupService,
            TestGuards.AllowAll(),
            TestGuards.NeverBlocked());

        return Assert.IsType<FriendlyAuditReport>(await ((IAITool)tool).ExecuteAsync(args, CancellationToken.None));
    }

    // ---- content ------------------------------------------------------------------------------

    /// <summary>An entry left on a node that no longer exists is not audited.</summary>
    [Fact]
    public async Task AuditAll_Content_DropsEntryOnDeletedNode()
    {
        var live = Node(1100, UmbracoObjectTypes.Document, "-1,1100");
        var deleted = Guid.NewGuid();
        _contentEntries.Add(Entry(live, "editors", AdvancedPermissionsConstants.VerbDelete));
        _contentEntries.Add(Entry(deleted, "writers", AdvancedPermissionsConstants.VerbDelete));

        var report = await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Content));

        Assert.Equal([live], _analyzedNodes);
        Assert.Equal(1, report.EntriesAnalyzed);
    }

    /// <summary>The Default permissions row is not a node, and is always audited.</summary>
    [Fact]
    public async Task AuditAll_Content_KeepsVirtualRootEntry()
    {
        _contentEntries.Add(Entry(AdvancedPermissionsConstants.VirtualRootNodeKey, AdvancedPermissionsConstants.EveryoneRoleAlias, AdvancedPermissionsConstants.VerbRead));
        _contentEntries.Add(Entry(AdvancedPermissionsConstants.VirtualRootNodeKey, "editors", AdvancedPermissionsConstants.VerbDelete));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Content));

        Assert.Equal(2, _analyzedNodes.Count(k => k == AdvancedPermissionsConstants.VirtualRootNodeKey));
    }

    /// <summary>
    /// A node in the recycle bin still exists, and the old sweep included it (Umbraco's root descendants
    /// read includes trashed nodes by default), so its entries are audited.
    /// </summary>
    [Fact]
    public async Task AuditAll_Content_TrashedNodeEntry_IsKept()
    {
        var trashed = Node(1200, UmbracoObjectTypes.Document, "-1,-20,1200", trashed: true);
        _contentEntries.Add(Entry(trashed, "editors", AdvancedPermissionsConstants.VerbDelete));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Content));

        Assert.Equal([trashed], _analyzedNodes);
    }

    // ---- Library ------------------------------------------------------------------------------

    /// <summary>An entry left on a Library node that no longer exists is not audited; items and folders are.</summary>
    [Fact]
    public async Task AuditAll_Library_DropsEntryOnDeletedNode()
    {
        var folder = Node(2100, UmbracoObjectTypes.ElementContainer, "-1,2100");
        var item = Node(2101, UmbracoObjectTypes.Element, "-1,2100,2101");
        var deleted = Guid.NewGuid();
        _libraryEntries.Add(Entry(folder, "editors", AdvancedPermissionsConstants.VerbElementDelete));
        _libraryEntries.Add(Entry(item, "writers", AdvancedPermissionsConstants.VerbElementDelete));
        _libraryEntries.Add(Entry(deleted, "writers", AdvancedPermissionsConstants.VerbElementDelete));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Library));

        Assert.Equal(new[] { folder, item }.Order(), _analyzedNodes.Order());
    }

    /// <summary>The Library's Default permissions row is always audited.</summary>
    [Fact]
    public async Task AuditAll_Library_KeepsVirtualRootEntry()
    {
        _libraryEntries.Add(Entry(AdvancedPermissionsConstants.VirtualRootNodeKey, AdvancedPermissionsConstants.EveryoneRoleAlias, AdvancedPermissionsConstants.VerbElementRead));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Library));

        Assert.Equal([AdvancedPermissionsConstants.VirtualRootNodeKey], _analyzedNodes);
    }

    /// <summary>A trashed Library item is still swept, as the old loader did.</summary>
    [Fact]
    public async Task AuditAll_Library_TrashedNodeEntry_IsKept()
    {
        var trashed = Node(2200, UmbracoObjectTypes.Element, "-1,-22,2200", trashed: true);
        _libraryEntries.Add(Entry(trashed, "editors", AdvancedPermissionsConstants.VerbElementDelete));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Library));

        Assert.Equal([trashed], _analyzedNodes);
    }

    // ---- document types -----------------------------------------------------------------------

    /// <summary>An Insert Options entry left on a deleted node is not audited.</summary>
    [Fact]
    public async Task AuditAll_DocumentTypes_DropsEntryOnDeletedNode()
    {
        var live = Node(3100, UmbracoObjectTypes.Document, "-1,3100");
        _createEntries.Add(CreateEntry(live, "editors", AdvancedPermissionsConstants.VerbCreateOfType));
        _createEntries.Add(CreateEntry(Guid.NewGuid(), "writers", AdvancedPermissionsConstants.VerbCreateOfType));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.DocumentTypes));

        Assert.Equal([live], _analyzedNodes);
    }

    /// <summary>Insert Options on the Default permissions row are always audited.</summary>
    [Fact]
    public async Task AuditAll_DocumentTypes_KeepsVirtualRootEntry()
    {
        _createEntries.Add(CreateEntry(AdvancedPermissionsConstants.VirtualRootNodeKey, AdvancedPermissionsConstants.EveryoneRoleAlias, AdvancedPermissionsConstants.VerbCreateOfType));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.DocumentTypes));

        Assert.Equal([AdvancedPermissionsConstants.VirtualRootNodeKey], _analyzedNodes);
    }

    /// <summary>Insert Options on a trashed node are audited, as the old sweep did.</summary>
    [Fact]
    public async Task AuditAll_DocumentTypes_TrashedNodeEntry_IsKept()
    {
        var trashed = Node(3200, UmbracoObjectTypes.Document, "-1,-20,3200", trashed: true);
        _createEntries.Add(CreateEntry(trashed, "editors", AdvancedPermissionsConstants.VerbCreateOfType));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.DocumentTypes));

        Assert.Equal([trashed], _analyzedNodes);
    }

    /// <summary>
    /// The section-wide Library element-type filter has no nodes to drop: every entry is audited, wherever
    /// it is stored.
    /// </summary>
    [Fact]
    public async Task AuditAll_LibraryElementTypes_KeepsEveryEntry()
    {
        var elsewhere = Guid.NewGuid();
        _createEntries.Add(CreateEntry(AdvancedPermissionsConstants.VirtualRootNodeKey, "editors", AdvancedPermissionsConstants.VerbElementCreateOfType));
        _createEntries.Add(CreateEntry(elsewhere, "writers", AdvancedPermissionsConstants.VerbElementCreateOfType));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.LibraryElementTypes));

        Assert.Equal(new[] { AdvancedPermissionsConstants.VirtualRootNodeKey, elsewhere }.Order(), _analyzedNodes.Order());
    }

    // ---- Library subtree ----------------------------------------------------------------------

    /// <summary>
    /// A Library subtree audit covers the root, and every item and folder whose path runs through it, at
    /// any depth — and nothing else, including a node whose id merely starts with the root's id.
    /// </summary>
    [Fact]
    public async Task AuditSubtree_Library_KeepsOnlyNodesUnderRoot()
    {
        var root = Node(10, UmbracoObjectTypes.ElementContainer, "-1,10");
        var child = Node(11, UmbracoObjectTypes.Element, "-1,10,11");
        var subFolder = Node(12, UmbracoObjectTypes.ElementContainer, "-1,10,12");
        var grandChild = Node(13, UmbracoObjectTypes.Element, "-1,10,12,13");
        var outside = Node(20, UmbracoObjectTypes.Element, "-1,20");
        var lookalike = Node(100, UmbracoObjectTypes.ElementContainer, "-1,100");
        var underLookalike = Node(101, UmbracoObjectTypes.Element, "-1,100,101");
        foreach (var node in new[] { root, child, subFolder, grandChild, outside, lookalike, underLookalike })
        {
            _libraryEntries.Add(Entry(node, "editors", AdvancedPermissionsConstants.VerbElementDelete));
        }

        _libraryEntries.Add(Entry(AdvancedPermissionsConstants.VirtualRootNodeKey, "editors", AdvancedPermissionsConstants.VerbElementDelete));

        await RunAsync(new AuditPermissionsArgs(AuditScope.Subtree, NodeKey: root, Domain: AuditDomain.Library));

        Assert.Equal(new[] { root, child, subFolder, grandChild }.Order(), _analyzedNodes.Distinct().Order());
    }

    // ---- cost ---------------------------------------------------------------------------------

    /// <summary>How many calls the entity service received to a method of the given name.</summary>
    /// <param name="method">The method name.</param>
    /// <returns>The call count.</returns>
    private int EntityCalls(string method) =>
        _entityService.ReceivedCalls().Count(c => c.GetMethodInfo().Name == method);

    /// <summary>
    /// A Library subtree audit reads which nodes are under the root from each node's own path, which the
    /// sweep already returns. It used to rebuild every node's path from the root, two to three queries per
    /// item in the whole Library.
    /// </summary>
    [Fact]
    public async Task AuditSubtree_Library_UsesEntityPaths()
    {
        var root = Node(10, UmbracoObjectTypes.ElementContainer, "-1,10");
        Node(11, UmbracoObjectTypes.Element, "-1,10,11");
        Node(12, UmbracoObjectTypes.ElementContainer, "-1,10,12");
        Node(13, UmbracoObjectTypes.Element, "-1,10,12,13");
        Node(20, UmbracoObjectTypes.Element, "-1,20");

        await RunAsync(new AuditPermissionsArgs(AuditScope.Subtree, NodeKey: root, Domain: AuditDomain.Library));

        // One lookup, for the root's own id; none per node.
        Assert.True(EntityCalls(nameof(IEntityService.GetAllPaths)) <= 1, $"{EntityCalls(nameof(IEntityService.GetAllPaths))} path lookups");
    }

    /// <summary>
    /// The whole-configuration audit of the per-node domains reads the entries, then checks the nodes they
    /// sit on in one lookup. It used to page through every document or Library node on the site, a cost that
    /// grew with the site rather than with the configuration.
    /// </summary>
    /// <param name="domain">A per-node domain.</param>
    [Theory]
    [InlineData(AuditDomain.Library)]
    [InlineData(AuditDomain.DocumentTypes)]
    public async Task AuditAll_DoesNotSweepTheSite(AuditDomain domain)
    {
        var document = Node(1100, UmbracoObjectTypes.Document, "-1,1100");
        var item = Node(2100, UmbracoObjectTypes.Element, "-1,2100");
        Node(1101, UmbracoObjectTypes.Document, "-1,1101");
        Node(2101, UmbracoObjectTypes.Element, "-1,2101");
        _libraryEntries.Add(Entry(item, "editors", AdvancedPermissionsConstants.VerbElementDelete));
        _createEntries.Add(CreateEntry(document, "editors", AdvancedPermissionsConstants.VerbCreateOfType));

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: domain));

        Assert.Equal(0, EntityCalls(nameof(IEntityService.GetPagedDescendants)));
        Assert.Equal(1, EntityCalls(nameof(IEntityService.GetAll)));
    }

    /// <summary>
    /// The node check is batched, but never into one unbounded <c>IN</c> list: SQL Server takes at most
    /// 2,100 parameters, so the keys go 1,000 at a time.
    /// </summary>
    [Fact]
    public async Task AuditAll_ChunksTheNodeLookupAtOneThousand()
    {
        for (var i = 0; i < 2500; i++)
        {
            _contentEntries.Add(Entry(Guid.NewGuid(), "editors", AdvancedPermissionsConstants.VerbDelete));
        }

        await RunAsync(new AuditPermissionsArgs(AuditScope.All, Domain: AuditDomain.Content));

        var lookups = _entityService.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IEntityService.GetAll))
            .Select(c => c.GetArguments().OfType<Guid[]>().Single())
            .ToList();
        Assert.Equal(3, lookups.Count);
        Assert.All(lookups, keys => Assert.True(keys.Length is > 0 and <= 1000));
        Assert.Equal(2500, lookups.SelectMany(k => k).Distinct().Count());
    }
}
