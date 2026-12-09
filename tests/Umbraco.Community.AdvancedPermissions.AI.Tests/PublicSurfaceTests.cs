using System.Reflection;
using Umbraco.AI.Core.Tools;
using Umbraco.Community.AdvancedPermissions.AI.Composing;
using Umbraco.Community.AdvancedPermissions.AI.Knowledge;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Scopes;
using Umbraco.Community.AdvancedPermissions.AI.Services;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Pins what the package exposes to other code, and that the parts Umbraco discovers by reflection can
/// still be found and built once they are no longer public.
/// </summary>
/// <remarks>
/// <para>
/// Before 19.0.0 every service was public: the presenter, the resolvers, the remediator, the analyzer,
/// the guard and their interfaces. Nobody should build on them, and every public type is a promise to
/// keep it stable and documented. The tools went internal too: a public tool needs a public constructor
/// (Microsoft DI uses nothing else), and a public constructor cannot take the internal services (CS0051).
/// Umbraco finds the tools anyway, because its type finder reads every type in the assembly, not only the
/// exported ones, and Umbraco AI picks them up by <see cref="AIToolAttribute"/>.
/// </para>
/// <para>
/// The allow-list is explicit on purpose: a new public type has to be added here with a reason, so the
/// surface grows by decision, never by accident.
/// </para>
/// </remarks>
public sealed class PublicSurfaceTests
{
    /// <summary>
    /// Every type the package exports, grouped by why it has to be public.
    /// </summary>
    private static readonly Type[] AllowedPublicTypes =
    [
        // The tool arguments and their enums: the schema Umbraco AI builds for the model is generated from
        // them, and they are the stable contract of what a tool call can say.
        typeof(ExplainAccessArgs),
        typeof(ExplainLibraryAccessArgs),
        typeof(AuditPermissionsArgs),
        typeof(ExplainSubject),
        typeof(ExplainAspect),
        typeof(ExplainResponseFormat),
        typeof(ExplainPlace),
        typeof(LibraryAspect),
        typeof(AuditScope),
        typeof(AuditDomain),
        typeof(AuditSeverity),

        // The models a tool returns: serialized to the model, so their shape is part of the contract.
        typeof(AccessError),
        typeof(AccessReason),
        typeof(AccessVerdict),
        typeof(AccessExplanation),
        typeof(AccessRemediation),
        typeof(AccessRoster),
        typeof(AccessRosterReport),
        typeof(RecycleBinAction),
        typeof(RecycleBinExplanation),
        typeof(RecycleBinRoster),
        typeof(NodeRef),
        typeof(StartNodeReach),
        typeof(StartNodeRef),
        typeof(TypeCreateVerdict),
        typeof(TypeCreateExplanation),
        typeof(TypeCreateRoster),
        typeof(TypeCreateRosterReport),
        typeof(ElementTypeCreateVerdict),
        typeof(ElementTypeCreateExplanation),
        typeof(ElementTypeCreateRoster),
        typeof(ElementTypeCreateRosterReport),
        typeof(LibraryItemCandidates),
        typeof(LibraryItemCandidate),
        typeof(ContentNodeCandidates),
        typeof(ContentNodeCandidate),
        typeof(UserCandidates),
        typeof(UserCandidate),
        typeof(FriendlyAuditFinding),
        typeof(FriendlyAuditReport),

        // The tool scope: administrators allow it on an agent by its id, and its type is what they see.
        typeof(AdvancedPermissionsReadScope),

        // The knowledge set: its public set id is how a site refers to it.
        typeof(AdvancedPermissionsKnowledgeSet),

        // The composer: the one place a site would look to see what the package registers.
        typeof(AdvancedPermissionsAiComposer),
    ];

