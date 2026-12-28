using AwesomeAssertions;
using IronHive.Agent.Providers;
using IronHive.Host.Providers;
using TokenMeter;
using Xunit;

namespace IronHive.Host.Tests.Providers;

public class ModelPriceDateTests
{
    private static readonly ModelInfo Priced = new()
    {
        ModelId = "m",
        InputPricePerMillion = 1m,
        OutputPricePerMillion = 5m,
        ScheduledPrices = [new ScheduledPrice { EffectiveFrom = new DateOnly(2027, 1, 1), InputPricePerMillion = 2m, OutputPricePerMillion = 10m }],
    };

    [Theory]
    [InlineData("2026-12-31", 1, 5)]
    [InlineData("2027-01-01", 2, 10)]
    public void A_listed_model_has_the_prices_of_the_day(string date, int input, int output)
    {
        var listed = IronhiveChatClientProvider.WithPrices(
            new AvailableModelInfo { ModelId = "m", Provider = "p" }, Priced, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture));

        listed.InputPricePerMillion.Should().Be(input);
        listed.OutputPricePerMillion.Should().Be(output);
    }
}
