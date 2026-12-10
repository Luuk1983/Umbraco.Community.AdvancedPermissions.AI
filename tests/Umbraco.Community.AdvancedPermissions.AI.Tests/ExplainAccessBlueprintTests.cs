using NSubstitute;
using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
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
/// Document Blueprint access in <see cref="ExplainAccessTool"/>'s node aspect (base 19.0.0, base issue #69).
/// Since Umbraco 19, creating a Document Blueprint needs the Create Document Blueprint permission AND
/// Document Blueprint access, which no entry controls. The base Access Viewer shows an allowed cell dimmed
/// when the access is missing; the tool attaches the viewer's own note, so the copilot never tells an editor
/// they can create a blueprint from an action they cannot see.
/// </summary>
public sealed class ExplainAccessBlueprintTests
{
    /// <summary>The Create Document Blueprint verb.</summary>
    private const string CreateBlueprint = AdvancedPermissionsConstants.VerbCreateBlueprint;

    /// <summary>Another verb, which never carries a blueprint note.</summary>
    private const string Delete = "Umb.Document.Delete";

    /// <summary>The mocked permission service.</summary>
    private readonly IAdvancedPermissionService _permissions = Substitute.For<IAdvancedPermissionService>();

    /// <summary>The mocked path resolver.</summary>
    private readonly IContentPathResolver _pathResolver = Substitute.For<IContentPathResolver>();

    /// <summary>The mocked user group service.</summary>
    private readonly IUserGroupService _userGroupService = Substitute.For<IUserGroupService>();

    /// <summary>The mocked entity service.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The mocked content-type service.</summary>
    private readonly IContentTypeService _contentTypeService = Substitute.For<IContentTypeService>();

    /// <summary>The mocked security accessor.</summary>
    private readonly IBackOfficeSecurityAccessor _securityAccessor = Substitute.For<IBackOfficeSecurityAccessor>();

    /// <summary>The mocked remediation service.</summary>
    private readonly IPermissionRemediationService _remediation = Substitute.For<IPermissionRemediationService>();

    /// <summary>The mocked user service.</summary>
    private readonly IUserService _userService = Substitute.For<IUserService>();

    /// <summary>The mocked start-node reach resolver; not blocked, and blueprint access unknown, unless configured.</summary>
    private readonly IStartNodeReachResolver _reach = ReachWithPaths();

    /// <summary>The node under test.</summary>
    private readonly Guid _node = Guid.NewGuid();

    /// <summary>The node's path from the root.</summary>
    private readonly Guid[] _path;

    /// <summary>The current user.</summary>
    private readonly Guid _user = Guid.NewGuid();

    /// <summary>Sets up two user groups, a named node, a current user in the Editors group, and its path.</summary>
    public ExplainAccessBlueprintTests()
    {
        _path = [Guid.NewGuid(), _node];
        _pathResolver.GetPathFromRoot(_node).Returns(_path);

        var groupPage = new PagedModel<IUserGroup>(2, new[] { Group("editors", "Editors"), Group("writers", "Writers") });
        _userGroupService.GetAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(groupPage);

        var entity = Substitute.For<IEntitySlim>();
        entity.Name.Returns("Homepage");
        _entityService.Get(_node, UmbracoObjectTypes.Document).Returns(entity);

        var user = Substitute.For<IUser>();
        user.Key.Returns(_user);
        var membership = Substitute.For<IReadOnlyUserGroup>();
        membership.Alias.Returns("editors");
        user.Groups.Returns(new[] { membership });
        var security = Substitute.For<IBackOfficeSecurity>();
        security.CurrentUser.Returns(user);
        _securityAccessor.BackOfficeSecurity.Returns(security);
        _userService.GetAsync(_user).Returns(user);
    }

