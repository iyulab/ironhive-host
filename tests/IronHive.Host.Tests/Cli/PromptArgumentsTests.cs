using AwesomeAssertions;
using IronHive.Cli.Infrastructure;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// A prompt that starts with a dash (a markdown bullet) is the option's value: the parser would otherwise read it as an
/// option and end the run with «Option does not have a name» before the agent started.
/// </summary>
public class PromptArgumentsTests
{
    [Theory]
    [InlineData("-p")]
    [InlineData("--prompt")]
    public void ABulletPrompt_BecomesTheOptionsOwnValue(string option)
    {
        var args = PromptArguments.Normalize(["run", "--json", option, "- You are given a file.\n- Fix it.", "--provider", "gpustack"]);

        args.Should().Equal("run", "--json", "--prompt=- You are given a file.\n- Fix it.", "--provider", "gpustack");
    }

    [Theory]
    [InlineData("fix the bug")]
    [InlineData("")]
    public void OtherValues_PassThroughUntouched(string value)
    {
        string[] args = ["run", "-p", value];

        PromptArguments.Normalize(args).Should().Equal(args);
    }

    [Fact]
    public void APromptAlreadyInTheEqualsForm_IsLeftAlone()
    {
        string[] args = ["run", "--prompt=- a bullet", "--json"];

        PromptArguments.Normalize(args).Should().Equal(args);
    }

    [Theory]
    [InlineData("run", "-p", "--yolo")]
    [InlineData("run", "--prompt", "-x")]
    [InlineData("run", "--", "--yolo")]
    [InlineData("run", "--", "fix the bug")]
    [InlineData("run", "--", "- a bullet")]
    public void WhatStandsWhereThePromptBelongs_IsThePrompt(string command, string before, string text) =>
        PromptArguments.Normalize([command, "--output", "json", before, text]).Should().Equal(command, "--output", "json", "--prompt=" + text);

    [Fact]
    public void ACommandWithoutAPrompt_KeepsItsOwnMeaningOfTheOption()
    {
        string[] args = ["models", "-p", "--help"];

        PromptArguments.Normalize(args).Should().Equal(args);
        PromptArguments.Normalize(["-p", "--help"]).Should().Equal("--prompt=--help");
    }

    [Fact]
    public void ASeparatorWithNothingAfterIt_AndASecondArgument_StayForTheParser()
    {
        PromptArguments.Normalize(["run", "--json", "--"]).Should().Equal("run", "--json");
        PromptArguments.Normalize(["run", "--", "one", "two"]).Should().Equal("run", "--prompt=one", "two");
    }

    [Fact]
    public void NoArguments_AndATrailingOption_AreSafe()
    {
        PromptArguments.Normalize([]).Should().BeEmpty();
        PromptArguments.Normalize(["run", "-p"]).Should().Equal("run", "-p");
    }
}
