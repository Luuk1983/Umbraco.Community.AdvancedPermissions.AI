using NSubstitute;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for <see cref="ContentNodeNameResolver"/>. Away from a document the copilot has no node key;
/// in the 2026-12-07 live test it asked the editor for one. The resolver turns the page name the editor
/// uses into the key, and never guesses between candidates.
/// </summary>
public sealed class ContentNodeNameResolverTests
{
    /// <summary>The mocked Umbraco entity search.</summary>
    private readonly IEntitySearchService _search = Substitute.For<IEntitySearchService>();

    /// <summary>The mocked entity service, naming the pages a candidate sits under.</summary>
    private readonly IEntityService _entityService = Substitute.For<IEntityService>();

    /// <summary>The lookup guard; the asker has Users-section access unless a test says otherwise.</summary>
    private readonly IPermissionLookupGuard _lookupGuard = TestGuards.AllowAll();

    /// <summary>The start-node reach resolver; nothing is hidden unless a test configures it.</summary>
    private readonly IStartNodeReachResolver _reach = TestGuards.NeverBlocked();

    /// <summary>The mocked backoffice security accessor.</summary>
    private readonly IBackOfficeSecurityAccessor _securityAccessor = Substitute.For<IBackOfficeSecurityAccessor>();

    /// <summary>The asker's key.</summary>
    private readonly Guid _asker = Guid.NewGuid();

    /// <summary>Registers the asker and the two pages that candidate locations are named from.</summary>
    public ContentNodeNameResolverTests()
    {
        var user = Substitute.For<IUser>();
        user.Key.Returns(_asker);
        var security = Substitute.For<IBackOfficeSecurity>();
        security.CurrentUser.Returns(user);
        _securityAccessor.BackOfficeSecurity.Returns(security);

        var ancestors = new[] { Entity(10, "Home", "-1,10"), Entity(11, "News", "-1,10,11") };
        _entityService.GetAll(UmbracoObjectTypes.Document, Arg.Any<int[]>()).Returns(ancestors);
    }

    /// <summary>Builds a content entity.</summary>
    /// <param name="id">The entity id.</param>
    /// <param name="name">The name.</param>
    /// <param name="path">The materialised path.</param>
    /// <param name="trashed">Whether it is in the recycle bin.</param>
    /// <returns>The substitute entity.</returns>
    private static IEntitySlim Entity(int id, string name, string path, bool trashed = false)
    {
        var entity = Substitute.For<IEntitySlim>();
        entity.Id.Returns(id);
        entity.Key.Returns(Guid.NewGuid());
        entity.Name.Returns(name);
        entity.Path.Returns(path);
        entity.Trashed.Returns(trashed);
        return entity;
    }

    /// <summary>Makes the name search return the given entities.</summary>
    /// <param name="found">What the search finds.</param>
    private void SearchFinds(params IEntitySlim[] found) =>
        _search.Search(Arg.Any<UmbracoObjectTypes>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IEntitySlim>(found.Length, found));

    /// <summary>Builds the resolver under test.</summary>
    /// <returns>The resolver.</returns>
    private ContentNodeNameResolver CreateResolver() =>
        new(_search, _entityService, _lookupGuard, _reach, _securityAccessor);

    /// <summary>One exact match, ignoring case and spaces, resolves to its key.</summary>
    [Fact]
    public async Task ExactName_OneMatch_ReturnsItsKey()
    {
        var blog = Entity(20, "Blog", "-1,10,20");
        SearchFinds(blog);

        var lookup = await CreateResolver().ResolveAsync("  bLOG ");

        Assert.Equal(blog.Key, lookup.NodeKey);
        Assert.Null(lookup.Candidates);
        Assert.Null(lookup.Error);
    }

    /// <summary>The search covers content nodes, and searches the trimmed name.</summary>
    [Fact]
    public async Task Search_CoversDocuments()
    {
        SearchFinds();

        await CreateResolver().ResolveAsync(" Blog ");

        _search.Received().Search(UmbracoObjectTypes.Document, "Blog", Arg.Any<int>(), Arg.Any<int>());
    }

    /// <summary>An exact match wins over names that merely contain the text.</summary>
    [Fact]
    public async Task ExactName_WinsOverSimilarNames()
    {
        var exact = Entity(20, "Blog", "-1,10,20");
        SearchFinds(Entity(21, "Blog archive", "-1,10,21"), exact);

        Assert.Equal(exact.Key, (await CreateResolver().ResolveAsync("blog")).NodeKey);
    }

