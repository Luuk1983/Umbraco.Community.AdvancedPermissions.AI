using System.Text.Json;
using NSubstitute;
using Umbraco.AI.Core.Tools;
using Umbraco.Cms.Core;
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
/// Unit tests for <see cref="AuditPermissionsTool"/>. The tool is invoked through the public
/// <see cref="IAITool.ExecuteAsync(object?, System.Threading.CancellationToken)"/> entry point so the
/// real <see cref="AIToolBase{TArgs}"/> base-class plumbing (argument cast + dispatch) is exercised.
/// A real <see cref="PermissionPresenter"/> wraps mocked Umbraco services so the friendly projection is
/// exercised and the no-raw-identifiers guarantee can be asserted.
/// </summary>
public sealed class AuditPermissionsToolTests
{
    /// <summary>The mocked repository the tool loads role-wide entries from.</summary>
    private readonly IAdvancedPermissionRepository _repository = Substitute.For<IAdvancedPermissionRepository>();

    /// <summary>
    /// The mocked Library element repository. Every test here audits the content domain, so it stays
    /// unconfigured on purpose — the content path must never read it. Cross-domain behaviour is covered
    /// by <see cref="AuditPermissionsDomainTests"/>.
    /// </summary>
    private readonly IElementPermissionRepository _elementRepository = Substitute.For<IElementPermissionRepository>();

    /// <summary>The mocked create-filter repository, used only by the element-type domain.</summary>
    private readonly IDocTypePermissionRepository _docTypeRepository = Substitute.For<IDocTypePermissionRepository>();

    /// <summary>The mocked Library tree reader, used only by the Library domain.</summary>
    private readonly IElementTreeResolver _treeResolver = Substitute.For<IElementTreeResolver>();

    /// <summary>The mocked analyzer the tool delegates the audit to.</summary>
    private readonly IPermissionAuditAnalyzer _analyzer = Substitute.For<IPermissionAuditAnalyzer>();

    /// <summary>
    /// Builds the tool under test over the current mocks, with a REAL presenter so the friendly
    /// projection is exercised end-to-end.
    /// </summary>
    /// <returns>A fresh tool instance.</returns>
    private AuditPermissionsTool CreateTool() =>
        new(
            _repository,
            _elementRepository,
            _docTypeRepository,
            _analyzer,
            new PermissionPresenter(_userGroupService, _entityService, _contentTypeService),
            _entityService,
            _treeResolver,
            _userGroupService,
            _lookupGuard,
            TestGuards.NeverBlocked());

    /// <summary>The mocked user group service backing the real presenter.</summary>
    private readonly IUserGroupService _userGroupService = Substitute.For<IUserGroupService>();

    /// <summary>The mocked entity service backing the real presenter.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The mocked content-type service backing the real presenter.</summary>
    private readonly IContentTypeService _contentTypeService = Substitute.For<IContentTypeService>();

    /// <summary>The mocked lookup guard; allows auditing unless a test says otherwise.</summary>
    private readonly IPermissionLookupGuard _lookupGuard = TestGuards.AllowAll();

