using NSubstitute;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Services.StartNodes;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for <see cref="StartNodeReachResolver"/>: it turns the base package's start-node
/// classification into a friendly <see cref="StartNodeReach"/>, and returns <see langword="null"/>
/// whenever start nodes do not block the subject (or it cannot tell), so callers only ever change an
/// answer when the base package's own viewers would show a blocked cell.
/// </summary>
public sealed class StartNodeReachResolverTests
{
    /// <summary>The node under test.</summary>
    private static readonly Guid Node = Guid.NewGuid();

    /// <summary>The node's materialised path.</summary>
    private const string NodePath = "-1,1050,1063";

    /// <summary>The mocked base start-node service.</summary>
    private readonly IStartNodeAccessService _startNodes = Substitute.For<IStartNodeAccessService>();

    /// <summary>The mocked entity service used to read node paths.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The user under test.</summary>
    private readonly Guid _user = Guid.NewGuid();

    /// <summary>Registers <see cref="Node"/> as a content node with <see cref="NodePath"/>.</summary>
    public StartNodeReachResolverTests()
    {
        _entityService.GetAllPaths(
                Arg.Is<IEnumerable<UmbracoObjectTypes>>(t => t.SequenceEqual(new[] { UmbracoObjectTypes.Document })),
                Arg.Is<Guid[]>(k => k.Length == 1 && k[0] == Node))
            .Returns([new TreeEntityPath { Id = 1063, Key = Node, Path = NodePath }]);
    }

    /// <summary>Builds the resolver under test.</summary>
    /// <returns>A resolver over the mocks.</returns>
    private StartNodeReachResolver CreateResolver() => new(_startNodes, _entityService);

    /// <summary>Builds a scope in the given state.</summary>
    /// <param name="state">The subject's start-node state.</param>
    /// <param name="tree">The tree.</param>
    /// <returns>A scope.</returns>
    private static StartNodeScope Scope(StartNodeSubjectState state, StartNodeTree tree = StartNodeTree.Content) =>
        new(tree, state, state == StartNodeSubjectState.Restricted ? [2000] : [], state == StartNodeSubjectState.Restricted ? ["-1,2000"] : []);

    /// <summary>A snapshot whose only effective start node is "News" (id 2000), given by the Editors group.</summary>
    /// <param name="tree">The tree.</param>
    /// <returns>A restricted snapshot.</returns>
    private static StartNodeSnapshot NewsSnapshot(StartNodeTree tree = StartNodeTree.Content) =>
        new(
            tree,
            StartNodeSubjectState.Restricted,
            [2000],
            new Dictionary<int, StartNodeInfo> { [2000] = new(2000, Guid.NewGuid(), "News", "-1,2000") },
            [
                new StartNodeSourceResult(new StartNodeSource(StartNodeSourceKind.UserGroup, "editors", "Editors", 2000), StartNodeSourceStatus.InUse, null),
                new StartNodeSourceResult(new StartNodeSource(StartNodeSourceKind.UserGroup, "writers", "Writers", 3000), StartNodeSourceStatus.CoveredBy, 2000),
            ]);

    /// <summary>Configures the user's scope, its classification of <see cref="NodePath"/>, and its snapshot.</summary>
    /// <param name="scope">The scope to return.</param>
    /// <param name="access">The classification to return.</param>
    /// <param name="tree">The tree.</param>
    private void SetupUser(StartNodeScope scope, StartNodeAccess access, StartNodeTree tree = StartNodeTree.Content)
    {
        _startNodes.GetScopeForUserAsync(_user, tree).Returns(scope);
        _startNodes.Classify(scope, Arg.Any<string>()).Returns(access);
        _startNodes.GetForUserAsync(_user, tree).Returns(NewsSnapshot(tree));
    }

