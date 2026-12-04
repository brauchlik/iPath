using iPath.Domain.Common;

namespace iPath.Domain.Tests.Common;

public sealed class ResultTests
{
    private static readonly Error SomeError = Error.NotFound("Test.NotFound", "Not found.");

    [Fact(Timeout = 60_000)]
    public void Value_OnFailure_Throws()
    {
        Result<int, Error> result = SomeError;

        var act = () => result.Value;

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(Timeout = 60_000)]
    public void Error_OnSuccess_Throws()
    {
        Result<int, Error> result = 42;

        var act = () => result.Error;

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(Timeout = 60_000)]
    public void Match_OnSuccess_UsesSuccessBranch()
    {
        Result<int, Error> result = 42;

        var text = result.Match(v => $"value {v}", e => e.Code);

        text.Should().Be("value 42");
    }

    [Fact(Timeout = 60_000)]
    public void IsFailure_ThroughStatusInterface_ReportsFailure()
    {
        IResultStatus result = Result<int, Error>.Failure(SomeError);

        result.IsFailure.Should().BeTrue();
    }
}
