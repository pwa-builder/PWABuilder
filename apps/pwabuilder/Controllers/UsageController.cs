using Microsoft.AspNetCore.Mvc;
using Microsoft.PWABuilder.Common;

namespace PWABuilder.Controllers;

/// <summary>Records visits only; browsers cannot report package successes.</summary>
[ApiController]
[Route("api/usage/visit")]
public sealed class UsageController(IUsageAnalytics usage) : ControllerBase
{
    /// <summary>Records an anonymous visit without accepting payloads, timestamps, URLs, or metric names.</summary>
    [HttpPost]
    [RequestSizeLimit(0)]
    public async Task<IActionResult> Visit()
    {
        var visitor = Request.Headers[UsageMetrics.VisitorHeader];
        if (visitor.Count is not 1 || !UsageMetrics.IsVisitor(visitor[0]))
        {
            return BadRequest(new { message = "A valid anonymous browser identifier is required." });
        }
        await usage.RecordAsync(visitor[0], UsageMetrics.Visit);
        return NoContent();
    }
}
