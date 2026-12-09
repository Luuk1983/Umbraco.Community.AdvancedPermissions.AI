using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Default <see cref="IContentNodeNameResolver"/>, over Umbraco's own entity name search. The content
/// counterpart of <see cref="LibraryItemNameResolver"/>, with the same three outcomes and the same
/// visibility rule.
/// </summary>
/// <param name="search">Umbraco's entity search, which matches names containing the query.</param>
/// <param name="entityService">The entity service, used to name the pages a candidate sits under.</param>
/// <param name="lookupGuard">Whether the asker may see the whole content tree (Users-section access).</param>
/// <param name="startNodeReach">Which nodes the asker's content start nodes hide.</param>
/// <param name="backOfficeSecurityAccessor">Resolves the asker.</param>
internal sealed class ContentNodeNameResolver(
    IEntitySearchService search,
    IEntityService entityService,
    IPermissionLookupGuard lookupGuard,
    IStartNodeReachResolver startNodeReach,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor)
    : IContentNodeNameResolver
{
    /// <summary>
    /// How many search hits are read. Enough to find every exact match behind a common word, while a vague
    /// name is still answered with a short list rather than the whole site.
    /// </summary>
    private const int SearchSize = 100;

    /// <summary>The location shown for a node at the top of the content tree.</summary>
    private const string RootLocation = "Content root";

    /// <inheritdoc />
    public async Task<ContentNodeLookup> ResolveAsync(string name)
    {
        var wanted = name.Trim();

        // Trashed nodes are dropped first: a page in the recycle bin is not "a page called Blog", and a
        // trashed duplicate must not make a live page ambiguous.
        var found = await VisibleAsync(
            search.Search(UmbracoObjectTypes.Document, wanted, 0, SearchSize).Items.Where(e => !e.Trashed).ToList());

        var exact = found.Where(e => string.Equals(e.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1)
        {
            return new ContentNodeLookup(exact[0].Key, null, null);
        }

        if (exact.Count > 1)
        {
            return Choose(
                $"Several content nodes are called '{wanted}'. Ask the editor which one they mean, then call again with its nodeKey.",
                exact);
        }

        if (found.Count > 0)
        {
            return Choose(
                $"There is no content node called '{wanted}'. These have a similar name: ask the editor which one they mean, then call again with its nodeKey.",
                found);
        }

        return new ContentNodeLookup(
            null,
            null,
            lookupGuard.CanInspectOthers()
                ? $"There is no content node called '{wanted}'."
                : $"There is no content node called '{wanted}' that you can see. Only what your content start nodes let you see is searched.");
    }

    /// <summary>
    /// Drops the nodes the asker's content start nodes hide from them, unless they may see the whole tree.
    /// Nodes above a start node stay: Umbraco shows them for browsing.
    /// </summary>
    /// <param name="found">The search hits.</param>
    /// <returns>The hits the asker may be told about.</returns>
    private async Task<IReadOnlyList<IEntitySlim>> VisibleAsync(IReadOnlyList<IEntitySlim> found)
    {
        if (found.Count == 0 || lookupGuard.CanInspectOthers())
        {
            return found;
        }

        // An asker who cannot be identified sees nothing: failing closed is the only safe answer here.
        if (backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser?.Key is not { } asker)
        {
            return [];
        }

        var visible = new List<IEntitySlim>(found.Count);
        foreach (var entity in found)
        {
            // The search result carries the node's path, so the node is not fetched again to read it. An
            // empty path is "cannot tell", as a lookup that found nothing would be, and so not hidden.
            var path = string.IsNullOrEmpty(entity.Path) ? null : entity.Path;
            var reach = await startNodeReach.ForUserAsync(asker, path, PermissionDomain.Content);
            if (reach?.Access != StartNodeReach.NotVisibleAccess)
            {
                visible.Add(entity);
            }
        }

        return visible;
    }

    /// <summary>Builds the candidates answer, naming the pages each node sits under.</summary>
    /// <param name="message">What happened and what to do next.</param>
    /// <param name="matches">The matching nodes.</param>
    /// <returns>The lookup carrying the candidates.</returns>
    private ContentNodeLookup Choose(string message, IReadOnlyList<IEntitySlim> matches)
    {
        var listed = matches.Take(ContentNodeCandidates.MaxCandidates).ToList();
        var ancestorIds = listed.SelectMany(AncestorIds).Distinct().ToArray();

        // One call for every ancestor involved, rather than one per candidate.
        var ancestorNames = ancestorIds.Length == 0
            ? new Dictionary<int, string>()
            : entityService.GetAll(UmbracoObjectTypes.Document, ancestorIds).ToDictionary(e => e.Id, e => e.Name ?? string.Empty);

        var candidates = listed
            .Select(e => new ContentNodeCandidate(e.Name ?? string.Empty, Location(e, ancestorNames), e.Key))
            .ToList();

        return new ContentNodeLookup(null, new ContentNodeCandidates(message, candidates), null);
    }

    /// <summary>The ids of the pages a node sits under, root first, from its materialised path.</summary>
    /// <param name="entity">The node.</param>
    /// <returns>The ancestor ids; the <c>-1</c> root sentinel and the node itself are left out.</returns>
    private static IEnumerable<int> AncestorIds(IEntitySlim entity) =>
        (entity.Path ?? string.Empty)
            .Split(',')
            .Select(s => int.TryParse(s, out var id) ? id : 0)
            .Where(id => id > 0 && id != entity.Id);

    /// <summary>Names the pages a node sits under, e.g. "Home / News", or the content root.</summary>
    /// <param name="entity">The node.</param>
    /// <param name="ancestorNames">Ancestor names by id.</param>
    /// <returns>The location.</returns>
    private static string Location(IEntitySlim entity, IReadOnlyDictionary<int, string> ancestorNames)
    {
        var names = AncestorIds(entity)
            .Select(id => ancestorNames.TryGetValue(id, out var n) ? n : null)
            .Where(n => !string.IsNullOrEmpty(n))
            .ToList();
        return names.Count == 0 ? RootLocation : string.Join(" / ", names);
    }
}