    /// <summary>A reachable node is not blocked, so there is nothing to report.</summary>
    [Fact]
    public async Task ForUser_Accessible_ReturnsNull()
    {
        SetupUser(Scope(StartNodeSubjectState.Restricted), StartNodeAccess.Accessible);

        Assert.Null(await CreateResolver().ForUserAsync(_user, NodePath, PermissionDomain.Content));
    }

    /// <summary>An ancestor of a start node is "Browse only", with the start nodes in effect and who set them.</summary>
    [Fact]
    public async Task ForUser_PathOnly_ReturnsBrowseOnlyWithStartNodes()
    {
        SetupUser(Scope(StartNodeSubjectState.Restricted), StartNodeAccess.PathOnly);

        var reach = await CreateResolver().ForUserAsync(_user, NodePath, PermissionDomain.Content);

        Assert.NotNull(reach);
        Assert.Equal("Browse only (start nodes)", reach.Access);
        Assert.Equal(
            "Above a start node. Umbraco shows it in the tree only so users can browse down to their start node; it can't be opened.",
            reach.Explanation);
        Assert.Equal(new StartNodeRef("News", "from Editors"), Assert.Single(reach.StartNodes));
        Assert.Contains("No permission entry can change this", reach.HowToFix);
        Assert.Null(reach.Note);
        _startNodes.Received(1).Classify(Arg.Any<StartNodeScope>(), NodePath);
    }

    /// <summary>A node outside every start node is "Not visible".</summary>
    [Fact]
    public async Task ForUser_NotVisible_ReturnsNotVisible()
    {
        SetupUser(Scope(StartNodeSubjectState.Restricted), StartNodeAccess.NotVisible);

        var reach = await CreateResolver().ForUserAsync(_user, NodePath, PermissionDomain.Content);

        Assert.Equal("Not visible (start nodes)", reach!.Access);
        Assert.Equal("Outside every start node, so Umbraco hides it from the tree.", reach.Explanation);
    }

    /// <summary>A user with no start node at all gets the no-access explanation rather than a per-node one.</summary>
    [Fact]
    public async Task ForUser_NoAccess_UsesNoAccessExplanation()
    {
        SetupUser(Scope(StartNodeSubjectState.NoAccess), StartNodeAccess.NotVisible);

        var reach = await CreateResolver().ForUserAsync(_user, NodePath, PermissionDomain.Content);

        Assert.Equal("This user has no start nodes, so they can't reach any content. Every node is blocked.", reach!.Explanation);
    }

    /// <summary>Start nodes do not apply to the All Users group, so it is never reported as blocked.</summary>
    [Fact]
    public async Task ForUserGroup_Everyone_ReturnsNull()
    {
        var reach = await CreateResolver().ForUserGroupAsync(
            AdvancedPermissionsConstants.EveryoneRoleAlias, NodePath, PermissionDomain.Content);

        Assert.Null(reach);
        Assert.Empty(_startNodes.ReceivedCalls());
    }

    /// <summary>A blocked user group carries the note that users combine the start nodes of all their groups.</summary>
    [Fact]
    public async Task ForUserGroup_Blocked_CarriesRoleModeNote()
    {
        var scope = Scope(StartNodeSubjectState.Restricted);
        _startNodes.GetScopeForUserGroupAsync("editors", StartNodeTree.Content).Returns(scope);
        _startNodes.Classify(scope, NodePath).Returns(StartNodeAccess.NotVisible);
        _startNodes.GetForUserGroupAsync("editors", StartNodeTree.Content).Returns(NewsSnapshot());

        var reach = await CreateResolver().ForUserGroupAsync("editors", NodePath, PermissionDomain.Content);

        Assert.Equal(
            "Users get the combined start nodes of all their groups, so ask about a specific user to see the real result.",
            reach!.Note);
    }