    /// <summary>
    /// The package exports exactly the allow-list: the tool arguments, the returned models, the scope, the
    /// knowledge set and the composer. Services, their interfaces and the tools stay internal.
    /// </summary>
    [Fact]
    public void PublicSurface_IsOnlyArgsModelsScopeKnowledgeComposer()
    {
        var exported = typeof(ExplainAccessArgs).Assembly.GetExportedTypes()
            .Select(t => t.FullName!)
            .ToHashSet(StringComparer.Ordinal);
        var allowed = AllowedPublicTypes.Select(t => t.FullName!).ToHashSet(StringComparer.Ordinal);

        var unexpected = exported.Except(allowed).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var missing = allowed.Except(exported).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.True(
            unexpected.Count == 0,
            $"These types are public but not on the allow-list; make them internal, or add them with a reason: {string.Join(", ", unexpected)}");
        Assert.True(
            missing.Count == 0,
            $"These allow-listed types are no longer public: {string.Join(", ", missing)}");
    }

    /// <summary>Every type carrying <see cref="AIToolAttribute"/> in the package.</summary>
    /// <returns>The tool types.</returns>
    public static TheoryData<Type> ToolTypes()
    {
        var data = new TheoryData<Type>();
        foreach (var type in typeof(ExplainAccessArgs).Assembly.GetTypes()
                     .Where(t => t.GetCustomAttribute<AIToolAttribute>() is not null)
                     .OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            data.Add(type);
        }

        Assert.Equal(3, data.Count);
        return data;
    }

    /// <summary>
    /// A tool can be internal, but it must stay findable and buildable: a concrete, top-level class
    /// (Umbraco's type finder skips nested private types), an <see cref="IAITool"/>, and exactly one
    /// public constructor, because Microsoft DI only uses public constructors and would otherwise have to
    /// choose between several.
    /// </summary>
    /// <param name="tool">The tool type.</param>
    [Theory]
    [MemberData(nameof(ToolTypes))]
    public void Tools_AreDiscoverableAndConstructible(Type tool)
    {
        Assert.True(tool.IsClass && !tool.IsAbstract, $"{tool.Name} must be a concrete class.");
        Assert.False(tool.IsNested, $"{tool.Name} must not be nested.");
        Assert.True(typeof(IAITool).IsAssignableFrom(tool), $"{tool.Name} must implement IAITool.");
        Assert.Single(tool.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
    }

    /// <summary>
    /// The remediator's tree is a required argument. With a default, a forgotten argument silently
    /// simulated against the content tree while answering about the Library.
    /// </summary>
    /// <param name="type">The interface or its implementation.</param>
    [Theory]
    [InlineData(typeof(IPermissionRemediationService))]
    [InlineData(typeof(PermissionRemediator))]
    public void Remediator_DomainIsRequired(Type type) =>
        AssertDomainRequired(type.GetMethod(nameof(IPermissionRemediationService.SuggestAsync))!);

    /// <summary>
    /// The analyzer's domain is a required argument. With a default, a forgotten argument silently applied
    /// the content tree's rules to another store, which points the broad-entry rule the wrong way.
    /// </summary>
    /// <param name="type">The interface or its implementation.</param>
    [Theory]
    [InlineData(typeof(IPermissionAuditAnalyzer))]
    [InlineData(typeof(PermissionAuditAnalyzer))]
    public void Analyzer_DomainIsRequired(Type type) =>
        AssertDomainRequired(type.GetMethod(nameof(IPermissionAuditAnalyzer.Analyze))!);

    /// <summary>
    /// Asserts a method's <c>domain</c> parameter has no default and, when the method takes a cancellation
    /// token, comes before it, so a positional call cannot silently re-bind.
    /// </summary>
    /// <param name="method">The method to inspect.</param>
    private static void AssertDomainRequired(MethodInfo method)
    {
        var parameters = method.GetParameters();
        var domain = Assert.Single(parameters, p => p.Name == "domain");

        Assert.False(domain.HasDefaultValue, $"{method.DeclaringType!.Name}.{method.Name}: 'domain' must not have a default.");
        Assert.False(domain.IsOptional, $"{method.DeclaringType!.Name}.{method.Name}: 'domain' must not be optional.");

        var token = parameters.FirstOrDefault(p => p.ParameterType == typeof(CancellationToken));
        if (token is not null)
        {
            Assert.True(domain.Position < token.Position, "'domain' must come before the cancellation token.");
        }
    }
}
