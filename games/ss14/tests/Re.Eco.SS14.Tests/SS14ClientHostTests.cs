using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14ClientHostTests
{
    [Fact]
    public void RedialArgumentsPreserveAnonymousIdentityAndReason()
    {
        var arguments = SS14Redial.PlayArguments(
            "ss14://next.example:1212", "following a friend", anonymous: true, accountId: "acct-1");

        arguments.Should().Contain("--anonymous");
        arguments.Should().NotContain("--account");
        arguments.Should().ContainInOrder("--redial-reason", "following a friend");
        arguments.Should().Contain("ss14://next.example:1212");
    }

    [Fact]
    public void RedialArgumentsPreserveTheNamedAccount()
    {
        var arguments = SS14Redial.PlayArguments(
            "ss14://next.example", "vote ended", anonymous: false, accountId: "acct-1");

        arguments.Should().ContainInOrder("--account", "acct-1");
        arguments.Should().NotContain("--anonymous");
    }

    [Fact]
    public void SessionPreambleRecordsTheReasonAndRedactsTheToken()
    {
        var writer = new StringWriter();
        SS14ClientHost.WriteSessionPreamble(
            writer,
            "follow access_token=secret-token",
            ["secret-token"]);

        var text = writer.ToString();
        text.Should().Contain("redial-reason=follow access_token=[redacted]");
        text.Should().NotContain("secret-token");
    }

    [Fact]
    public void BlankRedialReasonWritesNoPreamble()
    {
        var writer = new StringWriter();
        SS14ClientHost.WriteSessionPreamble(writer, "  ", []);
        writer.ToString().Should().BeEmpty();
    }
}
