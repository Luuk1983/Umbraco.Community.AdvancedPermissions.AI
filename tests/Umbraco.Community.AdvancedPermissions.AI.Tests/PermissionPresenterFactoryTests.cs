using NSubstitute;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for <see cref="PermissionPresenterFactory"/>. The tools are created once by Umbraco AI, so a
/// presenter that outlived one call kept its user group names until the site restarted (issue #20). The
/// factory gives every call its own presenter over that call's own snapshot of the user groups.
/// </summary>
public sealed class PermissionPresenterFactoryTests
{
    /// <summary>The factory under test, over throwaway services.</summary>
    private readonly PermissionPresenterFactory _factory =
        new(Substitute.For<IEntityService>(), Substitute.For<IContentTypeService>());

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

    /// <summary>
    /// A group renamed between two calls is named by its new name in the second: each presenter answers
    /// from the directory it was created with, never from an earlier call's.
    /// </summary>
    [Fact]
    public async Task Factory_NewCall_SeesRenamedGroup()
    {
        var first = _factory.Create(PermissionDomain.Content, new UserGroupDirectory([Group("writer", "Writers")]));
        Assert.Equal("Writers", await first.GetRoleDisplayNameAsync("writer"));

        var second = _factory.Create(PermissionDomain.Content, new UserGroupDirectory([Group("writer", "Authors")]));

        Assert.Equal("Authors", await second.GetRoleDisplayNameAsync("writer"));
    }

    /// <summary>The presenter is bound to the domain it was created for, so the virtual root gets its own tree's label.</summary>
    [Fact]
    public void Factory_BindsTheDomain()
    {
        var groups = new UserGroupDirectory([]);
        var root = AdvancedPermissionsConstants.VirtualRootNodeKey;

        Assert.Equal("Default permissions", _factory.Create(PermissionDomain.Content, groups).GetNodeName(root));
        Assert.Equal("Default permissions (Library)", _factory.Create(PermissionDomain.Library, groups).GetNodeName(root));
    }
}
