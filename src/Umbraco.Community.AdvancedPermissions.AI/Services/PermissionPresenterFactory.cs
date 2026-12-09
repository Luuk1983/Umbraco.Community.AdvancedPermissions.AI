using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Default <see cref="IPermissionPresenterFactory"/>. Registered as a singleton: it holds nothing but the
/// stateless Umbraco services every presenter needs, so all per-call state lives in the presenters it
/// creates.
/// </summary>
/// <param name="entityService">The Umbraco entity service presenters use to resolve node names.</param>
/// <param name="contentTypeService">The Umbraco content-type service presenters use to resolve document and element type names.</param>
internal sealed class PermissionPresenterFactory(
    IEntityService entityService,
    IContentTypeService contentTypeService)
    : IPermissionPresenterFactory
{
    /// <inheritdoc />
    public IPermissionPresenter Create(PermissionDomain domain, UserGroupDirectory groups) =>
        new PermissionPresenter(groups, entityService, contentTypeService, domain);
}
