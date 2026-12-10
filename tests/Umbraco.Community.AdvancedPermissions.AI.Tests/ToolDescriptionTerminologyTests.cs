using System.ComponentModel;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using NSubstitute;
using Umbraco.AI.Core;
using Umbraco.AI.Core.Contexts.KnowledgeSets;
using Umbraco.AI.Core.RuntimeContext;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Context;
using Umbraco.Community.AdvancedPermissions.AI.Knowledge;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.AI.Tools;
using Umbraco.Community.AdvancedPermissions.Abstractions.Interfaces;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Guards the copilot's terminology rules against the artifact that most easily undermines them: the tool
/// descriptions themselves.
/// </summary>
/// <remarks>
/// The system prompt forbids "role", "the Delete action", bare Allow/Deny nouns and calling entries
/// "rules" — but the tool descriptions sit in the model's context every single turn, so a description
/// written in the banned vocabulary is a fluent counter-example competing with the rule. A concrete
/// example beats an abstract instruction, which is why terminology kept leaking through several rounds of
/// strengthening the prompt. These tests make the prompt and the tool descriptions answer to one standard.
/// <para>
/// Argument <i>values</i> used to be exempt — the reasoning being that the model has to type them, so only
/// the surrounding prose could be constrained. That exemption was dropped before 17.0.0: the schema was
/// renamed so the values say <c>user-group</c> too (see <see cref="ToolSchemaTerminologyTests"/>), because
/// a literal the model is forced to type is the strongest counter-example of all. A description must now
/// quote the new values; the old ones are banned outright below.
/// </para>
/// </remarks>
public sealed class ToolDescriptionTerminologyTests
{
    /// <summary>Builds the explain-access tool with throwaway substitutes, purely to read its description.</summary>
    /// <returns>The tool.</returns>
    private static ExplainAccessTool NewExplainAccess() => new(
        Substitute.For<IAdvancedPermissionService>(),
        Substitute.For<IContentPathResolver>(),
        Substitute.For<IPermissionPresenterFactory>(),
        Substitute.For<IUserGroupService>(),
        Substitute.For<IBackOfficeSecurityAccessor>(),
        Substitute.For<IDocTypePermissionService>(),
        Substitute.For<IContentTypeService>(),
        Substitute.For<IEntityService>(),
        Substitute.For<IPermissionRemediationService>(),
        Substitute.For<IUserService>(),
        Substitute.For<IPermissionLookupGuard>(),
        Substitute.For<IStartNodeReachResolver>(),
        Substitute.For<IContentNodeNameResolver>(),
        Substitute.For<IUserNameResolver>());

    /// <summary>Builds the Library explain tool with throwaway substitutes, purely to read its description.</summary>
    /// <returns>The tool.</returns>
    private static ExplainLibraryAccessTool NewExplainLibraryAccess() => new(
        Substitute.For<IElementNodePermissionService>(),
        Substitute.For<IElementTreeResolver>(),
        Substitute.For<IPermissionPresenterFactory>(),
        Substitute.For<IUserGroupService>(),
        Substitute.For<IBackOfficeSecurityAccessor>(),
        Substitute.For<IDocTypePermissionService>(),
        Substitute.For<ILibraryElementTypeProvider>(),
        Substitute.For<IPermissionRemediationService>(),
        Substitute.For<IUserService>(),
        Substitute.For<IPermissionLookupGuard>(),
        Substitute.For<IStartNodeReachResolver>(),
        Substitute.For<ILibraryItemNameResolver>(),
        Substitute.For<IUserNameResolver>());

    /// <summary>Builds the audit tool with throwaway substitutes, purely to read its description.</summary>
    /// <returns>The tool.</returns>
    private static AuditPermissionsTool NewAudit() => new(
        Substitute.For<IAdvancedPermissionRepository>(),
        Substitute.For<IElementPermissionRepository>(),
        Substitute.For<IDocTypePermissionRepository>(),
        Substitute.For<IPermissionAuditAnalyzer>(),
        Substitute.For<IPermissionPresenterFactory>(),
        Substitute.For<IEntityService>(),
        Substitute.For<IUserGroupService>(),
        Substitute.For<IPermissionLookupGuard>(),
        Substitute.For<IStartNodeReachResolver>());

