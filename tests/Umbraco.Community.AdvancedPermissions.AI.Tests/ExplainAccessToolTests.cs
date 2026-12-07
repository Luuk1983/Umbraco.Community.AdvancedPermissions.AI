using System.Text.Json;
using NSubstitute;
using Umbraco.Cms.Core.Cache;
using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.AI.Tools;
using Umbraco.Community.AdvancedPermissions.Core.Constants;
using Umbraco.Community.AdvancedPermissions.Core.Interfaces;
using Umbraco.Community.AdvancedPermissions.Core.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for the consolidated <see cref="ExplainAccessTool"/>. Each scenario is invoked through the
/// public <see cref="IAITool.ExecuteAsync(object?, System.Threading.CancellationToken)"/> entry point so
/// the real <see cref="AIToolBase{TArgs}"/> base-class plumbing (argument cast + dispatch) is exercised.
/// The tool wraps a real <see cref="PermissionPresenter"/> over mocked Umbraco services so the friendly
/// mapping is exercised end-to-end and the no-raw-identifiers guarantee can be asserted.
/// </summary>
public sealed class ExplainAccessToolTests
{
    /// <summary>The mocked permission service the tool delegates resolution to.</summary>
    private readonly IAdvancedPermissionService _permissions = Substitute.For<IAdvancedPermissionService>();

    /// <summary>The mocked path resolver the tool uses to build the root-to-node key path.</summary>
    private readonly IContentPathResolver _pathResolver = Substitute.For<IContentPathResolver>();

    /// <summary>The mocked user group service backing the real presenter and role enumeration.</summary>
    private readonly IUserGroupService _userGroupService = Substitute.For<IUserGroupService>();

    /// <summary>The mocked entity service backing the real presenter.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The mocked content-type service backing the real presenter and the type-create aspect.</summary>
    private readonly IContentTypeService _contentTypeService = Substitute.For<IContentTypeService>();

    /// <summary>The mocked doc-type permission service the tool delegates type-create resolution to.</summary>
    private readonly IDocTypePermissionService _docTypePermissions = Substitute.For<IDocTypePermissionService>();

    /// <summary>The mocked backoffice security accessor used to resolve the current user.</summary>
    private readonly IBackOfficeSecurityAccessor _securityAccessor = Substitute.For<IBackOfficeSecurityAccessor>();

    /// <summary>The mocked repository backing the REAL remediation service used by the tool.</summary>
    private readonly IAdvancedPermissionRepository _repository = Substitute.For<IAdvancedPermissionRepository>();

    /// <summary>The mocked Umbraco user service used to resolve a user's groups for the remediation role set.</summary>
    private readonly IUserService _userService = Substitute.For<IUserService>();

    /// <summary>The mocked lookup guard; allows inspecting others unless a test says otherwise.</summary>
    private readonly IPermissionLookupGuard _lookupGuard = TestGuards.AllowAll();

