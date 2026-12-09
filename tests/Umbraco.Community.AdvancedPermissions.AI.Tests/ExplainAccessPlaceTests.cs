using NSubstitute;
using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.AI.Tools;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;
using Umbraco.Community.AdvancedPermissions.Abstractions.Interfaces;
using Umbraco.Community.AdvancedPermissions.Abstractions.Models;

using static Umbraco.Community.AdvancedPermissions.AI.Tests.TestGuards;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// The two places in the content tree that have no node: the top of the tree and the recycle bin
/// (<see cref="ExplainAccessArgs.Place"/>). The base package checks both against the Default permissions
/// row, after the start nodes (its <c>concepts.md</c>, "The Default permissions row", and the root and
/// recycle bin enforcement of base PR #76).
/// </summary>
public sealed class ExplainAccessPlaceTests
{
    /// <summary>The virtual root, which the base package keeps the Default permissions row on.</summary>
    private static readonly Guid Root = AdvancedPermissionsConstants.VirtualRootNodeKey;

    /// <summary>A blocking reach, as the resolver returns it for a user whose start node sits lower down.</summary>
    private static readonly StartNodeReach Blocked = new(
        "Not visible (start nodes)",
        "Outside every start node, so Umbraco hides it from the tree.",
        [new StartNodeRef("News", "from Editors")],
        "Start nodes are set in the Users section, on the user group or on the user account. No permission entry can change this.");

    /// <summary>The mocked permission service.</summary>
    private readonly IAdvancedPermissionService _permissions = Substitute.For<IAdvancedPermissionService>();

    /// <summary>The mocked path resolver; a place never needs it.</summary>
    private readonly IContentPathResolver _pathResolver = Substitute.For<IContentPathResolver>();

    /// <summary>The mocked user group service.</summary>
    private readonly IUserGroupService _userGroupService = Substitute.For<IUserGroupService>();

    /// <summary>The mocked entity service.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The mocked content-type service.</summary>
    private readonly IContentTypeService _contentTypeService = Substitute.For<IContentTypeService>();

    /// <summary>The mocked Insert Options service.</summary>
    private readonly IDocTypePermissionService _docTypePermissions = Substitute.For<IDocTypePermissionService>();

    /// <summary>The mocked security accessor.</summary>
    private readonly IBackOfficeSecurityAccessor _securityAccessor = Substitute.For<IBackOfficeSecurityAccessor>();

    /// <summary>The mocked remediation service; a blocked answer must never consult it.</summary>
    private readonly IPermissionRemediationService _remediation = Substitute.For<IPermissionRemediationService>();

    /// <summary>The mocked user service.</summary>
    private readonly IUserService _userService = Substitute.For<IUserService>();

    /// <summary>The mocked start-node reach resolver; reads every key's path as <see cref="PathOf"/>.</summary>
    private readonly IStartNodeReachResolver _reach = ReachWithPaths();

    /// <summary>The mocked page name lookup; a place never needs it.</summary>
    private readonly IContentNodeNameResolver _nodeNames = Substitute.For<IContentNodeNameResolver>();

    /// <summary>The current user.</summary>
    private readonly Guid _user = Guid.NewGuid();

    /// <summary>Sets up two user groups and a current user in the Editors group.</summary>
    public ExplainAccessPlaceTests()
    {
        var groupPage = new PagedModel<IUserGroup>(2, new[] { Group("editors", "Editors"), Group("writers", "Writers") });
        _userGroupService.GetAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(groupPage);

        var membership = Substitute.For<IReadOnlyUserGroup>();
        membership.Alias.Returns("editors");
        var user = Substitute.For<IUser>();
        user.Key.Returns(_user);
        user.Groups.Returns(new[] { membership });
        var security = Substitute.For<IBackOfficeSecurity>();
        security.CurrentUser.Returns(user);
        _securityAccessor.BackOfficeSecurity.Returns(security);
        _userService.GetAsync(_user).Returns(user);
    }