    /// <summary>Every tool description the model sees, keyed by tool name.</summary>
    /// <returns>Tool name and description pairs.</returns>
    public static TheoryData<string, string> AllDescriptions() => new()
    {
        { "uap_explain_access", NewExplainAccess().Description },
        { "uap_explain_library_access", NewExplainLibraryAccess().Description },
        { "uap_audit_permissions", NewAudit().Description },
    };

    /// <summary>
    /// Every piece of knowledge text the model sees: the set description and the two item descriptions
    /// (listed in the system prompt of every request), and the two item bodies (fetched on demand).
    /// </summary>
    /// <returns>Source label and text pairs.</returns>
    public static TheoryData<string, string> AllKnowledgeText()
    {
        var set = new AdvancedPermissionsKnowledgeSet();
        var items = ((IAIKnowledgeSet)set).GetItemsAsync(CancellationToken.None).GetAwaiter().GetResult();
        var data = new TheoryData<string, string> { { "set description", set.Description ?? string.Empty } };
        foreach (var item in items)
        {
            data.Add($"{item.Key} description", item.Description ?? string.Empty);
            data.Add($"{item.Key} content", item.GetContentAsync(CancellationToken.None).GetAwaiter().GetResult());
        }

        return data;
    }

    /// <summary>The always-on grounding for a document, a Library item and no focused entity.</summary>
    /// <returns>Each variant of the grounding text.</returns>
    private static IEnumerable<string> AllGroundingVariants()
    {
        foreach (var entityType in new[] { "document", "element", null })
        {
            var context = new AIRuntimeContext([]);
            if (entityType is not null)
            {
                context.SetValue(Constants.ContextKeys.EntityType, entityType);
            }

            new AdvancedPermissionsGroundingContributor().Contribute(context);
            yield return Assert.Single(context.SystemMessageParts);
        }
    }

    /// <summary>
    /// Phrases that contradict the terminology rules. Each was found in a real description during the
    /// prompt audit; together they cover the four banned constructs (role-for-user-group, permission-as-
    /// action, bare Allow/Deny noun, entry-as-rule).
    /// </summary>
    public static readonly string[] BannedPhrases =
    [
        "permission Deny",   // bare Deny noun, one word from the banned "a Deny permission"
        "action's",          // the permission IS the action — "each action's result"
        "denied action",
        "which role",
        "for one role",
        "for role X",
        "a specific role",
        "single role",
        "descendants' rules", // entries are entries, never rules
        "roleAlias",          // the argument is userGroup; naming an old one would send the model wrong
        "userGroupAlias",     // renamed to userGroup in 19.0.0: it takes a display name or an alias
        "all-roles",          // the subject value is all-user-groups
        "scope=role",         // the audit scope value is user-group
    ];

