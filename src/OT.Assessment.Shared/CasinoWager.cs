namespace OT.Assessment.Shared;

public record CasinoWager(
    Guid WagerId,
    Guid AccountId,
    string? Username,
    string? GameName,
    string? Provider,
    decimal Amount,
    DateTimeOffset CreatedDateTime)
{
    public bool IsValid() =>
        WagerId != Guid.Empty &&
        AccountId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(Username) && Username.Length <= 200 &&
        !string.IsNullOrWhiteSpace(GameName) && GameName.Length <= 200 &&
        !string.IsNullOrWhiteSpace(Provider) && Provider.Length <= 200 &&
        Amount >= 0 && Amount < 10_000_000_000_000m &&
        decimal.Round(Amount, 16) == Amount &&
        CreatedDateTime != default;
}