    /// <summary>Builds the tests around a single editors group exposed by the user group service.</summary>
    public ExplainAccessToolTests()
    {
        var editors = Group("editors", "Editors");
        _userGroupService
            .GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(1, new[] { editors }));
    }

    /// <summary>The presenter under test, wired over the mocked services.</summary>
    private IPermissionPresenter Presenter => new PermissionPresenter(_userGroupService, _entityService, _contentTypeService, AppCaches.NoCache);

    /// <summary>
    /// The REAL remediation service over the mocked repository and the real pure resolver. The tool wraps
    /// this so the suggest-fix path is exercised end-to-end through genuine re-resolution.
    /// </summary>
    private IPermissionRemediationService Remediation =>
        new PermissionRemediator(new Umbraco.Community.AdvancedPermissions.Core.Services.PermissionResolver(), _repository);

    /// <summary>Builds the tool under test over the current mocks.</summary>
    /// <returns>A fresh tool instance.</returns>
    private ExplainAccessTool CreateTool() =>
        new(
            _permissions,
            _pathResolver,
            Presenter,
            _userGroupService,
            _securityAccessor,
            _docTypePermissions,
            _contentTypeService,
            _entityService,
            Remediation,
            _userService,
            _lookupGuard,
            TestGuards.NeverBlocked());

    /// <summary>Builds a mocked user group exposing the given alias and display name.</summary>
    /// <param name="alias">The alias the group should report.</param>
    /// <param name="name">The display name the group should report.</param>
    /// <returns>A substitute user group.</returns>
    private static IUserGroup Group(string alias, string name)
    {
        var group = Substitute.For<IUserGroup>();
        group.Alias.Returns(alias);
        group.Name.Returns(name);
        return group;
    }

    /// <summary>Configures the entity service so a node key resolves to a content name.</summary>
    /// <param name="key">The node key.</param>
    /// <param name="name">The name to report.</param>
    private void SetupNode(Guid key, string name)
    {
        var entity = Substitute.For<IEntitySlim>();
        entity.Name.Returns(name);
        _entityService.Get(key, UmbracoObjectTypes.Document).Returns(entity);
    }

    /// <summary>Configures the backoffice security accessor to report a current user with the given key.</summary>
    /// <param name="userKey">The current user's key.</param>
    private void SetupCurrentUser(Guid userKey)
    {
        var user = Substitute.For<IUser>();
        user.Key.Returns(userKey);
        var security = Substitute.For<IBackOfficeSecurity>();
        security.CurrentUser.Returns(user);
        _securityAccessor.BackOfficeSecurity.Returns(security);
    }

    /// <summary>
    /// Configures the user service so the given user resolves to a member of the given group aliases.
    /// Mirrors how the tool builds the remediation role set (groups plus the implicit All Users role).
    /// </summary>
    /// <param name="userKey">The user key.</param>
    /// <param name="groupAliases">The group aliases the user belongs to.</param>
    private void SetupUserGroups(Guid userKey, params string[] groupAliases)
    {
        var user = Substitute.For<IUser>();
        var groups = groupAliases.Select(alias =>
        {
            var group = Substitute.For<IReadOnlyUserGroup>();
            group.Alias.Returns(alias);
            return group;
        }).ToArray();
        user.Groups.Returns(groups);
        _userService.GetAsync(userKey).Returns(user);
    }

    /// <summary>Configures the repository to return the given entries for any roles+nodes read.</summary>
    /// <param name="entries">The stored entries to return.</param>
    private void SetupStoredEntries(params AdvancedPermissionEntry[] entries) =>
        _repository
            .GetByRolesAndNodesAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(entries);

    /// <summary>Builds an effective permission with a two-line reasoning chain (override + base).</summary>
    /// <param name="verb">The verb the permission applies to.</param>
    /// <param name="isAllowed">Whether the permission is allowed.</param>
    /// <param name="role">The contributing role alias.</param>
    /// <param name="nodeKey">The node the contributing entry was set on.</param>
    /// <returns>An effective permission with two reasoning lines.</returns>
    private static EffectivePermission Perm(string verb, bool isAllowed, string role, Guid nodeKey) =>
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
                    SourceNodeKey: nodeKey,
                    SourceScope: PermissionScope.ThisNodeOnly,
                    IsFromGroupDefault: false),
                new PermissionReasoning(
                    AdvancedPermissionsConstants.EveryoneRoleAlias,
                    PermissionState.Allow,
                    IsExplicit: false,
                    SourceNodeKey: nodeKey,
                    SourceScope: PermissionScope.ThisNodeAndDescendants,
                    IsFromGroupDefault: false),
            ]);

    /// <summary>Asserts that a serialized object leaks none of the raw identifiers.</summary>
    /// <param name="value">The object to serialize and inspect.</param>
    /// <param name="nodeKey">The node key whose GUID must not appear.</param>
    private static void AssertNoRawIdentifiers(object value, Guid nodeKey)
    {
        var json = JsonSerializer.Serialize(value);
        Assert.DoesNotContain("$everyone", json);
        Assert.DoesNotContain("Umb.Document.", json);
        Assert.DoesNotContain("ThisNodeOnly", json);
        Assert.DoesNotContain("ThisNodeAndDescendants", json);
        Assert.DoesNotContain("DescendantsOnly", json);
        Assert.DoesNotContain(nodeKey.ToString(), json);
    }

    /// <summary>
    /// Subject=User with no verb returns a friendly <see cref="AccessExplanation"/> over all verbs and
    /// resolves via <see cref="IAdvancedPermissionService.ResolveAllAsync"/>.
    /// </summary>
    [Fact]
    public async Task User_NoVerb_ReturnsFriendlyExplanation()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        SetupNode(nodeKey, "Homepage");

        var resolved = new Dictionary<string, EffectivePermission>
        {
            ["Umb.Document.Read"] = Perm("Umb.Document.Read", isAllowed: true, "editors", nodeKey),
            ["Umb.Document.Delete"] = Perm("Umb.Document.Delete", isAllowed: false, AdvancedPermissionsConstants.EveryoneRoleAlias, nodeKey),
        };

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAllAsync(userKey, nodeKey, path, null, Arg.Any<CancellationToken>())
            .Returns(resolved);

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey), CancellationToken.None);

        var explanation = Assert.IsType<AccessExplanation>(result);
        Assert.Equal("Homepage", explanation.Node);
        Assert.Contains(explanation.Permissions, p => p.Permission == "Read" && p.Result == "Allowed");
        Assert.Contains(explanation.Permissions, p => p.Permission == "Delete" && p.Result == "Denied");
        AssertNoRawIdentifiers(explanation, nodeKey);

        await _permissions.Received(1).ResolveAllAsync(userKey, nodeKey, path, null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Subject=User with a verb returns a single friendly <see cref="AccessVerdict"/> and resolves via
    /// <see cref="IAdvancedPermissionService.ResolveAsync"/>.
    /// </summary>
    [Fact]
    public async Task User_WithVerb_ReturnsFriendlyVerdict()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "Homepage");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>())
            .Returns(Perm(verb, isAllowed: false, "editors", nodeKey));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Verb: verb), CancellationToken.None);

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.Equal("Publish", verdict.Permission);
        Assert.Equal("Denied", verdict.Result);
        Assert.Equal("Editors", verdict.Reasons[0].UserGroup);
        AssertNoRawIdentifiers(verdict, nodeKey);

        await _permissions.Received(1).ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Subject=User missing the user key returns a friendly <see cref="AccessError"/> and never throws or
    /// touches the permission service.
    /// </summary>
    [Fact]
    public async Task User_MissingUserKey_ReturnsError()
    {
        var nodeKey = Guid.NewGuid();

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey), CancellationToken.None);

        var error = Assert.IsType<AccessError>(result);
        Assert.False(string.IsNullOrWhiteSpace(error.Error));
        await _permissions.DidNotReceive().ResolveAllAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Subject=CurrentUser resolves the user from the backoffice security accessor and explains as for a user.
    /// </summary>
    [Fact]
    public async Task CurrentUser_ResolvesFromSecurityAccessor()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        SetupNode(nodeKey, "Homepage");
        SetupCurrentUser(userKey);

        var resolved = new Dictionary<string, EffectivePermission>
        {
            ["Umb.Document.Publish"] = Perm("Umb.Document.Publish", isAllowed: false, "editors", nodeKey),
        };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAllAsync(userKey, nodeKey, path, null, Arg.Any<CancellationToken>())
            .Returns(resolved);

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.CurrentUser, nodeKey), CancellationToken.None);

        var explanation = Assert.IsType<AccessExplanation>(result);
        Assert.Contains(explanation.Permissions, p => p.Permission == "Publish" && p.Result == "Denied");
        AssertNoRawIdentifiers(explanation, nodeKey);
        await _permissions.Received(1).ResolveAllAsync(userKey, nodeKey, path, null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Subject=CurrentUser with no authenticated user returns a friendly <see cref="AccessError"/> and never throws.
    /// </summary>
    [Fact]
    public async Task CurrentUser_NoAuthenticatedUser_ReturnsError()
    {
        var nodeKey = Guid.NewGuid();
        _securityAccessor.BackOfficeSecurity.Returns((IBackOfficeSecurity?)null);

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.CurrentUser, nodeKey), CancellationToken.None);

        var error = Assert.IsType<AccessError>(result);
        Assert.False(string.IsNullOrWhiteSpace(error.Error));
    }

    /// <summary>
    /// Subject=Role with a verb resolves via <see cref="IAdvancedPermissionService.ResolveForRoleAsync"/>
    /// with a single-element verb set and returns a single friendly verdict.
    /// </summary>
    [Fact]
    public async Task Role_WithVerb_ReturnsFriendlyVerdict()
    {
        const string roleAlias = "editors";
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "News");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveForRoleAsync(
                roleAlias,
                nodeKey,
                path,
                Arg.Is<IEnumerable<string>>(v => v != null && v.SequenceEqual(new[] { verb })),
                Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [verb] = Perm(verb, isAllowed: false, roleAlias, nodeKey) });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroupAlias: roleAlias, Verb: verb), CancellationToken.None);

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.Equal("Publish", verdict.Permission);
        Assert.Equal("Denied", verdict.Result);
        AssertNoRawIdentifiers(verdict, nodeKey);
    }

    /// <summary>
    /// Subject=Role with no verb resolves all verbs and returns a friendly explanation.
    /// </summary>
    [Fact]
    public async Task Role_NoVerb_ReturnsFriendlyExplanation()
    {
        const string roleAlias = "editors";
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        SetupNode(nodeKey, "News");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveForRoleAsync(roleAlias, nodeKey, path, null, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                ["Umb.Document.Read"] = Perm("Umb.Document.Read", isAllowed: true, roleAlias, nodeKey),
            });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroupAlias: roleAlias), CancellationToken.None);

        var explanation = Assert.IsType<AccessExplanation>(result);
        Assert.Equal("News", explanation.Node);
        Assert.Contains(explanation.Permissions, p => p.Permission == "Read" && p.Result == "Allowed");
        AssertNoRawIdentifiers(explanation, nodeKey);
        await _permissions.Received(1).ResolveForRoleAsync(roleAlias, nodeKey, path, null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Subject=Role missing the role alias returns a friendly <see cref="AccessError"/> and never throws.
    /// </summary>
    [Fact]
    public async Task Role_MissingRoleAlias_ReturnsError()
    {
        var nodeKey = Guid.NewGuid();

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey), CancellationToken.None);

        var error = Assert.IsType<AccessError>(result);
        Assert.False(string.IsNullOrWhiteSpace(error.Error));
    }

    /// <summary>
    /// Subject=AllRoles with a verb enumerates every assignable role (groups plus All Users) and
    /// partitions them into allowed/denied friendly rosters with no raw identifiers.
    /// </summary>
    [Fact]
    public async Task AllRoles_WithVerb_PartitionsRolesByAllowState()
    {
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "Campaign");

        var editors = Group("editors", "Editors");
        var writers = Group("writers", "Writers");
        _userGroupService
            .GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(2, new[] { editors, writers }));

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);

        _permissions
            .ResolveForRoleAsync("editors", nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [verb] = Perm(verb, isAllowed: true, "editors", nodeKey) });
        _permissions
            .ResolveForRoleAsync("writers", nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [verb] = Perm(verb, isAllowed: false, "writers", nodeKey) });
        _permissions
            .ResolveForRoleAsync(AdvancedPermissionsConstants.EveryoneRoleAlias, nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [verb] = Perm(verb, isAllowed: false, AdvancedPermissionsConstants.EveryoneRoleAlias, nodeKey) });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.AllUserGroups, nodeKey, Verb: verb), CancellationToken.None);

        var roster = Assert.IsType<AccessRoster>(result);
        Assert.Equal("Publish", roster.Permission);
        Assert.Equal("Campaign", roster.Node);
        Assert.Contains("Editors", roster.AllowedUserGroups);
        Assert.Contains("Writers", roster.DeniedUserGroups);
        Assert.Contains(AdvancedPermissionsConstants.EveryoneRoleDisplayName, roster.DeniedUserGroups);
        Assert.DoesNotContain("Editors", roster.DeniedUserGroups);

        var json = JsonSerializer.Serialize(roster);
        Assert.DoesNotContain("$everyone", json);
        Assert.DoesNotContain("Umb.Document.", json);
        Assert.DoesNotContain(nodeKey.ToString(), json);
    }

    /// <summary>
    /// The ancestor chain is resolved on every call anyway (the resolver needs it), so it is returned
    /// rather than discarded. Without it the copilot cannot answer "why can I delete this but not its
    /// parent?" using our own tools — it has to go hunting through the content tools for the parent, which
    /// is where both Haiku and Opus derailed. The keys let it call straight back into this tool.
    /// </summary>
    [Fact]
    public async Task SingleVerb_ReturnsAncestorChainWithNamesAndKeys()
    {
        var rootKey = Guid.NewGuid();
        var parentKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        SetupNode(rootKey, "Home");
        SetupNode(parentKey, "People");
        SetupNode(nodeKey, "Lee Kelleher");

        var path = new[] { rootKey, parentKey, nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(Arg.Any<Guid>(), nodeKey, path, AdvancedPermissionsConstants.VerbDelete, Arg.Any<CancellationToken>())
            .Returns(Perm(AdvancedPermissionsConstants.VerbDelete, isAllowed: true, "admins", nodeKey));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: Guid.NewGuid(), Verb: AdvancedPermissionsConstants.VerbDelete),
            CancellationToken.None);

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.NotNull(verdict.Ancestors);

        // Nearest-last, and the node itself is never included — only what is above it.
        Assert.Equal(["Home", "People"], verdict.Ancestors!.Select(a => a.Name));
        Assert.Equal(parentKey, verdict.Ancestors[^1].Key);
        Assert.DoesNotContain(verdict.Ancestors, a => a.Key == nodeKey);
    }

    /// <summary>
    /// The all-permissions explanation carries the same chain, so a comparison works whether or not a
    /// single permission was focused.
    /// </summary>
    [Fact]
    public async Task AllVerbs_ExplanationCarriesAncestorChain()
    {
        var parentKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        SetupNode(parentKey, "People");
        SetupNode(nodeKey, "Lee Kelleher");

        var path = new[] { parentKey, nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAllAsync(Arg.Any<Guid>(), nodeKey, path, null, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                ["Umb.Document.Delete"] = Perm("Umb.Document.Delete", isAllowed: true, "admins", nodeKey),
            });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: Guid.NewGuid()), CancellationToken.None);

        var explanation = Assert.IsType<AccessExplanation>(result);
        var parent = Assert.Single(explanation.Ancestors);
        Assert.Equal("People", parent.Name);
        Assert.Equal(parentKey, parent.Key);
    }

    /// <summary>
    /// A root-level node has nothing above it, so the chain is empty rather than absent or containing the
    /// virtual-root sentinel — the copilot must not offer a parent that does not exist.
    /// </summary>
    [Fact]
    public async Task RootLevelNode_HasEmptyAncestorChain()
    {
        var nodeKey = Guid.NewGuid();
        SetupNode(nodeKey, "Home");

        var path = new[] { nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAllAsync(Arg.Any<Guid>(), nodeKey, path, null, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                ["Umb.Document.Delete"] = Perm("Umb.Document.Delete", isAllowed: true, "admins", nodeKey),
            });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: Guid.NewGuid()), CancellationToken.None);

        Assert.Empty(Assert.IsType<AccessExplanation>(result).Ancestors);
    }

    /// <summary>
    /// Subject=AllRoles with no verb returns a per-action roster report covering every evaluated action.
    /// </summary>
    [Fact]
    public async Task AllRoles_NoVerb_ReturnsPerActionRosters()
    {
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        SetupNode(nodeKey, "Campaign");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);

        // editors: can read, cannot delete.
        _permissions
            .ResolveForRoleAsync("editors", nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                ["Umb.Document.Read"] = Perm("Umb.Document.Read", isAllowed: true, "editors", nodeKey),
                ["Umb.Document.Delete"] = Perm("Umb.Document.Delete", isAllowed: false, "editors", nodeKey),
            });
        // $everyone: cannot read, cannot delete.
        _permissions
            .ResolveForRoleAsync(AdvancedPermissionsConstants.EveryoneRoleAlias, nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission>
            {
                ["Umb.Document.Read"] = Perm("Umb.Document.Read", isAllowed: false, AdvancedPermissionsConstants.EveryoneRoleAlias, nodeKey),
                ["Umb.Document.Delete"] = Perm("Umb.Document.Delete", isAllowed: false, AdvancedPermissionsConstants.EveryoneRoleAlias, nodeKey),
            });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.AllUserGroups, nodeKey), CancellationToken.None);

        var report = Assert.IsType<AccessRosterReport>(result);
        Assert.Equal("Campaign", report.Node);
        var read = Assert.Single(report.Permissions, a => a.Permission == "Read");
        Assert.Contains("Editors", read.AllowedUserGroups);
        Assert.Contains(AdvancedPermissionsConstants.EveryoneRoleDisplayName, read.DeniedUserGroups);
        var delete = Assert.Single(report.Permissions, a => a.Permission == "Delete");
        Assert.Contains("Editors", delete.DeniedUserGroups);

        var json = JsonSerializer.Serialize(report);
        Assert.DoesNotContain("$everyone", json);
        Assert.DoesNotContain("Umb.Document.", json);
        Assert.DoesNotContain(nodeKey.ToString(), json);
    }

    /// <summary>
    /// Concise format trims each verdict to at most one summarized reason, while Detailed keeps the full
    /// reasoning chain.
    /// </summary>
    [Fact]
    public async Task ResponseFormat_ConciseTrimsReasons_DetailedKeepsChain()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "Homepage");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>())
            .Returns(Perm(verb, isAllowed: false, "editors", nodeKey));

        var concise = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Verb: verb, ResponseFormat: ExplainResponseFormat.Concise),
            CancellationToken.None);
        var conciseVerdict = Assert.IsType<AccessVerdict>(concise);
        Assert.True(conciseVerdict.Reasons.Count <= 1);

        // Reset the substitute return for clarity (same value) and request detailed.
        _permissions
            .ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>())
            .Returns(Perm(verb, isAllowed: false, "editors", nodeKey));

        var detailed = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Verb: verb, ResponseFormat: ExplainResponseFormat.Detailed),
            CancellationToken.None);
        var detailedVerdict = Assert.IsType<AccessVerdict>(detailed);
        Assert.Equal(2, detailedVerdict.Reasons.Count);
    }

    /// <summary>Creates a node-level entry for the suggest-fix fixtures.</summary>
    /// <param name="nodeKey">The node the entry applies to.</param>
    /// <param name="role">The role alias.</param>
    /// <param name="verb">The verb the entry grants or denies.</param>
    /// <param name="state">Allow or Deny.</param>
    /// <param name="scope">The scope.</param>
    /// <returns>The entry.</returns>
    private static AdvancedPermissionEntry StoreEntry(Guid nodeKey, string role, string verb, PermissionState state, PermissionScope scope) =>
        new(Guid.NewGuid(), nodeKey, role, verb, state, scope);

    /// <summary>
    /// SuggestFix=true on a denied verb attaches CONFIRMED friendly remediations: for an explicit Deny
    /// suppressing an underlying Allow, "remove the Deny" and "override Allow" are offered, "add a plain
    /// Allow" is NOT, and the output leaks no raw identifiers.
    /// </summary>
    [Fact]
    public async Task User_SuggestFix_DeniedExplicit_AttachesConfirmedRemediations()
    {
        var userKey = Guid.NewGuid();
        var root = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { root, nodeKey };
        const string verb = "Umb.Document.Delete";
        SetupNode(nodeKey, "News");
        SetupUserGroups(userKey, "editors");

        // The verdict the tool shows for the verb (mocked service) — denied.
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>())
            .Returns(Perm(verb, isAllowed: false, "editors", nodeKey));

        // The stored entries the REAL remediation service re-resolves against: an explicit Deny on the
        // node for editors, suppressing an underlying All Users Allow.
        SetupStoredEntries(
            StoreEntry(nodeKey, "editors", verb, PermissionState.Deny, PermissionScope.ThisNodeOnly),
            StoreEntry(AdvancedPermissionsConstants.VirtualRootNodeKey, AdvancedPermissionsConstants.EveryoneRoleAlias, verb, PermissionState.Allow, PermissionScope.ThisNodeAndDescendants));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Verb: verb, SuggestFix: true),
            CancellationToken.None);

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.Equal("Denied", verdict.Result);
        Assert.NotNull(verdict.Remediations);
        Assert.NotEmpty(verdict.Remediations!);

        // Confirmed fixes: a "Remove" and an "Override" — never a plain "Add" on the node.
        Assert.Contains(verdict.Remediations!, r => r.Action == "Remove");
        Assert.Contains(verdict.Remediations!, r => r.Action == "Override");
        Assert.DoesNotContain(verdict.Remediations!, r => r.Action == "Add");

        AssertNoRawIdentifiers(verdict, nodeKey);
    }

    /// <summary>SuggestFix defaults to false, so no remediations are attached to a denied verdict.</summary>
    [Fact]
    public async Task User_SuggestFixFalse_AttachesNoRemediations()
    {
        var userKey = Guid.NewGuid();
        var root = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { root, nodeKey };
        const string verb = "Umb.Document.Delete";
        SetupNode(nodeKey, "News");
        SetupUserGroups(userKey, "editors");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>())
            .Returns(Perm(verb, isAllowed: false, "editors", nodeKey));
        SetupStoredEntries(StoreEntry(nodeKey, "editors", verb, PermissionState.Deny, PermissionScope.ThisNodeOnly));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Verb: verb), CancellationToken.None);

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.Null(verdict.Remediations);
        // The remediation service is never consulted when the flag is off.
        await _repository.DidNotReceive().GetByRolesAndNodesAsync(
            Arg.Any<IEnumerable<string>>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// SuggestFix is ignored for the all-roles subject — there is no single role set to simulate, so the
    /// roster is returned with no remediation and the remediation service is never consulted.
    /// </summary>
    [Fact]
    public async Task AllRoles_SuggestFix_ProducesNoRemediations()
    {
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "Campaign");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveForRoleAsync(Arg.Any<string>(), nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [verb] = Perm(verb, isAllowed: false, "editors", nodeKey) });

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.AllUserGroups, nodeKey, Verb: verb, SuggestFix: true), CancellationToken.None);

        // All-roles returns a roster, never a verdict-with-remediation.
        Assert.IsType<AccessRoster>(result);
        await _repository.DidNotReceive().GetByRolesAndNodesAsync(
            Arg.Any<IEnumerable<string>>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Role subject with SuggestFix=true simulates with the single-role set (excluding All Users) and
    /// attaches a confirmed remediation for an inherited Deny.
    /// </summary>
    [Fact]
    public async Task Role_SuggestFix_DeniedImplicit_AttachesRemediation()
    {
        const string roleAlias = "editors";
        var root = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { root, parent, nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "News");

        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveForRoleAsync(
                roleAlias, nodeKey, path,
                Arg.Is<IEnumerable<string>>(v => v != null && v.SequenceEqual(new[] { verb })),
                Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, EffectivePermission> { [verb] = Perm(verb, isAllowed: false, roleAlias, nodeKey) });

        // Inherited Deny from the parent for the role only.
        SetupStoredEntries(StoreEntry(parent, roleAlias, verb, PermissionState.Deny, PermissionScope.ThisNodeAndDescendants));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroupAlias: roleAlias, Verb: verb, SuggestFix: true), CancellationToken.None);

        var verdict = Assert.IsType<AccessVerdict>(result);
        Assert.NotNull(verdict.Remediations);
        Assert.Contains(verdict.Remediations!, r => r.Action == "Add");
        AssertNoRawIdentifiers(verdict, nodeKey);
    }

    /// <summary>
    /// Without Users-section access, asking about another user, a user group or every user group is
    /// refused before anything is resolved — the base package gates its Access Viewer the same way.
    /// </summary>
    /// <param name="subject">A subject other than the asker.</param>
    /// <param name="aspect">The aspect asked about; the gate applies to both.</param>
    [Theory]
    [InlineData(ExplainSubject.User, ExplainAspect.Node)]
    [InlineData(ExplainSubject.UserGroup, ExplainAspect.Node)]
    [InlineData(ExplainSubject.AllUserGroups, ExplainAspect.Node)]
    [InlineData(ExplainSubject.User, ExplainAspect.TypeCreate)]
    [InlineData(ExplainSubject.UserGroup, ExplainAspect.TypeCreate)]
    [InlineData(ExplainSubject.AllUserGroups, ExplainAspect.TypeCreate)]
    public async Task OtherSubject_WithoutUsersSection_ReturnsError(ExplainSubject subject, ExplainAspect aspect)
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        var nodeKey = Guid.NewGuid();

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(subject, nodeKey, UserKey: Guid.NewGuid(), UserGroupAlias: "editors", Aspect: aspect),
            CancellationToken.None);

        var error = Assert.IsType<AccessError>(result);
        Assert.Equal(
            "Looking up the permissions of other users or user groups needs access to the Users section. You can still ask about your own access.",
            error.Error);
        Assert.Empty(_permissions.ReceivedCalls());
        Assert.Empty(_docTypePermissions.ReceivedCalls());
    }

    /// <summary>The asker's own access stays answerable without Users-section access.</summary>
    [Fact]
    public async Task CurrentUser_WithoutUsersSection_StillAnswers()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        SetupNode(nodeKey, "Homepage");
        SetupCurrentUser(userKey);
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(userKey, nodeKey, path, "Umb.Document.Delete", Arg.Any<CancellationToken>())
            .Returns(Perm("Umb.Document.Delete", isAllowed: true, "editors", nodeKey));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.CurrentUser, nodeKey, Verb: "Umb.Document.Delete"),
            CancellationToken.None);

        Assert.IsType<AccessVerdict>(result);
    }

    /// <summary>The description tells the model about the Users-section rule, so it can explain a refusal.</summary>
    [Fact]
    public void Description_StatesTheUsersSectionRule() =>
        Assert.Contains("Users section", CreateTool().Description, StringComparison.Ordinal);

    /// <summary>
    /// Live-check finding (v18): the model passes a group's display name ("Editors") as the alias. It must
    /// reach the base package as the real alias, or every permission silently resolves as "nothing allows it".
    /// </summary>
    [Fact]
    public async Task UserGroupByDisplayName_ResolvesBeforeLookup()
    {
        var nodeKey = Guid.NewGuid();
        _pathResolver.GetPathFromRoot(nodeKey).Returns(new[] { nodeKey });

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroupAlias: "Editors"),
            CancellationToken.None);

        await _permissions.Received(1).ResolveForRoleAsync(
            "editors", nodeKey, Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>An unknown user group is refused with the real list instead of being resolved as empty.</summary>
    [Fact]
    public async Task UnknownUserGroup_ReturnsErrorWithoutLookup()
    {
        var nodeKey = Guid.NewGuid();

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroupAlias: "Marketing"),
            CancellationToken.None);

        Assert.StartsWith("There is no user group called 'Marketing'.", Assert.IsType<AccessError>(result).Error, StringComparison.Ordinal);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>The type-create aspect resolves the display name too, before building its user group set.</summary>
    [Fact]
    public async Task TypeCreate_UserGroupByDisplayName_ResolvesBeforeLookup()
    {
        var nodeKey = Guid.NewGuid();
        var contentTypeKey = Guid.NewGuid();
        _pathResolver.GetPathFromRoot(nodeKey).Returns(new[] { nodeKey });

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroupAlias: "Editors", Aspect: ExplainAspect.TypeCreate, ContentTypeKey: contentTypeKey),
            CancellationToken.None);

        await _docTypePermissions.Received(1).ResolveCreateForRolesAsync(
            Arg.Is<IReadOnlyList<string>>(r => r.Contains("editors") && !r.Contains("Editors")),
            Arg.Any<IReadOnlyList<Guid>>(),
            contentTypeKey,
            Arg.Any<CancellationToken>());
    }
}
