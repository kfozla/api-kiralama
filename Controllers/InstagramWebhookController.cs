
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Route("api/instagram/webhook")]
public sealed class InstagramWebhookController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly ILogger<InstagramWebhookController> _logger;

    public InstagramWebhookController(
        IConfiguration config,
        ILogger<InstagramWebhookController> logger)
    {
        _config = config;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Verify()
    {
        var mode = Request.Query["hub.mode"].ToString();
        var token = Request.Query["hub.verify_token"].ToString();
        var challenge = Request.Query["hub.challenge"].ToString();

        var expected = _config["Instagram:WebhookVerifyToken"];

        if (string.IsNullOrEmpty(expected))
            return StatusCode(500);

        if (mode != "subscribe" ||
            !string.Equals(token, expected, StringComparison.Ordinal) ||
            string.IsNullOrEmpty(challenge))
        {
            return Forbid();
        }

        return Content(challenge, "text/plain");
    }

    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        var appSecret = _config["Instagram:AppSecret"];

        if (string.IsNullOrEmpty(appSecret))
            return StatusCode(500);

        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var payload = buffer.ToArray();

        var signature = Request.Headers["X-Hub-Signature-256"].ToString();

        if (!signature.StartsWith("sha256=", StringComparison.Ordinal))
            return Unauthorized();

        var supplied = signature["sha256=".Length..];

        byte[] receivedSignature;

        if (supplied.Length != 64)
            return Unauthorized();

        try
        {
            receivedSignature = Convert.FromHexString(supplied);
        }
        catch (FormatException)
        {
            return Unauthorized();
        }

        using var hmac = new HMACSHA256(
            Encoding.UTF8.GetBytes(appSecret)
        );

        var expectedSignature = hmac.ComputeHash(payload);

        if (!CryptographicOperations.FixedTimeEquals(
                expectedSignature,
                receivedSignature))
        {
            return Unauthorized();
        }

        // Bir sonraki adımda JSON'u ayrıştırıp
        // InstagramMessages tablosuna kaydedeceğiz.
        _logger.LogInformation(
            "Verified Instagram webhook received ({Length} bytes)",
            payload.Length);

        return Ok();
    }
}
