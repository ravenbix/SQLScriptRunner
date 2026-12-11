using System;
using System.Reflection;
using Xunit;

namespace SQLScriptRunner.Engine.Tests;

public class EngineLayoutTests
{
    [Fact]
    public void The_engine_has_no_Avalonia_reference()
    {
        var engine = Assembly.Load("SQLScriptRunner.Engine");

        Assert.DoesNotContain(
            engine.GetReferencedAssemblies(),
            reference => reference.Name!.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase));
    }
}