    /// <summary>
    /// No tool description may contain a phrase that contradicts the terminology the system prompt
    /// mandates, because the description is in context every turn and teaches by example.
    /// </summary>
    /// <param name="toolName">The tool whose description is checked.</param>
    /// <param name="description">The description text.</param>
    [Theory]
    [MemberData(nameof(AllDescriptions))]
    public void Description_UsesNoBannedTerminology(string toolName, string description)
    {
        var violations = BannedPhrases
            .Where(p => description.Contains(p, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"{toolName} description contradicts the copilot's own terminology rules: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// The knowledge text teaches by example exactly like a tool description does, and its bodies are the
    /// longest model-visible prose the package ships, so it answers to the same banned list.
    /// </summary>
    /// <param name="source">Which piece of knowledge text is checked.</param>
    /// <param name="text">The text.</param>
    [Theory]
    [MemberData(nameof(AllKnowledgeText))]
    public void KnowledgeText_UsesNoBannedTerminology(string source, string text)
    {
        var violations = BannedPhrases
            .Where(p => text.Contains(p, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"Knowledge {source} contradicts the copilot's own terminology rules: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// <c>uap_explain_concepts</c> and <c>uap_explain_editors</c> became knowledge items. Any model-visible
    /// text that still names them would send the model to call a tool that no longer exists, so every
    /// source is checked: the remaining tools' descriptions, the knowledge text, and the grounding.
    /// </summary>
    [Fact]
    public void ModelVisibleText_NeverNamesARemovedTool()
    {
        var texts = AllDescriptions().Select(row => (string)row[1])
            .Concat(AllKnowledgeText().Select(row => (string)row[1]))
            .Concat(AllGroundingVariants());

        Assert.All(texts, text =>
        {
            Assert.DoesNotContain("uap_explain_concepts", text, StringComparison.Ordinal);
            Assert.DoesNotContain("uap_explain_editors", text, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// A whole-word "verb" or "verbs". Whole-word, so "verbatim" is not caught.
    /// </summary>
    private static readonly Regex VerbWord = new(@"\bverbs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// After the 19.0.0 schema renames, no text the model reads may still say "verb" or
    /// <c>userGroupAlias</c>: the arguments are <c>permission</c> and <c>userGroup</c>, and the terminology
    /// rule calls an action a permission. A leftover in a description or an error message would teach the
    /// old name back, or send the model to an argument that no longer exists.
    /// </summary>
    /// <remarks>
    /// The sources are every tool description, every <see cref="DescriptionAttribute"/> on the argument
    /// records, the knowledge text, every grounding variant, and every string literal compiled into the
    /// package — which is where the returned error messages live ("A userGroup is required …"). Reading the
    /// literals out of the IL catches an error message no test happens to trigger.
    /// </remarks>
    [Fact]
    public void ModelVisibleText_NeverSaysVerbOrUserGroupAlias()
    {
        var argumentDescriptions = new[] { typeof(Models.ExplainAccessArgs), typeof(Models.ExplainLibraryAccessArgs), typeof(Models.AuditPermissionsArgs) }
            .SelectMany(t => t.GetProperties())
            .Select(p => p.GetCustomAttribute<DescriptionAttribute>()?.Description)
            .OfType<string>()
            .ToList();
        Assert.NotEmpty(argumentDescriptions);

        var literals = StringLiteralsIn(typeof(ExplainAccessTool).Assembly).ToList();
        Assert.Contains(literals, l => l.Contains("is required when", StringComparison.Ordinal));

        var texts = AllDescriptions().Select(row => (string)row[1])
            .Concat(AllKnowledgeText().Select(row => (string)row[1]))
            .Concat(AllGroundingVariants())
            .Concat(argumentDescriptions)
            .Concat(literals);

        var violations = texts
            .Where(t => VerbWord.IsMatch(t) || t.Contains("userGroupAlias", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Length > 120 ? t[..120] + "…" : t)
            .Distinct()
            .ToList();

        Assert.True(
            violations.Count == 0,
            "Model-visible text still says 'verb' or 'userGroupAlias':" + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    /// <summary>
    /// Base 19.0.0 follows Umbraco 19's label ("Select element start node" on the user group): the Library's
    /// start nodes are <i>element start nodes</i>, and the no-start-node state follows any upgrade from
    /// Umbraco 17 or earlier, not only to 18. Every model-visible text uses those names, so the copilot never
    /// sends an editor looking for a "Library start node" setting that the backoffice does not show.
    /// </summary>
    [Fact]
    public void ModelVisibleText_SaysElementStartNodeAndNoUmbraco18Upgrade()
    {
        var argumentDescriptions = new[] { typeof(Models.ExplainAccessArgs), typeof(Models.ExplainLibraryAccessArgs), typeof(Models.AuditPermissionsArgs) }
            .SelectMany(t => t.GetProperties())
            .Select(p => p.GetCustomAttribute<DescriptionAttribute>()?.Description)
            .OfType<string>();

        var texts = AllDescriptions().Select(row => (string)row[1])
            .Concat(AllKnowledgeText().Select(row => (string)row[1]))
            .Concat(AllGroundingVariants())
            .Concat(argumentDescriptions)
            .Concat(StringLiteralsIn(typeof(ExplainAccessTool).Assembly));

        var violations = texts
            .Where(t => t.Contains("Library start node", StringComparison.OrdinalIgnoreCase)
                || t.Contains("upgrade to Umbraco 18", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Length > 120 ? t[..120] + "…" : t)
            .Distinct()
            .ToList();

        Assert.True(
            violations.Count == 0,
            "Model-visible text still says 'Library start node' or 'upgrade to Umbraco 18':" + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    /// <summary>Every IL opcode, by its value, for walking method bodies.</summary>
    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>
    /// Every string literal (<c>ldstr</c>) in every method and constructor body of an assembly, including
    /// the compiler-generated async state machines where the tools build their error messages.
    /// </summary>
    /// <remarks>
    /// Two kinds of literal are left out because the model never reads them: code a source generator adds
    /// outside the package's namespace (the build embeds the XML documentation for OpenAPI that way), and
    /// members the compiler synthesizes, such as a record's <c>PrintMembers</c>, which spell out internal
    /// property names for <c>ToString</c> only.
    /// </remarks>
    /// <param name="assembly">The assembly to read.</param>
    /// <returns>The literals, in no particular order.</returns>
    private static IEnumerable<string> StringLiteralsIn(Assembly assembly)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                                 | BindingFlags.Static | BindingFlags.DeclaredOnly;
        const string ownNamespace = "Umbraco.Community.AdvancedPermissions.AI";

        foreach (var type in assembly.GetTypes().Where(t => t.Namespace?.StartsWith(ownNamespace, StringComparison.Ordinal) == true))
        {
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all))
                         .Where(m => !m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false)))
            {
                var il = method.GetMethodBody()?.GetILAsByteArray();
                if (il is null)
                {
                    continue;
                }

                var i = 0;
                while (i < il.Length)
                {
                    var twoByte = il[i] == 0xFE;
                    var value = twoByte ? unchecked((short)(0xFE00 | il[i + 1])) : il[i];
                    i += twoByte ? 2 : 1;

                    var opCode = OpCodesByValue[value];
                    if (opCode == OpCodes.Ldstr)
                    {
                        yield return method.Module.ResolveString(BitConverter.ToInt32(il, i));
                    }

                    i += OperandSize(opCode.OperandType, il, i);
                }
            }
        }
    }

    /// <summary>The size in bytes of an instruction's operand.</summary>
    /// <param name="operandType">The opcode's operand type.</param>
    /// <param name="il">The method body, for the switch instruction's variable-length table.</param>
    /// <param name="offset">Where the operand starts.</param>
    /// <returns>The operand size.</returns>
    private static int OperandSize(OperandType operandType, byte[] il, int offset) => operandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, offset)),
        _ => 4,
    };

    /// <summary>
    /// The two tools that talk about groups must name them "user groups", matching the prompt, so the
    /// model sees the mandated wording modelled rather than merely instructed.
    /// </summary>
    /// <param name="toolName">The tool whose description is checked.</param>
    [Theory]
    [InlineData("uap_explain_access")]
    [InlineData("uap_audit_permissions")]
    public void Description_NamesUserGroups(string toolName)
    {
        var description = toolName == "uap_explain_access"
            ? NewExplainAccess().Description
            : NewAudit().Description;

        Assert.Contains("user group", description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Both Haiku and Opus concluded an unpublished node could not be checked, after an unrelated content
    /// tool failed on it. Permissions do not care about publish state, so the description has to say so —
    /// otherwise a neighbouring tool's limitation is silently attributed to ours.
    /// </summary>
    [Fact]
    public void ExplainDescription_SaysPublishStateIsIrrelevant()
    {
        var description = NewExplainAccess().Description;

        Assert.Contains("published", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("draft", description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// "Why can I delete this but not its parent?" needs two calls and a comparison. Left to improvise,
    /// models instead inferred the second node's verdict from the first — or fabricated it. The description
    /// must name the pattern and point at the ancestor chain that makes it possible.
    /// </summary>
    [Fact]
    public void ExplainDescription_ExplainsHowToCompareTwoNodes()
    {
        var description = NewExplainAccess().Description;

        Assert.Contains("ancestors", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("once per node", description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Base 19.0.0 (#69): an allowed Create Document Blueprint is unusable without Document Blueprint access.
    /// The tool keeps "Allowed" (as the base viewer does) and adds <c>documentBlueprintAccess</c>, so the
    /// description must tell the model to relay that note and not to say the editor can create a blueprint
    /// when it says the action won't appear — or the "Allowed" alone would be relayed as a yes.
    /// </summary>
    [Fact]
    public void ExplainDescription_SaysToRelayDocumentBlueprintAccess()
    {
        var description = NewExplainAccess().Description;

        Assert.Contains("`documentBlueprintAccess`", description, StringComparison.Ordinal);
        Assert.Contains("won't appear", description, StringComparison.Ordinal);
        Assert.Contains("`noDocumentBlueprintAccessUserGroups`", description, StringComparison.Ordinal);
    }

    /// <summary>
    /// The explain tools attach <c>startNodes</c> only when start nodes block the subject, so a result
    /// without it is silent about them. In the 18.1.0-rc.1 live test the model read that silence as "the
    /// result doesn't take Library start nodes into account" — a false claim to an editor. The description
    /// must say start nodes are always checked and what their absence from a result means.
    /// </summary>
    /// <param name="toolName">The tool whose description is checked.</param>
    [Theory]
    [InlineData("uap_explain_access")]
    [InlineData("uap_explain_library_access")]
    public void ExplainDescription_SaysAResultWithoutStartNodesMeansTheyDoNotBlock(string toolName)
    {
        var description = toolName == "uap_explain_access"
            ? NewExplainAccess().Description
            : NewExplainLibraryAccess().Description;

        Assert.Contains("start nodes are always checked", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no `startNodes` means", description, StringComparison.Ordinal);
        Assert.Contains("never say start nodes were not taken into account", description, StringComparison.Ordinal);
    }

    /// <summary>
    /// Live test 2026-12-07: "Why can't Rita update Blog?" asked from a dashboard got "send me the GUID
    /// keys". The description must offer the page's name and the person's name or email, and say never to
    /// ask the editor for a key.
    /// </summary>
    [Fact]
    public void ExplainDescription_OffersNamesInsteadOfKeys()
    {
        var description = NewExplainAccess().Description;

        Assert.Contains("`nodeName`", description, StringComparison.Ordinal);
        Assert.Contains("`user`", description, StringComparison.Ordinal);
        Assert.Contains("email", description, StringComparison.Ordinal);
        Assert.Contains("never ask the editor for a key", description, StringComparison.Ordinal);
    }

    /// <summary>
    /// "Can't empty the recycle bin", "can't create at the top of the tree", "can't restore": these places
    /// have no node, so the model only finds them through <c>place</c>. Both explain tools must name it, its
    /// two values, the questions they answer, and that a start-node block there is never fixed by an entry.
    /// </summary>
    /// <param name="toolName">The tool whose description is checked.</param>
    [Theory]
    [InlineData("uap_explain_access")]
    [InlineData("uap_explain_library_access")]
    public void ExplainDescription_MentionsPlace(string toolName)
    {
        var description = toolName == "uap_explain_access"
            ? NewExplainAccess().Description
            : NewExplainLibraryAccess().Description;

        Assert.Contains("`place`", description, StringComparison.Ordinal);
        Assert.Contains("`root`", description, StringComparison.Ordinal);
        Assert.Contains("`recycle-bin`", description, StringComparison.Ordinal);
        Assert.Contains("can't empty the recycle bin", description, StringComparison.Ordinal);
        Assert.Contains("can't restore", description, StringComparison.Ordinal);
        Assert.Contains("Default permissions row", description, StringComparison.Ordinal);
        Assert.Contains("include the root", description, StringComparison.Ordinal);
    }

    /// <summary>The content tool's description names the top-of-the-tree question in the editor's words.</summary>
    [Fact]
    public void ExplainDescription_MentionsTheTopOfTheTree()
    {
        Assert.Contains("can't create at the top of the tree", NewExplainAccess().Description, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Library tool takes a person's name or email as well (the same <c>user</c> argument as the
    /// content tool), so its description must offer it and say never to ask for a key.
    /// </summary>
    [Fact]
    public void LibraryDescription_OffersTheUserByName()
    {
        var description = NewExplainLibraryAccess().Description;

        Assert.Contains("`user`", description, StringComparison.Ordinal);
        Assert.Contains("email", description, StringComparison.Ordinal);
        Assert.Contains("never ask the editor for a key", description, StringComparison.Ordinal);
    }

    /// <summary>
    /// The audit tool's description invites "is anything misconfigured?", but its <c>scope</c> defaults to
    /// a single user group and errors without one. The description must therefore say which scope answers
    /// a site-wide question, or that invitation is a trap.
    /// </summary>
    [Fact]
    public void AuditDescription_SaysWhichScopeAnswersASiteWideQuestion()
    {
        var description = NewAudit().Description;

        Assert.Contains("scope=all", description, StringComparison.OrdinalIgnoreCase);
    }
}