    /// <summary>
    /// Initializes the test fixture with a benign default user-group page so the real presenter's
    /// role-name lookup does not dereference a null result. Individual tests override it where needed.
    /// </summary>
    public AuditPermissionsToolTests()
    {
        _userGroupService
            .GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(0, Array.Empty<IUserGroup>()));
    }

    /// <summary>
    /// The tool loads all entries for the role, hands them to the analyzer, then projects the report
    /// to a friendly report: role becomes display name, verb becomes friendly action, node becomes name,
    /// severity becomes text, and no raw identifiers survive into the serialized output.
    /// </summary>
    [Fact]
    public async Task Audit_ProjectsReportToFriendlyReport_NoRawIdentifiers()
    {
        const string roleAlias = "editors";
        var nodeKey = Guid.NewGuid();

        var editors = Substitute.For<IUserGroup>();
        editors.Alias.Returns("editors");
        editors.Name.Returns("Editors");
        _userGroupService
            .GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(1, new[] { editors }));

        var nodeEntity = Substitute.For<IEntitySlim>();
        nodeEntity.Name.Returns("News");
        _entityService.Get(nodeKey, UmbracoObjectTypes.Document).Returns(nodeEntity);

        var entries = new List<AdvancedPermissionEntry>
        {
            new(Guid.NewGuid(), nodeKey, roleAlias, "Umb.Document.Read", PermissionState.Allow, PermissionScope.ThisNodeAndDescendants),
            new(Guid.NewGuid(), nodeKey, roleAlias, "Umb.Document.Delete", PermissionState.Deny, PermissionScope.ThisNodeOnly),
        };

        var rawReport = new AuditReport(
            new[]
            {
                new AuditFinding(
                    "allow-deny-conflict",
                    AuditSeverity.Warning,
                    "Role 'editors' has both Allow and Deny for 'Umb.Document.Delete' on the same node.",
                    nodeKey,
                    roleAlias,
                    "Umb.Document.Delete"),
                new AuditFinding(
                    "everyone-broad-write",
                    AuditSeverity.Risk,
                    "Everyone is allowed 'Umb.Document.Update' across the whole tree from the root.",
                    AdvancedPermissionsConstants.VirtualRootNodeKey,
                    AdvancedPermissionsConstants.EveryoneRoleAlias,
                    "Umb.Document.Update"),
            },
            EntriesAnalyzed: 2);

        _repository.GetByRoleAsync(roleAlias, Arg.Any<CancellationToken>()).Returns(entries);
        _analyzer.Analyze(entries).Returns(rawReport);

        var tool = CreateTool();
        var result = await ((IAITool)tool).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.UserGroup, roleAlias), CancellationToken.None);

        var report = Assert.IsType<FriendlyAuditReport>(result);
        Assert.Equal(2, report.EntriesAnalyzed);
        Assert.Equal(2, report.Findings.Count);

        var conflict = report.Findings.Single(f => f.RuleId == "allow-deny-conflict");
        Assert.Equal("Warning", conflict.Severity);
        Assert.Equal("Editors", conflict.UserGroup);
        Assert.Equal("Delete", conflict.Permission);
        Assert.Equal("News", conflict.Node);

        var broad = report.Findings.Single(f => f.RuleId == "everyone-broad-write");
        Assert.Equal("Risk", broad.Severity);
        Assert.Equal("All Users", broad.UserGroup);
        Assert.Equal("Update", broad.Permission);
        Assert.Equal("Default permissions", broad.Node);

        // No raw identifiers anywhere in the serialized friendly report.
        var json = JsonSerializer.Serialize(report);
        Assert.DoesNotContain("$everyone", json);
        Assert.DoesNotContain("Umb.Document.", json);
        Assert.DoesNotContain("ThisNodeOnly", json);
        Assert.DoesNotContain("ThisNodeAndDescendants", json);
        Assert.DoesNotContain("DescendantsOnly", json);
        Assert.DoesNotContain(nodeKey.ToString(), json);

        await _repository.Received(1).GetByRoleAsync(roleAlias, Arg.Any<CancellationToken>());
        _analyzer.Received(1).Analyze(entries);
    }

    /// <summary>
    /// Subtree scope gathers the node plus its descendant document keys via the entity service, loads
    /// their stored entries with the bulk <see cref="INodePermissionRepository.GetByNodesAsync"/> query,
    /// and projects the analyzer's report through the presenter.
    /// </summary>
    [Fact]
    public async Task Audit_Subtree_GathersDescendantsAndAuditsTheirEntries()
    {
        var rootKey = Guid.NewGuid();
        const int rootId = 1234;
        var childKey = Guid.NewGuid();

        _entityService.GetId(rootKey, UmbracoObjectTypes.Document).Returns(Attempt.Succeed(rootId));

        var child = StubEntity(childKey);
        _entityService
            .GetPagedDescendants(
                rootId,
                UmbracoObjectTypes.Document,
                Arg.Any<long>(),
                Arg.Any<int>(),
                out Arg.Any<long>(),
                Arg.Any<IQuery<IUmbracoEntity>?>(),
                Arg.Any<Ordering?>())
            .Returns(callInfo =>
            {
                callInfo[4] = 1L; // totalRecords
                return new[] { child };
            });

        var entries = new List<AdvancedPermissionEntry>
        {
            new(Guid.NewGuid(), childKey, "editors", "Umb.Document.Update", PermissionState.Allow, PermissionScope.ThisNodeOnly),
        };
        var captured = new List<Guid>();
        _repository
            .GetByNodesAsync(Arg.Do<IEnumerable<Guid>>(keys => captured.AddRange(keys)), Arg.Any<CancellationToken>())
            .Returns(entries);

        var rawReport = new AuditReport(
            new[]
            {
                new AuditFinding(
                    "allow-deny-conflict", AuditSeverity.Warning,
                    "Role 'editors' has both Allow and Deny for 'Umb.Document.Update' on the same node.",
                    childKey, "editors", "Umb.Document.Update"),
            },
            EntriesAnalyzed: 1);
        _analyzer.Analyze(entries).Returns(rawReport);

        var tool = CreateTool();

        var result = await ((IAITool)tool).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.Subtree, NodeKey: rootKey), CancellationToken.None);

        var report = Assert.IsType<FriendlyAuditReport>(result);
        Assert.Single(report.Findings);
        Assert.Equal(1, report.EntriesAnalyzed);

        // The node itself plus its descendant must both be passed to the bulk query.
        Assert.Contains(rootKey, captured);
        Assert.Contains(childKey, captured);
        _analyzer.Received(1).Analyze(entries);
        await _repository.DidNotReceive().GetByRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// All scope loads the whole stored configuration via the best-available bulk query (descendants of
    /// root plus the virtual-root sentinel) and audits it.
    /// </summary>
    [Fact]
    public async Task Audit_All_AuditsWholeConfiguration()
    {
        var nodeA = Guid.NewGuid();
        var nodeB = Guid.NewGuid();

        _entityService
            .GetPagedDescendants(
                UmbracoObjectTypes.Document,
                Arg.Any<long>(),
                Arg.Any<int>(),
                out Arg.Any<long>(),
                Arg.Any<IQuery<IUmbracoEntity>?>(),
                Arg.Any<Ordering?>(),
                Arg.Any<bool>())
            .Returns(callInfo =>
            {
                callInfo[3] = 2L; // totalRecords
                return new[] { StubEntity(nodeA), StubEntity(nodeB) };
            });

        var entries = new List<AdvancedPermissionEntry>
        {
            new(Guid.NewGuid(), nodeA, "editors", "Umb.Document.Delete", PermissionState.Deny, PermissionScope.ThisNodeOnly),
        };
        var captured = new List<Guid>();
        _repository
            .GetByNodesAsync(Arg.Do<IEnumerable<Guid>>(keys => captured.AddRange(keys)), Arg.Any<CancellationToken>())
            .Returns(entries);

        var rawReport = new AuditReport(
            new[]
            {
                new AuditFinding(
                    "manage-permissions-descendants", AuditSeverity.Risk,
                    "Role 'editors' can manage permissions on this node and all descendants.",
                    nodeA, "editors", "Umb.Document.Permissions"),
            },
            EntriesAnalyzed: 1);
        _analyzer.Analyze(entries).Returns(rawReport);

        var tool = CreateTool();

        var result = await ((IAITool)tool).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.All), CancellationToken.None);

        var report = Assert.IsType<FriendlyAuditReport>(result);
        Assert.Single(report.Findings);

        // Both real nodes plus the virtual-root sentinel must be queried.
        Assert.Contains(nodeA, captured);
        Assert.Contains(nodeB, captured);
        Assert.Contains(AdvancedPermissionsConstants.VirtualRootNodeKey, captured);
        _analyzer.Received(1).Analyze(entries);
    }

    /// <summary>
    /// When <c>SeverityMin</c> is supplied, only findings at or above that severity survive into the
    /// friendly report; lower-severity findings are filtered out before projection.
    /// </summary>
    [Fact]
    public async Task Audit_SeverityMin_FiltersOutLowerSeverityFindings()
    {
        const string roleAlias = "editors";
        var nodeKey = Guid.NewGuid();

        // The tool resolves the user group before auditing it, so the group has to exist.
        var editors = Substitute.For<IUserGroup>();
        editors.Alias.Returns(roleAlias);
        editors.Name.Returns("Editors");
        var groups = new PagedModel<IUserGroup>(1, new[] { editors });
        _userGroupService.GetAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(groups);

        var entries = new List<AdvancedPermissionEntry>
        {
            new(Guid.NewGuid(), nodeKey, roleAlias, "Umb.Document.Read", PermissionState.Allow, PermissionScope.ThisNodeOnly),
        };
        _repository.GetByRoleAsync(roleAlias, Arg.Any<CancellationToken>()).Returns(entries);

        var rawReport = new AuditReport(
            new[]
            {
                new AuditFinding("a-risk", AuditSeverity.Risk, "A risky thing.", nodeKey, roleAlias, "Umb.Document.Update"),
                new AuditFinding("a-warning", AuditSeverity.Warning, "A questionable thing.", nodeKey, roleAlias, "Umb.Document.Delete"),
                new AuditFinding("an-info", AuditSeverity.Info, "Just so you know.", nodeKey, roleAlias, "Umb.Document.Read"),
            },
            EntriesAnalyzed: 1);
        _analyzer.Analyze(entries).Returns(rawReport);

        var tool = CreateTool();

        var result = await ((IAITool)tool).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.UserGroup, roleAlias, SeverityMin: AuditSeverity.Risk),
            CancellationToken.None);

        var report = Assert.IsType<FriendlyAuditReport>(result);
        Assert.Single(report.Findings);
        Assert.Equal("a-risk", report.Findings[0].RuleId);
        Assert.Equal("Risk", report.Findings[0].Severity);
    }

    /// <summary>A missing role alias under role scope returns a friendly error instead of throwing.</summary>
    [Fact]
    public async Task Audit_Role_MissingRoleAlias_ReturnsError()
    {
        var tool = CreateTool();

        var result = await ((IAITool)tool).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.UserGroup), CancellationToken.None);

        Assert.IsType<AccessError>(result);
        await _repository.DidNotReceive().GetByRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A missing node key under subtree scope returns a friendly error instead of throwing.</summary>
    [Fact]
    public async Task Audit_Subtree_MissingNodeKey_ReturnsError()
    {
        var tool = CreateTool();

        var result = await ((IAITool)tool).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.Subtree), CancellationToken.None);

        Assert.IsType<AccessError>(result);
        await _repository.DidNotReceive().GetByNodesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// The description must advertise the checks the analyzer actually runs, and no others.
    /// </summary>
    /// <remarks>
    /// It claimed "risky 'this node and descendants' entries" as a general check. No such rule exists:
    /// <see cref="PermissionAuditAnalyzer"/> only flags a descendants-scoped entry when the permission is
    /// Manage Permissions. Overselling a check is worse than omitting one — a clean report then reads as
    /// "we looked and found nothing" for something never looked at, and the copilot relays that
    /// confidence. Each phrase below anchors one real rule.
    /// </remarks>
    /// <param name="expectedPhrase">A phrase naming a check the analyzer genuinely performs.</param>
    [Theory]
    [InlineData("All Users")]        // everyone-broad-write
    [InlineData("Allow entry and a Deny entry")] // allow-deny-conflict; the bare "Allow and Deny" pair
                                                // is itself banned terminology, so anchor on the entry form
    [InlineData("manage permissions")] // manage-permissions-descendants
    [InlineData("Priority Override")]  // priority-override
    public void Description_NamesOnlyTheChecksTheAnalyzerRuns(string expectedPhrase)
    {
        var presenter = new PermissionPresenter(_userGroupService, _entityService, _contentTypeService);
        var description = CreateTool().Description;

        Assert.Contains(expectedPhrase, description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The converse of <see cref="Description_NamesOnlyTheChecksTheAnalyzerRuns"/>: the description must
    /// not imply a broad scope check, because only the Manage Permissions rule looks at entry scope.
    /// </summary>
    [Fact]
    public void Description_DoesNotClaimAGeneralDescendantsScopeCheck()
    {
        var presenter = new PermissionPresenter(_userGroupService, _entityService, _contentTypeService);
        var description = CreateTool().Description;

        Assert.DoesNotContain("risky 'this node and descendants'", description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The manage-permissions check can never fire for the create-filter domains (<c>document-types</c>,
    /// <c>library-element-types</c>): they hold only create entries. The description must not claim it runs
    /// in every domain, or a clean create-filter report reads as "nobody can manage permissions" when that
    /// was never looked at.
    /// </summary>
    [Fact]
    public void Description_TiesTheManagePermissionsCheckToContent()
    {
        var description = CreateTool().Description;

        Assert.DoesNotContain("Three checks run in every domain", description, StringComparison.Ordinal);
        Assert.Contains("Two checks run in every domain", description, StringComparison.Ordinal);
        Assert.Contains("For `content` and `library` there are two more", description, StringComparison.Ordinal);
    }

    /// <summary>
    /// The note on <c>all</c> covers every per-node domain, because the document-type sweep now keeps the
    /// same live nodes as the content sweep; the section-wide element-type filter has no nodes to skip.
    /// </summary>
    [Fact]
    public void Description_AllScopeNoteCoversEveryPerNodeDomain()
    {
        var description = CreateTool().Description;

        Assert.Contains("in every per-node domain", description, StringComparison.Ordinal);
        Assert.DoesNotContain("in either domain", description, StringComparison.Ordinal);
    }

    /// <summary>Creates a stubbed <see cref="IEntitySlim"/> exposing the given key.</summary>
    /// <param name="key">The Guid key the entity should report.</param>
    /// <returns>A substituted <see cref="IEntitySlim"/>.</returns>
    private static IEntitySlim StubEntity(Guid key)
    {
        var e = Substitute.For<IEntitySlim>();
        e.Key.Returns(key);
        return e;
    }

    /// <summary>
    /// The audit reads every user group's entries, so without Users-section access it is refused before
    /// any repository is read.
    /// </summary>
    [Fact]
    public async Task WithoutUsersSection_ReturnsError()
    {
        _lookupGuard.CanInspectOthers().Returns(false);

        var result = await ((IAITool)CreateTool()).ExecuteAsync(
            new AuditPermissionsArgs(AuditScope.All), CancellationToken.None);

        Assert.Equal("Auditing permissions needs access to the Users section.", Assert.IsType<AccessError>(result).Error);
        Assert.Empty(_repository.ReceivedCalls());
        Assert.Empty(_elementRepository.ReceivedCalls());
        Assert.Empty(_docTypeRepository.ReceivedCalls());
    }
}