    /// <summary>An unknown user cannot be verified, so no restriction is claimed (the base viewer does the same).</summary>
    [Fact]
    public async Task ForUser_UnknownUser_ReturnsNull()
    {
        _startNodes.GetScopeForUserAsync(_user, StartNodeTree.Content).Returns((StartNodeScope?)null);

        Assert.Null(await CreateResolver().ForUserAsync(_user, NodePath, PermissionDomain.Content));
    }

    /// <summary>The virtual root (the Default permissions row, or creating at the root) is the tree root, <c>-1</c>, with no lookup.</summary>
    /// <param name="domain">The tree, by name: <see cref="PermissionDomain"/> is internal, and a public test method cannot take it.</param>
    [Theory]
    [InlineData(nameof(PermissionDomain.Content))]
    [InlineData(nameof(PermissionDomain.Library))]
    public void GetNodePath_VirtualRoot_IsMinusOne(string domain)
    {
        Assert.Equal("-1", CreateResolver().GetNodePath(AdvancedPermissionsConstants.VirtualRootNodeKey, Enum.Parse<PermissionDomain>(domain)));
        Assert.Empty(_entityService.ReceivedCalls());
    }

    /// <summary>
    /// Each tree's recycle bin has Umbraco's own path (content <c>-1,-20</c>, Library <c>-1,-22</c>), with no
    /// lookup: the bin is not a node. Classifying that path is what keeps a user whose start nodes do not
    /// include the root out of the bin, exactly as Umbraco's <c>HasPathAccess</c> does.
    /// </summary>
    [Fact]
    public void GetNodePath_RecycleBin_IsUmbracosBinPath()
    {
        var resolver = CreateResolver();

        Assert.Equal("-1,-20", resolver.GetNodePath(Umbraco.Cms.Core.Constants.System.RecycleBinContentKey, PermissionDomain.Content));
        Assert.Equal("-1,-22", resolver.GetNodePath(Umbraco.Cms.Core.Constants.System.RecycleBinElementKey, PermissionDomain.Library));
        Assert.Empty(_entityService.ReceivedCalls());
    }

    /// <summary>A content node's path is read in one lookup.</summary>
    [Fact]
    public void GetNodePath_Content_ReadsItsPath()
    {
        Assert.Equal(NodePath, CreateResolver().GetNodePath(Node, PermissionDomain.Content));
        Assert.Single(_entityService.ReceivedCalls());
    }

    /// <summary>
    /// A Library key may be an item or a folder; both are read in ONE lookup, through the multi-type
    /// overload, rather than trying one object type and then the other.
    /// </summary>
    [Fact]
    public void GetNodePath_LibraryFolder_OneQuery()
    {
        var folder = Guid.NewGuid();
        _entityService.GetAllPaths(
                Arg.Is<IEnumerable<UmbracoObjectTypes>>(t =>
                    t.Contains(UmbracoObjectTypes.Element) && t.Contains(UmbracoObjectTypes.ElementContainer)),
                Arg.Is<Guid[]>(k => k.Length == 1 && k[0] == folder))
            .Returns([new TreeEntityPath { Id = 4100, Key = folder, Path = "-1,4100" }]);

        Assert.Equal("-1,4100", CreateResolver().GetNodePath(folder, PermissionDomain.Library));
        Assert.Single(_entityService.ReceivedCalls());
    }

    /// <summary>A node that cannot be found, or has no path, gives <see langword="null"/>: cannot tell.</summary>
    [Fact]
    public void GetNodePath_Unknown_IsNull()
    {
        var blank = Guid.NewGuid();
        _entityService.GetAllPaths(Arg.Any<IEnumerable<UmbracoObjectTypes>>(), Arg.Is<Guid[]>(k => k.Contains(blank)))
            .Returns([new TreeEntityPath { Id = 5, Key = blank, Path = string.Empty }]);

        Assert.Null(CreateResolver().GetNodePath(Guid.NewGuid(), PermissionDomain.Content));
        Assert.Null(CreateResolver().GetNodePath(blank, PermissionDomain.Library));
    }

