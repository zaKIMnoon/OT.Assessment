using Microsoft.AspNetCore.Mvc;
using OT.Assessment.Shared;

namespace OT.Assessment.App.Controllers;

[ApiController]
[Route("api/player")]
public sealed class PlayerController(ILogger<PlayerController> logger) : ControllerBase
{
    [HttpPost("casinowager")]
    public async Task<IActionResult> SubmitWager(
        [FromBody] CasinoWager wager, [FromServices] IWagerPublisher publisher, CancellationToken cancellationToken)
    {
        if (!wager.IsValid())
        {
            logger.LogWarning("Rejected an invalid casino wager.");
            return BadRequest("Wager ID, account ID, username, game, provider, amount and creation date must be valid.");
        }

        try
        {
            await publisher.PublishAsync(wager, cancellationToken);
        }
        catch (BrokerUnavailableException ex)
        {
            logger.LogWarning(ex, "Wager {WagerId} could not be confirmed; the client may retry.", wager.WagerId);
            Response.Headers.RetryAfter = WagerPublisher.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "Publishing is temporarily unavailable. Retry the same wager with the same wagerId." });
        }
        logger.LogInformation("Accepted casino wager {WagerId}.", wager.WagerId);
        return Accepted();
    }

    [HttpGet("{playerId:guid}/casino")]
    public async Task<IActionResult> GetWagers(
        Guid playerId, [FromQuery] int? page, [FromQuery] int? pageSize,
        [FromServices] IPlayerQueries queries, CancellationToken cancellationToken)
    {
        var currentPage = page ?? 1;
        var size = pageSize ?? 10;
        if (currentPage < 1 || size is < 1 or > 1000)
            return BadRequest("Page must be positive and pageSize must be between 1 and 1000.");

        return Ok(await queries.GetWagersAsync(playerId, currentPage, size, cancellationToken));
    }

    [HttpGet("topSpenders")]
    public async Task<IActionResult> GetTopSpenders(
        [FromQuery] int? count, [FromServices] IPlayerQueries queries, CancellationToken cancellationToken)
    {
        var limit = count ?? 10;
        if (limit is < 1 or > 1000)
            return BadRequest("Count must be between 1 and 1000.");

        return Ok(await queries.GetTopSpendersAsync(limit, cancellationToken));
    }
}
