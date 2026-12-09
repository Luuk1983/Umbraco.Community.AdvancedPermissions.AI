using System.Text.Json;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Xunit;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>Tests for the shared schema helper the schema tests build on.</summary>
public sealed class ToolSchemasTests
{
    /// <summary>
    /// The v19.0.0-rc.1 publish run failed on a schema test that passed in CI and locally: "This
    /// JsonSerializerOptions instance is read-only". <c>CreateJsonSchema</c> sets a type-info resolver on the
    /// options it is given when they have none yet, and Umbraco AI's options are one shared, static instance.
    /// xUnit runs test classes in parallel, so two schema tests (or a schema test and a test that serializes)
    /// could reach that instance at the same moment: one froze it while the other was about to set it.
    /// The helper must build schemas from many threads at once.
    /// </summary>
    [Fact]
    public void For_ManyAtOnce_AllBuildTheSchema()
    {
        Type[] types = [typeof(ExplainAccessArgs), typeof(ExplainLibraryAccessArgs), typeof(AuditPermissionsArgs)];

        var schemas = new JsonElement[64];
        Parallel.For(0, schemas.Length, i => schemas[i] = ToolSchemas.For(types[i % types.Length]));

        Assert.All(schemas, s => Assert.True(s.TryGetProperty("properties", out _)));
    }
}