    /// <summary>The virtual root's path is classified like any other.</summary>
    [Fact]
    public async Task VirtualRoot_ClassifiesPathMinusOne()
    {
        SetupUser(Scope(StartNodeSubjectState.Restricted), StartNodeAccess.PathOnly);

        var reach = await CreateResolver().ForUserAsync(_user, "-1", PermissionDomain.Content);

        Assert.NotNull(reach);
        _startNodes.Received(1).Classify(Arg.Any<StartNodeScope>(), "-1");
    }

    /// <summary>A node whose path could not be read is never claimed as blocked, for a user or a user group.</summary>
    [Fact]
    public async Task UnresolvableNode_ReturnsNull()
    {
        SetupUser(Scope(StartNodeSubjectState.Restricted), StartNodeAccess.NotVisible);
        _startNodes.GetScopeForUserGroupAsync("editors", StartNodeTree.Content).Returns(Scope(StartNodeSubjectState.Restricted));

        Assert.Null(await CreateResolver().ForUserAsync(_user, null, PermissionDomain.Content));
        Assert.Null(await CreateResolver().ForUserGroupAsync("editors", null, PermissionDomain.Content));
        _startNodes.DidNotReceiveWithAnyArgs().Classify(default!, default!);
    }

    /// <summary>The Library reads the Library's start nodes and uses the Library wording.</summary>
    [Fact]
    public async Task Library_UsesLibraryTreeAndCopy()
    {
        SetupUser(Scope(StartNodeSubjectState.Restricted, StartNodeTree.Element), StartNodeAccess.NotVisible, StartNodeTree.Element);

        var reach = await CreateResolver().ForUserAsync(_user, "-1,4000", PermissionDomain.Library);

        Assert.NotNull(reach);
        Assert.StartsWith("Element start nodes", reach.HowToFix);
        _startNodes.Received(1).Classify(Arg.Any<StartNodeScope>(), "-1,4000");
        await _startNodes.DidNotReceive().GetScopeForUserAsync(_user, StartNodeTree.Content);
    }

    /// <summary>Library creation is section-wide: a subject with any element start node can create inside it.</summary>
    [Fact]
    public async Task ForLibraryCreate_Restricted_ReturnsNull()
    {
        _startNodes.GetScopeForUserAsync(_user, StartNodeTree.Element).Returns(Scope(StartNodeSubjectState.Restricted, StartNodeTree.Element));

        Assert.Null(await CreateResolver().ForLibraryCreateAsync(_user, null));
    }

    /// <summary>A subject with no element start node cannot create anything in the Library.</summary>
    [Fact]
    public async Task ForLibraryCreate_NoAccess_ReturnsBlocked()
    {
        _startNodes.GetScopeForUserAsync(_user, StartNodeTree.Element).Returns(Scope(StartNodeSubjectState.NoAccess, StartNodeTree.Element));
        _startNodes.GetForUserAsync(_user, StartNodeTree.Element).Returns(
            new StartNodeSnapshot(StartNodeTree.Element, StartNodeSubjectState.NoAccess, [], new Dictionary<int, StartNodeInfo>(), []));

        var reach = await CreateResolver().ForLibraryCreateAsync(_user, null);

        Assert.NotNull(reach);
        Assert.Equal(
            "This user has no element start nodes, so they can't reach the Library at all. Everything is blocked.",
            reach.Explanation);
        Assert.Empty(reach.StartNodes);
    }

    /// <summary>A user group with no element start node is blocked from Library creation, with the group wording.</summary>
    [Fact]
    public async Task ForLibraryCreate_GroupNoAccess_ReturnsBlockedWithGroupWording()
    {
        _startNodes.GetScopeForUserGroupAsync("editors", StartNodeTree.Element).Returns(Scope(StartNodeSubjectState.NoAccess, StartNodeTree.Element));
        _startNodes.GetForUserGroupAsync("editors", StartNodeTree.Element).Returns(
            new StartNodeSnapshot(StartNodeTree.Element, StartNodeSubjectState.NoAccess, [], new Dictionary<int, StartNodeInfo>(), []));

        var reach = await CreateResolver().ForLibraryCreateAsync(null, "editors");

        Assert.Equal(
            "This user group has no element start node, so on its own it gives no Library access. Everything is blocked.",
            reach!.Explanation);
    }

