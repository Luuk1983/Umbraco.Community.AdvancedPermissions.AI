using NSubstitute;
using Umbraco.Community.AdvancedPermissions.AI.Services;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Shared test doubles for the cross-cutting services every tool now takes, so tests that are not about
/// those services keep exercising exactly the behaviour they did before.
/// </summary>
internal static class TestGuards
{
    /// <summary>A lookup guard that lets the current user inspect anyone (they have the Users section).</summary>
    /// <returns>A substitute guard returning <see langword="true"/>.</returns>
    public static IPermissionLookupGuard AllowAll()
    {
        var guard = Substitute.For<IPermissionLookupGuard>();
        guard.CanInspectOthers().Returns(true);
        return guard;
    }

    /// <summary>
    /// A start-node reach resolver under which nobody is ever blocked — every subject reaches every node,
    /// as for a site where start nodes do not restrict anyone.
    /// </summary>
    /// <returns>A substitute whose every method returns <see langword="null"/>.</returns>
    public static IStartNodeReachResolver NeverBlocked()
    {
        var reach = Substitute.For<IStartNodeReachResolver>();
        reach.ForUserAsync(default, default, default).ReturnsForAnyArgs((Umbraco.Community.AdvancedPermissions.AI.Models.StartNodeReach?)null);
        reach.ForUserGroupAsync(default!, default, default).ReturnsForAnyArgs((Umbraco.Community.AdvancedPermissions.AI.Models.StartNodeReach?)null);
        reach.ForLibraryCreateAsync(default, default).ReturnsForAnyArgs((Umbraco.Community.AdvancedPermissions.AI.Models.StartNodeReach?)null);
        return reach;
    }

    /// <summary>
    /// The path <see cref="ReachWithPaths"/> gives a node: unique to the node, so a test can tell which
    /// node's path a start-node check was handed.
    /// </summary>
    /// <param name="nodeKey">The node.</param>
    /// <returns>Its stand-in path.</returns>
    public static string PathOf(Guid nodeKey) => $"-1,{nodeKey}";

    /// <summary>
    /// A start-node reach resolver mock that reads every node's path as <see cref="PathOf"/> and blocks
    /// nobody until a test says otherwise, so the start-node checks can be configured per node path.
    /// </summary>
    /// <returns>A substitute resolver.</returns>
    public static IStartNodeReachResolver ReachWithPaths()
    {
        var reach = Substitute.For<IStartNodeReachResolver>();
        reach.GetNodePath(Arg.Any<Guid>(), Arg.Any<Umbraco.Community.AdvancedPermissions.AI.Models.PermissionDomain>())
            .Returns(c => PathOf(c.ArgAt<Guid>(0)));
        return reach;
    }
}
