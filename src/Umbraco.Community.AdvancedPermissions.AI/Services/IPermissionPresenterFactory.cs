using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Creates the <see cref="IPermissionPresenter"/> for one tool call. The tools are singletons — Umbraco AI
/// creates them once — so a presenter they held would keep its user group names and node names for the
/// site's lifetime. A fresh presenter per call keeps both current, and its node-name memo lives exactly as
/// long as the answer it serves.
/// </summary>
internal interface IPermissionPresenterFactory
{
    /// <summary>
    /// Creates a presenter bound to one permission tree and one snapshot of the user groups.
    /// </summary>
    /// <remarks>
    /// Binding the domain here, once, keeps every presenter method free of a domain argument: node-name
    /// resolution is the only genuinely domain-dependent behaviour, but most methods reach it through the
    /// reasoning chain.
    /// </remarks>
    /// <param name="domain">
    /// The permission tree node keys are resolved against: <see cref="PermissionDomain.Content"/> looks keys up
    /// as documents, <see cref="PermissionDomain.Library"/> as Library items and folders, and each labels the
    /// virtual root as its own Default permissions row.
    /// </param>
    /// <param name="groups">The user groups as the calling tool loaded them for this call.</param>
    /// <returns>A presenter for this call only; do not keep it beyond the call.</returns>
    IPermissionPresenter Create(PermissionDomain domain, UserGroupDirectory groups);
}