    /// <summary>
    /// Document Blueprint access, as the base Access Viewer reads it (base #69): a user whose combined
    /// Document Blueprint start nodes give root access or a restricted folder has it.
    /// </summary>
    /// <param name="state">The user's Document Blueprint start-node state.</param>
    [Theory]
    [InlineData(StartNodeSubjectState.RootAccess)]
    [InlineData(StartNodeSubjectState.Restricted)]
    public async Task HasDocumentBlueprintAccess_UserWithAccess_ReturnsTrue(StartNodeSubjectState state)
    {
        _startNodes.GetScopeForUserAsync(_user, StartNodeTree.DocumentBlueprint).Returns(Scope(state, StartNodeTree.DocumentBlueprint));

        Assert.True(await CreateResolver().HasDocumentBlueprintAccessAsync(_user, null));
    }

    /// <summary>A user with no Document Blueprint start node at all has no Document Blueprint access.</summary>
    [Fact]
    public async Task HasDocumentBlueprintAccess_UserNoAccess_ReturnsFalse()
    {
        _startNodes.GetScopeForUserAsync(_user, StartNodeTree.DocumentBlueprint).Returns(Scope(StartNodeSubjectState.NoAccess, StartNodeTree.DocumentBlueprint));

        Assert.False(await CreateResolver().HasDocumentBlueprintAccessAsync(_user, null));
    }

    /// <summary>An unknown user is "cannot tell", never "no access".</summary>
    [Fact]
    public async Task HasDocumentBlueprintAccess_UnknownUser_ReturnsNull()
    {
        _startNodes.GetScopeForUserAsync(_user, StartNodeTree.DocumentBlueprint).Returns((StartNodeScope?)null);

        Assert.Null(await CreateResolver().HasDocumentBlueprintAccessAsync(_user, null));
    }

    /// <summary>A user group is judged on its own Document Blueprint start node, as the viewer does.</summary>
    [Fact]
    public async Task HasDocumentBlueprintAccess_GroupNoAccess_ReturnsFalse()
    {
        _startNodes.GetScopeForUserGroupAsync("editors", StartNodeTree.DocumentBlueprint).Returns(Scope(StartNodeSubjectState.NoAccess, StartNodeTree.DocumentBlueprint));

        Assert.False(await CreateResolver().HasDocumentBlueprintAccessAsync(null, "editors"));
    }

    /// <summary>
    /// The All Users group has no start nodes of its own, so nothing is said about it (the base viewer shows
    /// no note for it either), and the base service is not even asked.
    /// </summary>
    [Fact]
    public async Task HasDocumentBlueprintAccess_AllUsers_ReturnsNullWithoutAsking()
    {
        Assert.Null(await CreateResolver().HasDocumentBlueprintAccessAsync(null, AdvancedPermissionsConstants.EveryoneRoleAlias));
        await _startNodes.DidNotReceiveWithAnyArgs().GetScopeForUserGroupAsync(default!, default);
    }

    /// <summary>A state that does not apply (the base's NotApplicable) is "cannot tell" too.</summary>
    [Fact]
    public async Task HasDocumentBlueprintAccess_NotApplicable_ReturnsNull()
    {
        _startNodes.GetScopeForUserGroupAsync("editors", StartNodeTree.DocumentBlueprint).Returns(Scope(StartNodeSubjectState.NotApplicable, StartNodeTree.DocumentBlueprint));

        Assert.Null(await CreateResolver().HasDocumentBlueprintAccessAsync(null, "editors"));
    }
}
