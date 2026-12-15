using System.Text.Json;
using OT.Assessment.Shared;
using Xunit;

namespace OT.Assessment.Tests;

public class CasinoWagerTests
{
    private static CasinoWager ValidWager() => new(
        Guid.Parse("aa6700eb-1a06-483e-9739-d293dc7a9383"),
        Guid.Parse("5ac75fec-23e9-27d1-b660-179eee70003d"),
        "Jay.Bernhard67", "Ergonomic Granite Cheese", "Ergonomic Soft Fish",
        38273.974454660885m, DateTimeOffset.Parse("2024-05-04T02:25:05.9906387+02:00"));

    [Fact]
    public void AssessmentPayloadIsAcceptedWithoutLosingItsAmount()
    {
        const string json = """
            {
                "wagerId": "aa6700eb-1a06-483e-9739-d293dc7a9383",
                "accountId": "5ac75fec-23e9-27d1-b660-179eee70003d",
                "Username": "Jay.Bernhard67",
                "gameName": "Ergonomic Granite Cheese",
                "provider": "Ergonomic Soft Fish",
                "amount": 38273.974454660885,
                "createdDateTime": "2024-05-04T02:25:05.9906387+02:00",
                "sessionData": "not stored"
            }
            """;

        var wager = JsonSerializer.Deserialize<CasinoWager>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(wager);
        Assert.True(wager.IsValid());
        Assert.Equal(38273.974454660885m, wager.Amount);
        Assert.Equal(TimeSpan.FromHours(2), wager.CreatedDateTime.Offset);
    }

    [Fact]
    public void MissingIdentifiersOrCreationDateAreRejected()
    {
        var wager = ValidWager();
        Assert.False((wager with { WagerId = Guid.Empty }).IsValid());
        Assert.False((wager with { AccountId = Guid.Empty }).IsValid());
        Assert.False((wager with { CreatedDateTime = default }).IsValid());
    }

    [Fact]
    public void MissingOrOversizedTextIsRejected()
    {
        var wager = ValidWager();
        Assert.False((wager with { Username = null }).IsValid());
        Assert.False((wager with { GameName = "  " }).IsValid());
        Assert.False((wager with { Provider = new string('a', 201) }).IsValid());
        Assert.True((wager with { Provider = new string('a', 200) }).IsValid());
    }

    [Fact]
    public void AmountMustFitDatabasePrecisionAndBeNonnegative()
    {
        var wager = ValidWager();
        Assert.True((wager with { Amount = 0 }).IsValid());
        Assert.True((wager with { Amount = 0.1234567890123456m }).IsValid());
        Assert.False((wager with { Amount = -0.01m }).IsValid());
        Assert.False((wager with { Amount = 0.12345678901234567m }).IsValid());
        Assert.False((wager with { Amount = 10_000_000_000_000m }).IsValid());
    }

    [Fact]
    public void AmountJustBelowUpperBoundIsAccepted()
    {
        var wager = ValidWager() with { Amount = 9_999_999_999_999.99999999999999m };

        Assert.True(wager.IsValid());
    }

    [Fact]
    public void MissingGameAndProviderAreRejected()
    {
        var wager = ValidWager();

        Assert.False((wager with { GameName = null }).IsValid());
        Assert.False((wager with { Provider = "" }).IsValid());
        Assert.False((wager with { Username = new string('a', 201) }).IsValid());
    }
}
