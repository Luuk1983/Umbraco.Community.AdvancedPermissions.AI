using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Guards the copilot's terminology rules against the surface the prose rules cannot reach: the tool
/// <i>schema</i> — argument names, enum values, and the field names of everything a tool returns.
/// </summary>
/// <remarks>
/// <para>
/// The system prompt orders the model to call the collections "user groups" and never "roles", while the
/// schema used to make it pass <c>subject: "role"</c> and <c>roleAlias</c>, and read back
/// <c>allowedRoles</c>. That is the same fluent counter-example problem
/// <see cref="ToolDescriptionTerminologyTests"/> exists to stop, one layer down: an instruction competing
/// with a name the model has to type. Argument values and field names are now spelled the way the answer
/// should be.
/// </para>
/// <para>
/// The boundary is deliberate and stops here. The base package's own API is role-named throughout
/// (<c>AdvancedPermissionEntry.RoleAlias</c>, <c>ResolveForRoleAsync</c>, <c>ContributingRole</c>), and
/// internal types that merely carry one of its values — <see cref="AuditFinding"/>,
/// <see cref="RemediationOption"/> — keep that name, because renaming them would only disguise where the
/// value came from. Neither is ever serialized to the model; the presenter converts them first.
/// </para>
/// </remarks>
public sealed class ToolSchemaTerminologyTests
{
    /// <summary>
    /// Every type whose member names reach the model: the two argument records, plus everything a tool
    /// returns (directly or nested).
    /// </summary>
    /// <returns>The model-visible types.</returns>
    public static TheoryData<Type> ModelVisibleTypes() =>
    [
        typeof(ExplainAccessArgs),
        typeof(ExplainLibraryAccessArgs),
        typeof(AuditPermissionsArgs),
        typeof(ExplainSubject),
        typeof(ExplainAspect),
        typeof(LibraryAspect),
        typeof(ExplainPlace),
        typeof(ExplainResponseFormat),
        typeof(AuditScope),
        typeof(AuditDomain),
        typeof(AuditSeverity),
        typeof(AccessReason),
        typeof(AccessVerdict),
        typeof(AccessExplanation),
        typeof(AccessRemediation),
        typeof(AccessRoster),
        typeof(AccessRosterReport),
        typeof(RecycleBinAction),
        typeof(RecycleBinExplanation),
        typeof(RecycleBinRoster),
        typeof(AccessError),
        typeof(TypeCreateVerdict),
        typeof(TypeCreateExplanation),
        typeof(TypeCreateRoster),
        typeof(TypeCreateRosterReport),
        typeof(ElementTypeCreateVerdict),
        typeof(ElementTypeCreateExplanation),
        typeof(ElementTypeCreateRoster),
        typeof(ElementTypeCreateRosterReport),
        typeof(FriendlyAuditFinding),
        typeof(FriendlyAuditReport),
        typeof(NodeRef),
        typeof(StartNodeReach),
        typeof(StartNodeRef),
        typeof(LibraryItemCandidates),
        typeof(LibraryItemCandidate),
        typeof(ContentNodeCandidates),
        typeof(ContentNodeCandidate),
        typeof(UserCandidates),
        typeof(UserCandidate),
    ];

    /// <summary>
    /// No name the model reads or types may say "role". The model cannot be told to avoid a word it is
    /// simultaneously required to spell.
    /// </summary>
    /// <param name="type">A type whose member names reach the model.</param>
    [Theory]
    [MemberData(nameof(ModelVisibleTypes))]
    public void ModelVisibleNames_NeverSayRole(Type type)
    {
        var names = type.IsEnum
            ? Enum.GetNames(type)
            : type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.Name)
                .ToArray();