    /// <summary>Runs the tool through its public entry point.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The tool's result.</returns>
    private Task<object> RunAsync(ExplainAccessArgs args) =>
        ((IAITool)new ExplainAccessTool(
            _permissions,
            _pathResolver,
            new PermissionPresenterFactory(_entityService, _contentTypeService),
            _userGroupService,
            _securityAccessor,
            _docTypePermissions,
            _contentTypeService,
            _entityService,
            _remediation,
            _userService,
            AllowAll(),
            _reach,
            _nodeNames,
            Substitute.For<IUserNameResolver>())).ExecuteAsync(args, CancellationToken.None);

    /// <summary>Builds a user group.</summary>
    /// <param name="alias">The alias.</param>
    /// <param name="name">The display name.</param>
    /// <returns>A substitute group.</returns>
    private static IUserGroup Group(string alias, string name)
    {
        var group = Substitute.For<IUserGroup>();
        group.Alias.Returns(alias);
        group.Name.Returns(name);
        return group;
    }

    /// <summary>Builds an effective permission decided by an entry on the Default permissions row.</summary>
    /// <param name="verb">The verb.</param>
    /// <param name="isAllowed">Whether it is allowed.</param>
    /// <param name="role">The contributing role.</param>
    /// <returns>The permission.</returns>
    private static EffectivePermission Perm(string verb, bool isAllowed, string role = "editors") =>
        new(
            verb,
            isAllowed,
            IsExplicit: true,
            Reasoning:
            [
                new PermissionReasoning(
                    role,
                    isAllowed ? PermissionState.Allow : PermissionState.Deny,
                    IsExplicit: true,
                    SourceNodeKey: Root,
                    SourceScope: PermissionScope.ThisNodeAndDescendants,
                    IsFromGroupDefault: false),
            ]);

    /// <summary>Whether a path is exactly the virtual root, the only path a place is resolved along.</summary>
    /// <param name="path">The path the resolver was handed.</param>
    /// <returns><see langword="true"/> for <c>[virtual root]</c>.</returns>
    private static bool IsRootPath(IReadOnlyList<Guid> path) => path.Count == 1 && path[0] == Root;

