using AwesomeAssertions;
using IronHive.Host.Config;

namespace IronHive.Host.Tests.Config;

public class IncompleteProviderBlocksTests
{
    [Fact]
    public void AKeyWithoutAModel_NamesTheProviderAndWhatToSet()
    {
        var config = new IronHiveConfig { Anthropic = { ApiKey = "k" } };

        ProviderBlocks.Incomplete(config).Should().ContainSingle()
            .Which.Message.Should().Be("anthropic has an API key but is not used: set anthropic.model (ANTHROPIC_MODEL).");
    }

    [Fact]
    public void AKeyWithoutAnEndpoint_NamesBoth()
    {
        var config = new IronHiveConfig { GpuStack = { ApiKey = "k", Endpoint = string.Empty } };

        ProviderBlocks.Incomplete(config).Should().ContainSingle()
            .Which.Message.Should().Contain("GPUSTACK_ENDPOINT").And.Contain("GPUSTACK_MODEL");
    }

    [Fact]
    public void AnEndpointWithoutAModel_IsStarted_WhereTheKeyIsOptional()
    {
        var config = new IronHiveConfig { OpenAICompatible = { Endpoint = "http://localhost:8000/v1" } };

        ProviderBlocks.Incomplete(config).Should().ContainSingle()
            .Which.Message.Should().Contain("openaiCompatible has an endpoint").And.Contain("OPENAI_COMPATIBLE_MODEL");
    }

    [Fact]
    public void WhatIsComplete_OrNeverStarted_IsNotNamed()
    {
        ProviderBlocks.Incomplete(new IronHiveConfig()).Should().BeEmpty();
        ProviderBlocks.Incomplete(new IronHiveConfig { OpenAI = { ApiKey = "k", Model = "m" } }).Should().BeEmpty();
    }
}