        var violations = names
            .Where(n => n.Contains("role", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"{type.Name} exposes role-named members to the model: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// The positive half: the members that identify a user group must actually say so, so the rename is
    /// pinned rather than merely the old word being absent.
    /// </summary>
    /// <param name="typeName">Display name of the type, for the failure message.</param>
    /// <param name="type">The type to inspect.</param>
    /// <param name="expectedMember">The member name that must exist.</param>
    [Theory]
    [InlineData("ExplainAccessArgs", typeof(ExplainAccessArgs), "UserGroup")]
    [InlineData("ExplainLibraryAccessArgs", typeof(ExplainLibraryAccessArgs), "UserGroup")]
    [InlineData("AuditPermissionsArgs", typeof(AuditPermissionsArgs), "UserGroup")]
    [InlineData("AccessReason", typeof(AccessReason), "UserGroup")]
    [InlineData("AccessRemediation", typeof(AccessRemediation), "UserGroup")]
    [InlineData("AccessRoster", typeof(AccessRoster), "AllowedUserGroups")]
    [InlineData("AccessRoster", typeof(AccessRoster), "DeniedUserGroups")]
    [InlineData("TypeCreateRoster", typeof(TypeCreateRoster), "AllowedUserGroups")]
    [InlineData("TypeCreateRoster", typeof(TypeCreateRoster), "DeniedUserGroups")]
    [InlineData("ElementTypeCreateRoster", typeof(ElementTypeCreateRoster), "AllowedUserGroups")]
    [InlineData("ElementTypeCreateRoster", typeof(ElementTypeCreateRoster), "DeniedUserGroups")]
    [InlineData("FriendlyAuditFinding", typeof(FriendlyAuditFinding), "UserGroup")]
    public void ModelVisibleNames_SayUserGroup(string typeName, Type type, string expectedMember)
    {
        var names = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name);

        Assert.True(
            names.Contains(expectedMember),
            $"{typeName} is missing the user-group member '{expectedMember}'.");
    }

    /// <summary>The three argument records, whose schema the model fills in.</summary>
    /// <returns>The argument types.</returns>
    public static TheoryData<Type> ArgumentTypes() =>
    [
        typeof(ExplainAccessArgs),
        typeof(ExplainLibraryAccessArgs),
        typeof(AuditPermissionsArgs),
    ];

    /// <summary>
    /// The argument names exactly as the model sees them: the top-level properties of the JSON schema that
    /// Umbraco AI generates for a tool, built here the same way (<c>AIJsonUtilities.CreateJsonSchema</c>
    /// over the argument record, with Umbraco AI's own serializer options). Reading the generated schema
    /// rather than the C# names keeps the test honest about naming policies and attribute overrides.
    /// </summary>
    /// <param name="argsType">The argument record.</param>
    /// <returns>The schema's property names.</returns>
    private static IReadOnlyList<string> SchemaPropertyNames(Type argsType)
    {
        var schema = AIJsonUtilities.CreateJsonSchema(
            argsType,
            description: null,
            hasDefaultValue: false,
            defaultValue: null,
            serializerOptions: global::Umbraco.AI.Core.Constants.DefaultJsonSerializerOptions);

        return schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
    }

    /// <summary>
    /// The model types a permission, never a "verb": the terminology rule says "the Delete permission", and
    /// an argument called <c>verb</c> is the counter-example it would have to type on every call. The
    /// content tool used to say <c>verb</c> while the Library tool already said <c>permission</c>.
    /// </summary>
    /// <param name="argsType">The argument record.</param>
    [Theory]
    [MemberData(nameof(ArgumentTypes))]
    public void ToolSchema_UsesPermissionNotVerb(Type argsType)
    {
        var names = SchemaPropertyNames(argsType);

        Assert.DoesNotContain(names, n => n.Contains("verb", StringComparison.OrdinalIgnoreCase));
        if (argsType != typeof(AuditPermissionsArgs))
        {
            Assert.Contains("permission", names);
        }
    }

    /// <summary>
    /// The user group argument takes a display name or an alias, so it is called <c>userGroup</c>, not
    /// <c>userGroupAlias</c> — a name that told the model to pass the one form it never sees.
    /// </summary>
    /// <param name="argsType">The argument record.</param>
    [Theory]
    [MemberData(nameof(ArgumentTypes))]
    public void ToolSchema_UsesUserGroupNotAlias(Type argsType)
    {
        var names = SchemaPropertyNames(argsType);

        Assert.DoesNotContain(names, n => n.Contains("alias", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("userGroup", names);
    }

    /// <summary>
    /// The subject and scope values the model has to type must name the user group, since those literals
    /// appear in its tool calls and, from there, often in its prose.
    /// </summary>
    [Fact]
    public void SubjectAndScope_NameTheUserGroup()
    {
        Assert.Contains("UserGroup", Enum.GetNames<ExplainSubject>());
        Assert.Contains("AllUserGroups", Enum.GetNames<ExplainSubject>());
        Assert.Contains("UserGroup", Enum.GetNames<AuditScope>());
    }

    /// <summary>
    /// Types that live in the models namespace but are deliberately NOT model-visible, each for a stated
    /// reason. Membership here is a decision, not an oversight — which is the point of
    /// <see cref="ModelVisibleTypes_ListIsComplete"/>.
    /// </summary>
    private static readonly Dictionary<Type, string> DeliberatelyNotModelVisible = new()
    {
        // Internal carriers of base-package values. Documented in this class's remarks: they keep the
        // role-named members on purpose, and the presenter converts them before anything reaches the
        // model, so neither is ever serialized.
        [typeof(AuditFinding)] = "internal carrier of base-package values; converted by the presenter",
        [typeof(LibraryItemLookup)] = "internal outcome of the name lookup; the tool returns its candidates or an AccessError instead",
        [typeof(ContentNodeLookup)] = "internal outcome of the page name lookup; the tool returns its candidates or an AccessError instead",
        [typeof(UserLookup)] = "internal outcome of the user lookup; the tool returns its candidates or an AccessError instead",
        [typeof(RemediationOption)] = "internal carrier of base-package values; converted by the presenter",
        [typeof(AuditReport)] = "internal; projected to FriendlyAuditReport before the model sees it",
        [typeof(RemediationActionKind)] = "internal ranking/wording driver on RemediationOption",

        // Internal plumbing the model never chooses. The model picks a tool by name instead, so these
        // never appear in a schema.
        [typeof(PermissionDomain)] = "internal plumbing; the model selects a tool by name, not a domain",
        [typeof(LibraryNodeKind)] = "internal; drives applicability, surfaced only as a 'Not applicable' result",

        // The knowledge set's sources. Rendered to Markdown, never serialized; the rendered text answers
        // to the knowledge-text terminology tests instead.
        [typeof(PermissionConcepts)] = "rendered to the concepts knowledge item; its text is checked as knowledge",
        [typeof(EditorGuide)] = "rendered to the editors knowledge item; its text is checked as knowledge",
        [typeof(EditorSurface)] = "rendered to the editors knowledge item; its text is checked as knowledge",
    };

    /// <summary>
    /// Guards the guard: every model type, public or internal, is either declared model-visible (and
    /// therefore terminology-checked above) or explicitly excluded with a reason. Internal types count too:
    /// a tool can return one just as well, and since 19.0.0 the carriers that never reach the model are
    /// internal.
    /// </summary>
    /// <remarks>
    /// <see cref="ModelVisibleTypes"/> is hand-maintained, so without this test it silently falls behind
    /// the moment someone adds a returned type — and a type that is never checked is exactly where a
    /// role-named or wrong-noun field slips into an answer. That is not hypothetical: the v18 Library
    /// work added four returned types at once, and the reason they needed their own records rather than
    /// reusing the document ones was precisely a wrong noun (<c>DocumentType</c> for an element type).
    /// A new model now forces a deliberate choice instead of defaulting to unchecked.
    /// </remarks>
    [Fact]
    public void ModelVisibleTypes_ListIsComplete()
    {
        var declared = ModelVisibleTypes()
            .Cast<object[]>()
            .Select(row => (Type)row[0])
            .ToHashSet();

        var modelTypes = typeof(ExplainAccessArgs).Assembly
            .GetTypes()
            .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
                        && t.Namespace == typeof(ExplainAccessArgs).Namespace
                        && (t.IsEnum || t.IsClass)
                        && !t.IsAbstract
                        && !t.IsNested);

        var unaccounted = modelTypes
            .Where(t => !declared.Contains(t) && !DeliberatelyNotModelVisible.ContainsKey(t))
            .Select(t => t.Name)
            .OrderBy(n => n)
            .ToList();

        Assert.True(
            unaccounted.Count == 0,
            "These model types are neither terminology-checked nor deliberately excluded. Add each one to "
            + "ModelVisibleTypes() if a tool returns it (or the model types it), or to "
            + $"DeliberatelyNotModelVisible with a reason: {string.Join(", ", unaccounted)}");
    }
}
