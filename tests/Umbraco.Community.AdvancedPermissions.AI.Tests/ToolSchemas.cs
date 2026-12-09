using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Builds a tool's argument schema the way Umbraco AI does: <see cref="AIJsonUtilities.CreateJsonSchema"/>
/// with Umbraco AI's serializer options, so the names a test checks are the names the model sees.
/// </summary>
internal static class ToolSchemas
{
    /// <summary>Builds the JSON schema of a tool's argument record.</summary>
    /// <remarks>
    /// Each call works on its own copy of Umbraco AI's options. <c>CreateJsonSchema</c> sets a type-info
    /// resolver on the options it is given, and the originals are one shared, static instance: with xUnit
    /// running test classes in parallel, two tests reaching it at once made one of them throw "This
    /// JsonSerializerOptions instance is read-only" (it failed the v19.0.0-rc.1 publish run). The copy keeps
    /// the naming policy and converters, so the schema is still the one the model sees.
    /// </remarks>
    /// <param name="argsType">The argument record type.</param>
    /// <returns>The schema.</returns>
    public static JsonElement For(Type argsType) =>
        AIJsonUtilities.CreateJsonSchema(
            argsType,
            description: null,
            hasDefaultValue: false,
            defaultValue: null,
            serializerOptions: new JsonSerializerOptions(global::Umbraco.AI.Core.Constants.DefaultJsonSerializerOptions));
}