    /// <summary>Runs the tool through the public entry point.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The tool's result.</returns>
    private Task<object> RunAsync(ExplainAccessArgs args) =>
        ((IAITool)new ExplainAccessTool(
            _permissions,
            _pathResolver,
            new PermissionPresenterFactory(_entityService, _contentTypeService),
            _userGroupService,
            _securityAccessor,
            Substitute.For<IDocTypePermissionService>(),
            _contentTypeService,
            _entityService,
            _remediation,
            _userService,
            AllowAll(),
            _reach,
            Substitute.For<IContentNodeNameResolver>(),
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

    /// <summary>Builds an effective permission set directly on the node by the given role.</summary>
    /// <param name="verb">The verb.</param>
    /// <param name="isAllowed">Whether it is allowed.</param>
    /// <param name="role">The contributing role.</param>
    /// <returns>The permission.</returns>
    private EffectivePermission Perm(string verb, bool isAllowed, string role = "editors") =>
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
                    SourceNodeKey: _node,
                    SourceScope: PermissionScope.ThisNodeOnly,
                    IsFromGroupDefault: false),
            ]);

    /// <summary>Asks about the current user and one permission, with the given result and blueprint access.</summary>
    /// <param name="verb">The permission asked about.</param>
    /// <param name="isAllowed">Whether the entries allow it.</param>
    /// <param name="hasAccess">The user's Document Blueprint access; <see langword="null"/> is "cannot tell".</param>
    /// <returns>The verdict.</returns>
    private async Task<AccessVerdict> AskCurrentUserAsync(string verb, bool isAllowed, bool? hasAccess)
    {
        _permissions.ResolveAsync(_user, _node, _path, verb, Arg.Any<CancellationToken>()).Returns(Perm(verb, isAllowed));
        _reach.HasDocumentBlueprintAccessAsync(_user, null).Returns(hasAccess);
        return Assert.IsType<AccessVerdict>(await RunAsync(new ExplainAccessArgs(ExplainSubject.CurrentUser, _node, Permission: verb)));
    }

    /// <summary>
    /// The case the feature exists for: the entries allow it, but without Document Blueprint access the action
    /// is missing. The result stays "Allowed" (the viewer shows the allowed permission too), and the note says
    /// the action won't appear.
    /// </summary>
    [Fact]
    public async Task Allowed_NoBlueprintAccess_SaysTheActionWontAppear()
    {
        var verdict = await AskCurrentUserAsync(CreateBlueprint, isAllowed: true, hasAccess: false);

        Assert.Equal("Allowed", verdict.Result);
        Assert.Equal(
            "Allowed here, but this user has no Document Blueprint access, so the action won't appear in the backoffice. "
            + "Creating a Document Blueprint also needs a Document Blueprint start node, set on a user group or on the user.",
            verdict.DocumentBlueprintAccess);
    }

    /// <summary>Denied and no access: both are missing, as the viewer's reasoning says.</summary>
    [Fact]
    public async Task Denied_NoBlueprintAccess_SaysBothAreNeeded()
    {
        var verdict = await AskCurrentUserAsync(CreateBlueprint, isAllowed: false, hasAccess: false);

        Assert.Equal(
            "This user also has no Document Blueprint access. Creating a Document Blueprint needs this permission and a Document Blueprint start node.",
            verdict.DocumentBlueprintAccess);
    }

    /// <summary>With Document Blueprint access, the note confirms it.</summary>
    [Fact]
    public async Task WithBlueprintAccess_ConfirmsIt()
    {
        var verdict = await AskCurrentUserAsync(CreateBlueprint, isAllowed: true, hasAccess: true);

        Assert.Equal(
            "Creating a Document Blueprint also needs Document Blueprint access. This user has it through a Document Blueprint start node.",
            verdict.DocumentBlueprintAccess);
    }

    /// <summary>When the access cannot be read, nothing is claimed.</summary>
    [Fact]
    public async Task UnknownBlueprintAccess_SaysNothing()
    {
        var verdict = await AskCurrentUserAsync(CreateBlueprint, isAllowed: true, hasAccess: null);

        Assert.Null(verdict.DocumentBlueprintAccess);
    }

    /// <summary>Only Create Document Blueprint needs the access; no other permission carries the note.</summary>
    [Fact]
    public async Task OtherPermission_HasNoNote()
    {
        var verdict = await AskCurrentUserAsync(Delete, isAllowed: true, hasAccess: false);

        Assert.Null(verdict.DocumentBlueprintAccess);
    }

    /// <summary>
    /// A node outside the user's content start nodes is already blocked, with its own reason and remedy; a
    /// blueprint note there ("Allowed here, but…") would contradict the blocked result.
    /// </summary>
    [Fact]
    public async Task BlockedByContentStartNodes_HasNoNote()
    {
        _reach.ForUserAsync(_user, PathOf(_node), PermissionDomain.Content).Returns(new StartNodeReach(
            "Not visible (start nodes)",
            "Outside every start node.",
            [],
            "Start nodes are set in the Users section, on the user group or on the user account. No permission entry can change this."));

        var verdict = await AskCurrentUserAsync(CreateBlueprint, isAllowed: true, hasAccess: false);

        Assert.Equal("Blocked (start nodes)", verdict.Result);
        Assert.Null(verdict.DocumentBlueprintAccess);
    }

    /// <summary>In an all-permissions answer, only the Create Document Blueprint verdict carries the note.</summary>
    [Fact]
    public async Task AllPermissions_OnlyTheBlueprintVerdictHasTheNote()
    {
        _permissions.ResolveAllAsync(_user, _node, _path, null, Arg.Any<CancellationToken>()).Returns(
            new Dictionary<string, EffectivePermission>
            {
                [Delete] = Perm(Delete, isAllowed: true),
                [CreateBlueprint] = Perm(CreateBlueprint, isAllowed: true),
            });
        _reach.HasDocumentBlueprintAccessAsync(_user, null).Returns(false);

        var explanation = Assert.IsType<AccessExplanation>(await RunAsync(new ExplainAccessArgs(ExplainSubject.CurrentUser, _node)));

        var noted = Assert.Single(explanation.Permissions, p => p.DocumentBlueprintAccess is not null);
        Assert.Equal("CreateBlueprint", noted.Permission);
        Assert.Contains("won't appear in the backoffice", noted.DocumentBlueprintAccess, StringComparison.Ordinal);
    }

    /// <summary>
    /// A single user group is judged on its own Document Blueprint start node, so the note names the group and
    /// adds the viewer's caveat that a user combines all their groups.
    /// </summary>
    [Fact]
    public async Task UserGroup_NoBlueprintAccess_NamesTheGroupAndTheCaveat()
    {
        _permissions.ResolveForRoleAsync("writers", _node, _path, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [CreateBlueprint] = Perm(CreateBlueprint, isAllowed: true, role: "writers") });
        _reach.HasDocumentBlueprintAccessAsync(null, "writers").Returns(false);

        var verdict = Assert.IsType<AccessVerdict>(await RunAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, _node, Permission: CreateBlueprint, UserGroup: "Writers")));

        Assert.StartsWith("Allowed here, but this user group has no Document Blueprint access", verdict.DocumentBlueprintAccess, StringComparison.Ordinal);
        Assert.EndsWith(
            "Users get the combined start nodes of all their groups, so ask about a specific user to see the real result.",
            verdict.DocumentBlueprintAccess,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// "Who can create a blueprint here?": groups with no Document Blueprint access of their own keep their
    /// allowed result (a member may get the access from another group) but are listed apart, with a note. All
    /// Users is never listed, and no other permission's roster carries the list.
    /// </summary>
    [Fact]
    public async Task Roster_ListsGroupsWithoutBlueprintAccess_OnTheBlueprintRosterOnly()
    {
        _permissions.ResolveForRoleAsync(Arg.Any<string>(), _node, _path, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(call => new Dictionary<string, EffectivePermission>
            {
                [Delete] = Perm(Delete, isAllowed: true, role: call.ArgAt<string>(0)),
                [CreateBlueprint] = Perm(CreateBlueprint, isAllowed: true, role: call.ArgAt<string>(0)),
            });
        _reach.HasDocumentBlueprintAccessAsync(null, "editors").Returns(true);
        _reach.HasDocumentBlueprintAccessAsync(null, "writers").Returns(false);
        _reach.HasDocumentBlueprintAccessAsync(null, AdvancedPermissionsConstants.EveryoneRoleAlias).Returns(false);

        var report = Assert.IsType<AccessRosterReport>(await RunAsync(new ExplainAccessArgs(ExplainSubject.AllUserGroups, _node)));

        var blueprint = Assert.Single(report.Permissions, r => r.Permission == "CreateBlueprint");
        Assert.Equal(["Writers"], blueprint.NoDocumentBlueprintAccessUserGroups);
        Assert.Contains("Writers", blueprint.AllowedUserGroups);
        Assert.Equal(DocumentBlueprintAnswers.RosterNote, blueprint.DocumentBlueprintNote);

        var delete = Assert.Single(report.Permissions, r => r.Permission == "Delete");
        Assert.Null(delete.NoDocumentBlueprintAccessUserGroups);
        Assert.Null(delete.DocumentBlueprintNote);
    }

    /// <summary>A roster where every group has the access reads exactly as before: no list, no note.</summary>
    [Fact]
    public async Task Roster_EveryGroupHasAccess_AddsNothing()
    {
        _permissions.ResolveForRoleAsync(Arg.Any<string>(), _node, _path, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(call => new Dictionary<string, EffectivePermission>
            {
                [CreateBlueprint] = Perm(CreateBlueprint, isAllowed: true, role: call.ArgAt<string>(0)),
            });
        _reach.HasDocumentBlueprintAccessAsync(null, Arg.Any<string>()).Returns(true);

        var roster = Assert.IsType<AccessRoster>(await RunAsync(
            new ExplainAccessArgs(ExplainSubject.AllUserGroups, _node, Permission: CreateBlueprint)));

        Assert.Null(roster.NoDocumentBlueprintAccessUserGroups);
        Assert.Null(roster.DocumentBlueprintNote);
    }
}
