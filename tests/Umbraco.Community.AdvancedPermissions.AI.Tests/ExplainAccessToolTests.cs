using System.Text.Json;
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

    /// <summary>
    /// The mocked Library element repository, required by the remediator's constructor. This tool serves
    /// the content tree, so it stays unconfigured — the content path must never read it.
    /// </summary>
    private readonly IElementPermissionRepository _elementRepository = Substitute.For<IElementPermissionRepository>();

    /// <summary>The mocked Umbraco user service used to resolve a user's groups for the remediation role set.</summary>
    private readonly IUserService _userService = Substitute.For<IUserService>();

    /// <summary>The mocked lookup guard; allows inspecting others unless a test says otherwise.</summary>
    private readonly IPermissionLookupGuard _lookupGuard = Substitute.For<IPermissionLookupGuard>();

    /// <summary>The mocked content node name lookup; only the by-name tests configure it.</summary>
    private readonly IContentNodeNameResolver _nodeNames = Substitute.For<IContentNodeNameResolver>();

    /// <summary>The mocked user name lookup; only the by-name tests configure it.</summary>
    private readonly IUserNameResolver _userNames = Substitute.For<IUserNameResolver>();

    /// <summary>Builds the tests around a single editors group exposed by the user group service.</summary>
    public ExplainAccessToolTests()
    {
        var editors = Group("editors", "Editors");
        _userGroupService
            .GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(1, new[] { editors }));
        _lookupGuard.CanInspectOthers().Returns(true);
    }

    /// <summary>The real presenter factory, wired over the mocked services; the tool builds one presenter per call.</summary>
    private IPermissionPresenterFactory Presenters => new PermissionPresenterFactory(_entityService, _contentTypeService);

    /// <summary>
    /// The REAL remediation service over the mocked repository and the real pure resolver. The tool wraps
    /// this so the suggest-fix path is exercised end-to-end through genuine re-resolution.
    /// </summary>
    private IPermissionRemediationService Remediation =>
        new PermissionRemediator(new Umbraco.Community.AdvancedPermissions.Core.Services.PermissionResolver(), _repository, _elementRepository);

    /// <summary>Builds the tool under test over the current mocks.</summary>
    /// <returns>A fresh tool instance.</returns>
    private ExplainAccessTool CreateTool() =>
        new(
            _permissions,
            _pathResolver,
            Presenters,
            _userGroupService,
            _securityAccessor,
            _docTypePermissions,
            _contentTypeService,
            _entityService,
            Remediation,
            _userService,
            _lookupGuard,
            TestGuards.NeverBlocked(),
            _nodeNames,
            _userNames);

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
    /// resolves via <see cref="INodePermissionService.ResolveAllAsync"/>.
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
    /// <see cref="INodePermissionService.ResolveAsync"/>.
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
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Permission: verb), CancellationToken.None);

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
    /// Subject=Role with a verb resolves via <see cref="INodePermissionService.ResolveForRoleAsync"/>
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
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: roleAlias, Permission: verb), CancellationToken.None);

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
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: roleAlias), CancellationToken.None);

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
            new ExplainAccessArgs(ExplainSubject.AllUserGroups, nodeKey, Permission: verb), CancellationToken.None);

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
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: Guid.NewGuid(), Permission: AdvancedPermissionsConstants.VerbDelete),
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
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Permission: verb, ResponseFormat: ExplainResponseFormat.Concise),
            CancellationToken.None);
        var conciseVerdict = Assert.IsType<AccessVerdict>(concise);
        Assert.True(conciseVerdict.Reasons.Count <= 1);

        // Reset the substitute return for clarity (same value) and request detailed.
        _permissions
            .ResolveAsync(userKey, nodeKey, path, verb, Arg.Any<CancellationToken>())
            .Returns(Perm(verb, isAllowed: false, "editors", nodeKey));

        var detailed = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Permission: verb, ResponseFormat: ExplainResponseFormat.Detailed),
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
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Permission: verb, SuggestFix: true),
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
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Permission: verb), CancellationToken.None);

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
            new ExplainAccessArgs(ExplainSubject.AllUserGroups, nodeKey, Permission: verb, SuggestFix: true), CancellationToken.None);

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
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: roleAlias, Permission: verb, SuggestFix: true), CancellationToken.None);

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
    [Theory]
    [InlineData(ExplainSubject.User)]
    [InlineData(ExplainSubject.UserGroup)]
    [InlineData(ExplainSubject.AllUserGroups)]
    public async Task OtherSubject_WithoutUsersSection_ReturnsError(ExplainSubject subject)
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        var nodeKey = Guid.NewGuid();

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(subject, nodeKey, UserKey: Guid.NewGuid(), UserGroup: "editors"),
            CancellationToken.None);

        var error = Assert.IsType<AccessError>(result);
        Assert.Equal(
            "Looking up the permissions of other users or user groups needs access to the Users section. You can still ask about your own access.",
            error.Error);
        Assert.Empty(_permissions.ReceivedCalls());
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
            new ExplainAccessArgs(ExplainSubject.CurrentUser, nodeKey, Permission: "Umb.Document.Delete"),
            CancellationToken.None);

        Assert.IsType<AccessVerdict>(result);
    }

    /// <summary>
    /// Live-check finding: the model passes a group's display name ("Editors") as the alias. It must reach
    /// the base package as the real alias, or every permission silently resolves as "nothing allows it".
    /// </summary>
    [Fact]
    public async Task UserGroup_DisplayName_ResolvesToTheAlias()
    {
        var nodeKey = Guid.NewGuid();
        _pathResolver.GetPathFromRoot(nodeKey).Returns(new[] { nodeKey });

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: "Editors"),
            CancellationToken.None);

        await _permissions.Received(1).ResolveForRoleAsync(
            "editors", nodeKey, Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>An unknown user group is refused with the real list instead of being resolved as empty.</summary>
    [Fact]
    public async Task UserGroup_Unknown_ReturnsErrorInsteadOfResolving()
    {
        var nodeKey = Guid.NewGuid();

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: "Marketing"),
            CancellationToken.None);

        Assert.StartsWith("There is no user group called 'Marketing'.", Assert.IsType<AccessError>(result).Error, StringComparison.Ordinal);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>The type-create aspect resolves the display name too, before building its role set.</summary>
    [Fact]
    public async Task TypeCreate_UserGroupDisplayName_ResolvesToTheAlias()
    {
        var nodeKey = Guid.NewGuid();
        _pathResolver.GetPathFromRoot(nodeKey).Returns(new[] { nodeKey });
        _contentTypeService.GetAll().Returns(Array.Empty<IContentType>());

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: "Editors", Aspect: ExplainAspect.TypeCreate),
            CancellationToken.None);

        Assert.IsType<TypeCreateExplanation>(result);
    }

    /// <summary>
    /// Umbraco AI creates its tools once, so anything a tool keeps between calls outlives every change to
    /// the user groups. A group renamed after the first question must show its new name in the next one,
    /// and a group added since must show its name rather than its raw alias (issue #20).
    /// </summary>
    [Fact]
    public async Task AllRoles_SecondCall_SeesRenamedAndAddedGroups()
    {
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        const string verb = "Umb.Document.Publish";
        SetupNode(nodeKey, "Campaign");
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveForRoleAsync(Arg.Any<string>(), nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(call => new Dictionary<string, EffectivePermission>
            {
                [verb] = Perm(verb, isAllowed: true, call.ArgAt<string>(0), nodeKey),
            });

        var tool = (IAITool)CreateTool();
        var args = new ExplainAccessArgs(ExplainSubject.AllUserGroups, nodeKey, Permission: verb);

        var first = Assert.IsType<AccessRoster>(await tool.ExecuteAsync(args, CancellationToken.None));
        Assert.Contains("Editors", first.AllowedUserGroups);

        var renamed = Group("editors", "Content Editors");
        var added = Group("translators", "Translators");
        _userGroupService
            .GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(2, new[] { renamed, added }));

        var second = Assert.IsType<AccessRoster>(await tool.ExecuteAsync(args, CancellationToken.None));
        Assert.Contains("Content Editors", second.AllowedUserGroups);
        Assert.Contains("Translators", second.AllowedUserGroups);
        Assert.DoesNotContain("Editors", second.AllowedUserGroups);
        Assert.DoesNotContain("translators", second.AllowedUserGroups);
    }

    // ── Lookup by name (X4) ───────────────────────────────────────────────────────────────────────
    //
    // Live test 2026-12-07: "Why can't Rita update Blog?" asked from a dashboard got "send me the GUID
    // keys". The copilot has no key away from a document, and editors do not know keys, so the tool takes
    // the page's name and the person's name, username or email.

    /// <summary>A page name is resolved to the node, and the permissions are explained there.</summary>
    [Fact]
    public async Task NodeName_ResolvesToTheNode()
    {
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _nodeNames.ResolveAsync("Blog").Returns(new ContentNodeLookup(nodeKey, null, null));

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, UserGroup: "Editors", NodeName: "Blog"), CancellationToken.None);

        await _permissions.Received(1).ResolveForRoleAsync(
            "editors", nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>An ambiguous page name returns the candidates for the editor to choose from, and resolves nothing.</summary>
    [Fact]
    public async Task NodeName_Ambiguous_ReturnsTheCandidates()
    {
        var candidates = new ContentNodeCandidates("Several", [new ContentNodeCandidate("Blog", "Home", Guid.NewGuid())]);
        _nodeNames.ResolveAsync("Blog").Returns(new ContentNodeLookup(null, candidates, null));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, UserGroup: "Editors", NodeName: "Blog"), CancellationToken.None);

        Assert.Same(candidates, result);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>A page name that matches nothing is relayed as an error.</summary>
    [Fact]
    public async Task NodeName_NotFound_ReturnsTheError()
    {
        _nodeNames.ResolveAsync("Winter sale").Returns(new ContentNodeLookup(null, null, "Not found."));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, UserGroup: "Editors", NodeName: "Winter sale"), CancellationToken.None);

        Assert.Equal("Not found.", Assert.IsType<AccessError>(result).Error);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>A node key, when given, is used as-is: the name is not looked up.</summary>
    [Fact]
    public async Task NodeKey_WinsOverNodeName()
    {
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, nodeKey, UserGroup: "Editors", NodeName: "Blog"), CancellationToken.None);

        await _nodeNames.DidNotReceiveWithAnyArgs().ResolveAsync(default!);
        await _permissions.Received(1).ResolveForRoleAsync(
            "editors", nodeKey, path, Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Without a node key or a page name the tool asks for either, rather than resolving an empty key.</summary>
    [Fact]
    public async Task NoNodeKeyOrName_ReturnsError()
    {
        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.UserGroup, UserGroup: "Editors"), CancellationToken.None);

        Assert.Equal(
            "A nodeKey or nodeName is required to explain access at a content node.",
            Assert.IsType<AccessError>(result).Error);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>A person's name, username or email is resolved to the user, whose access is explained.</summary>
    [Fact]
    public async Task User_ResolvesToTheUser()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _userNames.ResolveAsync("Rita").Returns(new UserLookup(userKey, null, null));

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, User: "Rita"), CancellationToken.None);

        await _permissions.Received(1).ResolveAllAsync(userKey, nodeKey, path, null, Arg.Any<CancellationToken>());
    }

    /// <summary>Two people called Rita: the candidates go back to the editor, and nothing is resolved.</summary>
    [Fact]
    public async Task User_Ambiguous_ReturnsTheCandidates()
    {
        var candidates = new UserCandidates(
            "Several",
            [
                new UserCandidate("Rita", "rita.jansen", "rita.jansen@example.com", Guid.NewGuid()),
                new UserCandidate("Rita", "rita.devries", "rita.devries@example.com", Guid.NewGuid()),
            ]);
        _userNames.ResolveAsync("Rita").Returns(new UserLookup(null, candidates, null));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, Guid.NewGuid(), User: "Rita"), CancellationToken.None);

        Assert.Same(candidates, result);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>A user lookup that finds nothing, or is refused, is relayed as an error.</summary>
    [Fact]
    public async Task User_NotFound_ReturnsTheError()
    {
        _userNames.ResolveAsync("Nobody").Returns(new UserLookup(null, null, "Not found."));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, Guid.NewGuid(), User: "Nobody"), CancellationToken.None);

        Assert.Equal("Not found.", Assert.IsType<AccessError>(result).Error);
        Assert.Empty(_permissions.ReceivedCalls());
    }

    /// <summary>A user key, when given, is used as-is: the name is not looked up.</summary>
    [Fact]
    public async Task UserKey_WinsOverUser()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, User: "Rita"), CancellationToken.None);

        await _userNames.DidNotReceiveWithAnyArgs().ResolveAsync(default!);
        await _permissions.Received(1).ResolveAllAsync(userKey, nodeKey, path, null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// The user argument belongs to the user subject only: asking about yourself never looks anyone up,
    /// so a stray name cannot turn a current-user question into a lookup of someone else.
    /// </summary>
    [Fact]
    public async Task User_IgnoredForCurrentUserSubject()
    {
        var asker = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { nodeKey };
        SetupCurrentUser(asker);
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);

        await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.CurrentUser, nodeKey, User: "Rita"), CancellationToken.None);

        await _userNames.DidNotReceiveWithAnyArgs().ResolveAsync(default!);
        await _permissions.Received(1).ResolveAllAsync(asker, nodeKey, path, null, Arg.Any<CancellationToken>());
    }

    /// <summary>The user subject with neither a key nor a name says both ways to identify the user.</summary>
    [Fact]
    public async Task User_NoKeyOrName_ReturnsError()
    {
        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(
            "A user (their name, username or email) or a userKey is required when explaining access for a specific user.",
            Assert.IsType<AccessError>(result).Error);
    }

    /// <summary>
    /// "Why can't Rita update Blog?": the same call by page name and user name reaches exactly the same
    /// answer as the call by keys.
    /// </summary>
    [Fact]
    public async Task ByNames_ReachesTheSameAnswerAsByKeys()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        var path = new[] { Guid.NewGuid(), nodeKey };
        const string update = "Umb.Document.Update";
        SetupNode(nodeKey, "Blog");
        _pathResolver.GetPathFromRoot(nodeKey).Returns(path);
        _permissions
            .ResolveAsync(userKey, nodeKey, path, update, Arg.Any<CancellationToken>())
            .Returns(Perm(update, isAllowed: false, "editors", nodeKey));
        _nodeNames.ResolveAsync("Blog").Returns(new ContentNodeLookup(nodeKey, null, null));
        _userNames.ResolveAsync("Rita").Returns(new UserLookup(userKey, null, null));

        var byKeys = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, nodeKey, UserKey: userKey, Permission: update), CancellationToken.None);
        var byNames = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, User: "Rita", Permission: update, NodeName: "Blog"), CancellationToken.None);

        Assert.Equal("Denied", Assert.IsType<AccessVerdict>(byKeys).Result);
        Assert.Equal(JsonSerializer.Serialize(byKeys), JsonSerializer.Serialize(byNames));
    }

    /// <summary>The type-create aspect takes the parent's name and the user's name as well.</summary>
    [Fact]
    public async Task TypeCreate_NodeNameAndUser_Resolve()
    {
        var userKey = Guid.NewGuid();
        var nodeKey = Guid.NewGuid();
        _pathResolver.GetPathFromRoot(nodeKey).Returns(new[] { nodeKey });
        _contentTypeService.GetAll().Returns(Array.Empty<IContentType>());
        SetupNode(nodeKey, "Blog");
        _nodeNames.ResolveAsync("Blog").Returns(new ContentNodeLookup(nodeKey, null, null));
        _userNames.ResolveAsync("rita@example.com").Returns(new UserLookup(userKey, null, null));

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new ExplainAccessArgs(ExplainSubject.User, Aspect: ExplainAspect.TypeCreate, NodeName: "Blog", User: "rita@example.com"),
            CancellationToken.None);

        Assert.Equal("Blog", Assert.IsType<TypeCreateExplanation>(result).Node);
        await _userNames.Received(1).ResolveAsync("rita@example.com");
    }

    /// <summary>
    /// The keys are optional in the schema the model fills in, and the name arguments are offered: a key
    /// the model is told it must supply is a key it asks the editor for.
    /// </summary>
    [Fact]
    public void Schema_KeysAreOptional_NamesAreOffered()
    {
        var schema = Microsoft.Extensions.AI.AIJsonUtilities.CreateJsonSchema(
            typeof(ExplainAccessArgs),
            description: null,
            hasDefaultValue: false,
            defaultValue: null,
            serializerOptions: global::Umbraco.AI.Core.Constants.DefaultJsonSerializerOptions);

        var properties = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        var required = schema.TryGetProperty("required", out var r)
            ? r.EnumerateArray().Select(e => e.GetString()).ToList()
            : [];

        Assert.Contains("nodeName", properties);
        Assert.Contains("user", properties);
        Assert.DoesNotContain("nodeKey", required);
        Assert.DoesNotContain("userKey", required);
    }
}