    /// <summary>The bin's three permissions, resolved for the current user: Delete and Move allowed, Read denied.</summary>
    private void SetupBinForCurrentUser() =>
        _permissions
            .ResolveAllAsync(_user, Root, Arg.Is<IReadOnlyList<Guid>>(p => IsRootPath(p)), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                [AdvancedPermissionsConstants.VerbDelete] = Perm(AdvancedPermissionsConstants.VerbDelete, true),
                [AdvancedPermissionsConstants.VerbMove] = Perm(AdvancedPermissionsConstants.VerbMove, true),
                [AdvancedPermissionsConstants.VerbRead] = Perm(AdvancedPermissionsConstants.VerbRead, false),
            });

    // ── The top of the tree ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// "Can't create at the top of the tree": the top level has no node, so it is resolved at the virtual
    /// root, along the root alone — exactly as the base package's root check does — and named as the
    /// Default permissions row. No node is looked up.
    /// </summary>
    [Fact]
    public async Task Root_ResolvesAtVirtualRoot()
    {
        _permissions
            .ResolveAllAsync(_user, Root, Arg.Any<IReadOnlyList<Guid>>(), null, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                [AdvancedPermissionsConstants.VerbCreate] = Perm(AdvancedPermissionsConstants.VerbCreate, false),
            });

        var result = await RunAsync(new ExplainAccessArgs(ExplainSubject.CurrentUser, Place: ExplainPlace.Root));

        var explanation = Assert.IsType<AccessExplanation>(result);
        Assert.Equal("Default permissions", explanation.Node);
        Assert.Empty(explanation.Ancestors);
        Assert.Equal("Denied", Assert.Single(explanation.Permissions).Result);
        await _permissions.Received(1).ResolveAllAsync(
            _user, Root, Arg.Is<IReadOnlyList<Guid>>(p => IsRootPath(p)), null, Arg.Any<CancellationToken>());
        Assert.Empty(_pathResolver.ReceivedCalls());
    }

    /// <summary>
    /// The place is the target, so a node key or name passed alongside it is ignored rather than looked up:
    /// the model chose the place on purpose, and a lookup could only fail or pick the wrong target.
    /// </summary>
    [Fact]
    public async Task Root_IgnoresTheNodeArguments()
    {
        _permissions
            .ResolveAllAsync(_user, Root, Arg.Any<IReadOnlyList<Guid>>(), null, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>());

        await RunAsync(new ExplainAccessArgs(ExplainSubject.CurrentUser, Guid.NewGuid(), NodeName: "Blog", Place: ExplainPlace.Root));

        await _nodeNames.DidNotReceiveWithAnyArgs().ResolveAsync(default!);
        await _permissions.Received(1).ResolveAllAsync(
            _user, Root, Arg.Is<IReadOnlyList<Guid>>(p => IsRootPath(p)), null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Root actions check start-node access to the root first. A user whose start node is lower down is
    /// blocked at the top level whatever the Default permissions row says, and no fix is offered: no
    /// permission entry can change a start-node block.
    /// </summary>
    [Fact]
    public async Task Root_BlockedByStartNodes_NoFix()
    {
        _permissions
            .ResolveAsync(_user, Root, Arg.Any<IReadOnlyList<Guid>>(), AdvancedPermissionsConstants.VerbCreate, Arg.Any<CancellationToken>())
            .Returns(Perm(AdvancedPermissionsConstants.VerbCreate, false));
        _reach.ForUserAsync(_user, PathOf(Root), PermissionDomain.Content).Returns(Blocked);

        var result = await RunAsync(new ExplainAccessArgs(
            ExplainSubject.CurrentUser, Permission: AdvancedPermissionsConstants.VerbCreate, SuggestFix: true, Place: ExplainPlace.Root));

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.Equal(StartNodeReach.BlockedResult, verdict.Result);
        Assert.Equal("Denied", verdict.IfInsideStartNodes);
        Assert.Same(Blocked, verdict.StartNodes);
        Assert.Null(verdict.Remediations);
        await _remediation.DidNotReceiveWithAnyArgs().SuggestAsync(default, default!, default!, default!, default, default, default);
    }

    /// <summary>
    /// A user who can reach the root gets a confirmed fix, simulated on the Default permissions row — the
    /// row the base package checks the top level against.
    /// </summary>
    [Fact]
    public async Task Root_SuggestFix_SimulatesOnTheDefaultRow()
    {
        _permissions
            .ResolveAsync(_user, Root, Arg.Any<IReadOnlyList<Guid>>(), AdvancedPermissionsConstants.VerbCreate, Arg.Any<CancellationToken>())
            .Returns(Perm(AdvancedPermissionsConstants.VerbCreate, false));

        await RunAsync(new ExplainAccessArgs(
            ExplainSubject.CurrentUser, Permission: AdvancedPermissionsConstants.VerbCreate, SuggestFix: true, Place: ExplainPlace.Root));

        await _remediation.Received(1).SuggestAsync(
            Root,
            Arg.Is<IReadOnlyList<Guid>>(p => IsRootPath(p)),
            Arg.Any<IReadOnlyList<string>>(),
            AdvancedPermissionsConstants.VerbCreate,
            PermissionState.Deny,
            PermissionDomain.Content,
            Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// "Which document types can I create at the top of the tree?": Insert Options at the root, where the
    /// structurally allowed types are those allowed at the root.
    /// </summary>
    [Fact]
    public async Task Root_TypeCreate_ResolvesAtTheVirtualRoot()
    {
        var page = Substitute.For<IContentType>();
        page.Key.Returns(Guid.NewGuid());
        page.Name.Returns("Home");
        page.AllowedAsRoot.Returns(true);
        _contentTypeService.GetAll().Returns(new[] { page });
        _contentTypeService.Get(page.Key).Returns(page);
        _docTypePermissions
            .ResolveCreateAsync(_user, Root, Arg.Any<IReadOnlyList<Guid>>(), page.Key, Arg.Any<CancellationToken>())
            .Returns(Perm(AdvancedPermissionsConstants.VerbCreateOfType, true));

        var result = await RunAsync(new ExplainAccessArgs(
            ExplainSubject.CurrentUser, Aspect: ExplainAspect.TypeCreate, Place: ExplainPlace.Root));

        var explanation = Assert.IsType<TypeCreateExplanation>(result);
        Assert.Equal("Default permissions", explanation.Node);
        Assert.Equal("Allowed", Assert.Single(explanation.DocumentTypes).Result);
        Assert.Empty(_pathResolver.ReceivedCalls());
    }

    // ── The recycle bin ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// "Can't empty the recycle bin" / "can't restore": each recycle bin action comes back with the
    /// permissions it needs, as the base package's <c>concepts.md</c> states them — emptying or deleting
    /// permanently needs Delete; restoring needs Move, plus Read to look up where the item came from — all
    /// resolved on the Default permissions row. An action is allowed only when every permission it needs is.
    /// </summary>
    [Fact]
    public async Task RecycleBin_ReportsActionsWithTheirPermission()
    {
        IEnumerable<string>? asked = null;
        SetupBinForCurrentUser();
        _permissions
            .When(p => p.ResolveAllAsync(_user, Root, Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>()))
            .Do(c => asked = c.ArgAt<IEnumerable<string>?>(3));

        var result = await RunAsync(new ExplainAccessArgs(ExplainSubject.CurrentUser, NodeName: "Blog", Place: ExplainPlace.RecycleBin));

        var bin = Assert.IsType<RecycleBinExplanation>(result);
        Assert.Equal("Recycle bin", bin.Place);
        Assert.Null(bin.StartNodes);
        Assert.Equal(["Empty the recycle bin", "Delete permanently", "Restore"], bin.Actions.Select(a => a.Action));
        Assert.Equal(["Allowed", "Allowed", "Denied"], bin.Actions.Select(a => a.Result));
        Assert.Equal(["Delete"], bin.Actions[0].Permissions);
        Assert.Equal(["Delete"], bin.Actions[1].Permissions);
        Assert.Equal(["Move", "Read"], bin.Actions[2].Permissions);
        Assert.Equal(["Delete", "Move", "Read"], bin.Permissions.Select(v => v.Permission));
        Assert.Contains("Default permissions row", bin.Rule, StringComparison.Ordinal);
        Assert.Contains("plus Read to look up where it came from", bin.Rule, StringComparison.Ordinal);
        Assert.Contains("include the root", bin.Rule, StringComparison.Ordinal);

        // Exactly the three permissions the actions need: nothing else is resolved for the recycle bin.
        Assert.Equal(
            new[] { AdvancedPermissionsConstants.VerbDelete, AdvancedPermissionsConstants.VerbMove, AdvancedPermissionsConstants.VerbRead }.Order(StringComparer.Ordinal),
            asked!.Order(StringComparer.Ordinal));
        await _nodeNames.DidNotReceiveWithAnyArgs().ResolveAsync(default!);
        _reach.Received().GetNodePath(Constants.System.RecycleBinContentKey, PermissionDomain.Content);
    }

    /// <summary>
    /// Review focus 4: a user whose start nodes do not include the root is kept out of the recycle bin
    /// whatever the Default permissions row says. Every action is "Blocked (start nodes)", the permissions
    /// alone are kept for reference, and no permission entry is offered as the fix — even when asked for one.
    /// </summary>
    [Fact]
    public async Task RecycleBin_BlockedWhenStartNodesExcludeRoot()
    {
        SetupBinForCurrentUser();
        _reach.ForUserAsync(_user, PathOf(Constants.System.RecycleBinContentKey), PermissionDomain.Content).Returns(Blocked);

        var result = await RunAsync(new ExplainAccessArgs(
            ExplainSubject.CurrentUser,
            Permission: AdvancedPermissionsConstants.VerbDelete,
            SuggestFix: true,
            Place: ExplainPlace.RecycleBin));

        var bin = Assert.IsType<RecycleBinExplanation>(result);
        Assert.Same(Blocked, bin.StartNodes);
        Assert.All(bin.Actions, a => Assert.Equal(StartNodeReach.BlockedResult, a.Result));
        Assert.Equal(["Allowed", "Allowed", "Denied"], bin.Actions.Select(a => a.IfInsideStartNodes));
        Assert.All(bin.Permissions, v => Assert.Equal(StartNodeReach.BlockedResult, v.Result));
        Assert.All(bin.Permissions, v => Assert.Null(v.Remediations));
        await _remediation.DidNotReceiveWithAnyArgs().SuggestAsync(default, default!, default!, default!, default, default, default);
    }

    /// <summary>A single user group is resolved on the Default permissions row and checked against the bin's path.</summary>
    [Fact]
    public async Task RecycleBin_UserGroup_ResolvesTheGroupOnTheDefaultRow()
    {
        _permissions
            .ResolveForRoleAsync("editors", Root, Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                [AdvancedPermissionsConstants.VerbDelete] = Perm(AdvancedPermissionsConstants.VerbDelete, false),
                [AdvancedPermissionsConstants.VerbMove] = Perm(AdvancedPermissionsConstants.VerbMove, true),
                [AdvancedPermissionsConstants.VerbRead] = Perm(AdvancedPermissionsConstants.VerbRead, true),
            });

        var result = await RunAsync(new ExplainAccessArgs(ExplainSubject.UserGroup, UserGroup: "Editors", Place: ExplainPlace.RecycleBin));

        var bin = Assert.IsType<RecycleBinExplanation>(result);
        Assert.Equal(["Denied", "Denied", "Allowed"], bin.Actions.Select(a => a.Result));
        await _permissions.Received(1).ResolveForRoleAsync(
            "editors", Root, Arg.Is<IReadOnlyList<Guid>>(p => IsRootPath(p)), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>());
        await _reach.Received(1).ForUserGroupAsync("editors", PathOf(Constants.System.RecycleBinContentKey), PermissionDomain.Content);
    }

    /// <summary>
    /// "Who can empty the recycle bin?": one roster per permission the actions need, with the user groups
    /// whose own start nodes do not include the root flagged — on their own they give no access to the bin.
    /// The action lines carry no user groups, because a user's permissions combine across their groups.
    /// </summary>
    [Fact]
    public async Task RecycleBin_AllUserGroups_ListsEachPermissionAndFlagsGroupsOutsideTheRoot()
    {
        foreach (var alias in new[] { "editors", "writers", AdvancedPermissionsConstants.EveryoneRoleAlias })
        {
            var role = alias;
            _permissions
                .ResolveForRoleAsync(role, Root, Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<string, EffectivePermission>
                {
                    [AdvancedPermissionsConstants.VerbDelete] = Perm(AdvancedPermissionsConstants.VerbDelete, role == "editors", role),
                    [AdvancedPermissionsConstants.VerbMove] = Perm(AdvancedPermissionsConstants.VerbMove, true, role),
                    [AdvancedPermissionsConstants.VerbRead] = Perm(AdvancedPermissionsConstants.VerbRead, true, role),
                });
        }

        _reach.ForUserGroupAsync("writers", PathOf(Constants.System.RecycleBinContentKey), PermissionDomain.Content).Returns(Blocked);

        var result = await RunAsync(new ExplainAccessArgs(ExplainSubject.AllUserGroups, Place: ExplainPlace.RecycleBin));

        var roster = Assert.IsType<RecycleBinRoster>(result);
        Assert.Equal("Recycle bin", roster.Place);
        Assert.Equal(["Empty the recycle bin", "Delete permanently", "Restore"], roster.Actions.Select(a => a.Action));
        Assert.All(roster.Actions, a => Assert.Null(a.Result));
        Assert.Equal(["Delete", "Move", "Read"], roster.Permissions.Select(r => r.Permission));
        var delete = roster.Permissions[0];
        Assert.Equal(["Editors"], delete.AllowedUserGroups);
        Assert.Contains("Writers", delete.DeniedUserGroups);
        Assert.Equal(["Writers"], delete.BlockedUserGroups);
        Assert.Contains("include the root", roster.Rule, StringComparison.Ordinal);
    }

    /// <summary>Insert Options have no meaning in the recycle bin, so that combination is refused with a reason.</summary>
    [Fact]
    public async Task RecycleBin_TypeCreate_ReturnsError()
    {
        var result = await RunAsync(new ExplainAccessArgs(
            ExplainSubject.CurrentUser, Aspect: ExplainAspect.TypeCreate, Place: ExplainPlace.RecycleBin));

        Assert.Contains("recycle bin", Assert.IsType<AccessError>(result).Error, StringComparison.Ordinal);
        Assert.Empty(_permissions.ReceivedCalls());
    }
}