    /// <summary>
    /// Two pages with the same name are never guessed between: they come back as candidates, each with the
    /// pages it sits under.
    /// </summary>
    [Fact]
    public async Task TwoExactMatches_ReturnCandidatesWithLocation()
    {
        var underNews = Entity(20, "Blog", "-1,10,11,20");
        var atRoot = Entity(21, "Blog", "-1,21");
        SearchFinds(underNews, atRoot);

        var lookup = await CreateResolver().ResolveAsync("Blog");

        Assert.Null(lookup.NodeKey);
        Assert.NotNull(lookup.Candidates);
        Assert.StartsWith("Several content nodes are called 'Blog'.", lookup.Candidates.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new ContentNodeCandidate("Blog", "Home / News", underNews.Key),
                new ContentNodeCandidate("Blog", "Content root", atRoot.Key),
            ],
            lookup.Candidates.Candidates);
    }

    /// <summary>
    /// With no exact match, pages with a similar name are offered as candidates — even a single one is
    /// offered, not assumed.
    /// </summary>
    [Fact]
    public async Task SimilarOnly_ReturnCandidates()
    {
        var similar = Entity(20, "Blog archive", "-1,10,20");
        SearchFinds(similar);

        var lookup = await CreateResolver().ResolveAsync("blog");

        Assert.Null(lookup.NodeKey);
        Assert.NotNull(lookup.Candidates);
        Assert.StartsWith("There is no content node called 'blog'.", lookup.Candidates.Message, StringComparison.Ordinal);
        Assert.Equal([similar.Key], lookup.Candidates.Candidates.Select(c => c.NodeKey));
    }

    /// <summary>A vague name never lists more than <see cref="ContentNodeCandidates.MaxCandidates"/> pages.</summary>
    [Fact]
    public async Task Candidates_AreCapped()
    {
        SearchFinds(Enumerable.Range(0, 15).Select(i => Entity(100 + i, $"Blog {i}", $"-1,{100 + i}")).ToArray());

        var lookup = await CreateResolver().ResolveAsync("blog");

        Assert.Equal(ContentNodeCandidates.MaxCandidates, lookup.Candidates!.Candidates.Count);
    }

    /// <summary>Nothing with that name or a similar one is an error.</summary>
    [Fact]
    public async Task NoMatch_ReturnsError()
    {
        SearchFinds();

        var lookup = await CreateResolver().ResolveAsync("Winter sale");

        Assert.Null(lookup.NodeKey);
        Assert.Null(lookup.Candidates);
        Assert.Equal("There is no content node called 'Winter sale'.", lookup.Error);
    }

    /// <summary>Pages in the recycle bin are not in the content tree and are never matched.</summary>
    [Fact]
    public async Task TrashedNodes_AreIgnored()
    {
        SearchFinds(Entity(20, "Blog", "-1,-20,20", trashed: true));

        var lookup = await CreateResolver().ResolveAsync("Blog");

        Assert.Null(lookup.NodeKey);
        Assert.Null(lookup.Candidates);
        Assert.NotNull(lookup.Error);
    }

    /// <summary>A trashed duplicate does not make a live page ambiguous.</summary>
    [Fact]
    public async Task TrashedDuplicate_DoesNotMakeItAmbiguous()
    {
        var live = Entity(20, "Blog", "-1,10,20");
        SearchFinds(live, Entity(21, "Blog", "-1,-20,21", trashed: true));

        Assert.Equal(live.Key, (await CreateResolver().ResolveAsync("Blog")).NodeKey);
    }

    /// <summary>
    /// Someone without Users-section access only finds what their content start nodes let them see, so a
    /// name search never reveals a page Umbraco hides from them; the error says why it may be missing.
    /// </summary>
    [Fact]
    public async Task RestrictedAsker_OutsideStartNodes_NotFound()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        _reach.ForUserAsync(_asker, "-1,30", PermissionDomain.Content)
            .Returns(new StartNodeReach(StartNodeReach.NotVisibleAccess, "Outside", [], "Fix"));
        SearchFinds(Entity(30, "Secret page", "-1,30"));

        var lookup = await CreateResolver().ResolveAsync("Secret page");

        Assert.Null(lookup.NodeKey);
        Assert.Null(lookup.Candidates);
        Assert.Equal(
            "There is no content node called 'Secret page' that you can see. Only what your content start nodes let you see is searched.",
            lookup.Error);
    }

    /// <summary>
    /// A page above the asker's start node is shown in their tree for browsing, so it can be found by name
    /// even though it is blocked.
    /// </summary>
    [Fact]
    public async Task RestrictedAsker_BrowseOnlyNodeIsFound()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        var browseOnly = Entity(10, "Home", "-1,10");
        _reach.ForUserAsync(_asker, "-1,10", PermissionDomain.Content)
            .Returns(new StartNodeReach(StartNodeReach.PathOnlyAccess, "Above", [], "Fix"));
        SearchFinds(browseOnly);

        Assert.Equal(browseOnly.Key, (await CreateResolver().ResolveAsync("Home")).NodeKey);
    }

    /// <summary>
    /// Hidden pages are dropped before the exact-match count, so a restricted asker is not told that
    /// "several" exist when they can see only one.
    /// </summary>
    [Fact]
    public async Task RestrictedAsker_HiddenDuplicateDoesNotMakeItAmbiguous()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        var visible = Entity(20, "Blog", "-1,10,20");
        _reach.ForUserAsync(_asker, "-1,31", PermissionDomain.Content)
            .Returns(new StartNodeReach(StartNodeReach.NotVisibleAccess, "Outside", [], "Fix"));
        SearchFinds(visible, Entity(31, "Blog", "-1,31"));

        Assert.Equal(visible.Key, (await CreateResolver().ResolveAsync("Blog")).NodeKey);
    }

    /// <summary>
    /// A restricted asker's start nodes are checked against the path each search result already carries:
    /// no page is fetched again just to read it.
    /// </summary>
    [Fact]
    public async Task RestrictedAsker_UsesSearchResultPaths()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        SearchFinds(Entity(20, "Blog", "-1,10,20"));

        await CreateResolver().ResolveAsync("Blog");

        await _reach.Received(1).ForUserAsync(_asker, "-1,10,20", PermissionDomain.Content);
        Assert.DoesNotContain(
            _entityService.ReceivedCalls(),
            c => c.GetMethodInfo().Name is nameof(IEntityService.Get) or nameof(IEntityService.GetAllPaths));
    }

    /// <summary>When the asker cannot be determined, a restricted lookup finds nothing rather than everything.</summary>
    [Fact]
    public async Task RestrictedAsker_Unknown_FindsNothing()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        _securityAccessor.BackOfficeSecurity.Returns((IBackOfficeSecurity?)null);
        SearchFinds(Entity(20, "Blog", "-1,20"));

        Assert.Null((await CreateResolver().ResolveAsync("Blog")).NodeKey);
    }
}
