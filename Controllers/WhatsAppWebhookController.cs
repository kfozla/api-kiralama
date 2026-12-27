using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using api_kiralama.Services;

namespace api_kiralama.Controllers;

[ApiController]
[Route("api/whatsapp/webhook")]
[AllowAnonymous] // Meta does not send your admin JWT; POST is authenticated by its HMAC signature.
public class WhatsAppWebhookController<TDbContext>(
    MetaPanel configuration,
    WhatsAppWebhookProcessor<TDbContext> processor,
    ILogger<WhatsAppWebhookController<TDbContext>> logger) : ControllerBase
    where TDbContext : DbContext
{
    [HttpGet]
    public async Task<IActionResult> Verify(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? token,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expected = (await configuration.Oku(HttpContext.RequestAborted)).WhatsAppVerify;
        if (string.IsNullOrWhiteSpace(expected) || mode != "subscribe" || token != expected || challenge is null)
            return Forbid();
        return Content(challenge, "text/plain");
    }

    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var rawBody = await reader.ReadToEndAsync(ct);
        var secret = (await configuration.Oku(ct)).WaImza;
        var signature = Request.Headers["X-Hub-Signature-256"].ToString();
        if (!ValidSignature(rawBody, signature, secret)) return Unauthorized();
        try
        {
            await processor.ProcessAsync(rawBody, ct);
            return Ok();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not process WhatsApp webhook");
            return StatusCode(500); // Meta can retry failures.
        }
    }

    private static bool ValidSignature(string body, string signature, string? appSecret)
    {
        if (string.IsNullOrWhiteSpace(appSecret) || !signature.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        try
        {
            var actual = Convert.FromHexString(signature[7..]);
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), Encoding.UTF8.GetBytes(body));
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException) { return false; }
    }
}
