using System.Reflection;

namespace iPath.Similarity.Tests;

public sealed class ConventionTests
{
    // Ground rule (A4): every test has a hard timeout.
    [Fact(Timeout = 60_000)]
    public void TestMethods_InThisAssembly_AllHaveATimeout() =>
        typeof(ConventionTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => m.GetCustomAttribute<FactAttribute>())
            .Where(f => f is not null)
            .Should().NotBeEmpty().And.OnlyContain(f => f!.Timeout > 0);
}
