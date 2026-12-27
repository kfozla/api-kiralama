
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using api_kiralama.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/instagram/webhook")]
public sealed class InstagramWebhookController : ControllerBase
{
    private readonly MetaPanel _config;
    private readonly ILogger<InstagramWebhookController> _logger;
    private readonly InstagramWebhookProcessor _processor;

    public InstagramWebhookController(
        MetaPanel config,
        ILogger<InstagramWebhookController> logger,
        InstagramWebhookProcessor processor)
    {
        _config = config;
        _logger = logger;
        _processor = processor;
    }

    // GET /api/instagram/webhook
    // Meta webhook doğrulaması
    [HttpGet]
    public async Task<IActionResult> Verify()
    {
        var mode = Request.Query["hub.mode"].ToString();
        var token = Request.Query["hub.verify_token"].ToString();
        var challenge = Request.Query["hub.challenge"].ToString();

        var expectedToken = (await _config.Oku(HttpContext.RequestAborted)).InstagramVerify;

        if (string.IsNullOrWhiteSpace(expectedToken))
        {
            _logger.LogError(
                "Instagram WebhookVerifyToken is not configured.");

            return StatusCode(500);
        }

        if (mode != "subscribe" ||
            !string.Equals(
                token,
                expectedToken,
                StringComparison.Ordinal) ||
            string.IsNullOrEmpty(challenge))
        {
            _logger.LogWarning(
                "Instagram webhook verification failed.");

            return Forbid();
        }

        _logger.LogInformation(
            "Instagram webhook verification successful.");

        return Content(challenge, "text/plain");
    }

    // POST /api/instagram/webhook
    // Meta'dan gelen Instagram olaylarını alır.
    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        var appSecret = (await _config.Oku(ct)).IgImza;

        if (string.IsNullOrWhiteSpace(appSecret))
        {
            _logger.LogError(
                "Instagram AppSecret is not configured.");

            return StatusCode(500);
        }

        // 1. Ham request body'yi oku.
        // İmza doğrulaması için JSON'u değiştirmeden kullanıyoruz.
        byte[] payload;

        using (var buffer = new MemoryStream())
        {
            await Request.Body.CopyToAsync(buffer, ct);
            payload = buffer.ToArray();
        }

        // 2. Meta imzasını al.
        var signature = Request.Headers[
            "X-Hub-Signature-256"
        ].ToString();

        if (!signature.StartsWith(
                "sha256=",
                StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Instagram webhook signature is missing.");

            return Unauthorized();
        }

        var supplied = signature["sha256=".Length..];

        // 3. Hex signature'ı byte dizisine çevir.
        byte[] receivedSignature;

        if (supplied.Length != 64)
        {
            _logger.LogWarning(
                "Instagram webhook signature has invalid length.");

            return Unauthorized();
        }

        try
        {
            receivedSignature = Convert.FromHexString(supplied);
        }
        catch (FormatException)
        {
            _logger.LogWarning(
                "Instagram webhook signature has invalid format.");

            return Unauthorized();
        }

        // 4. HMAC-SHA256 imzasını hesapla.
        using var hmac = new HMACSHA256(
            Encoding.UTF8.GetBytes(appSecret)
        );

        var expectedSignature = hmac.ComputeHash(payload);

        // 5. Sabit zamanlı imza karşılaştırması.
        if (!CryptographicOperations.FixedTimeEquals(
                expectedSignature,
                receivedSignature))
        {
            _logger.LogWarning(
                "Instagram webhook signature verification failed.");

            return Unauthorized();
        }

        // 6. İmza doğrulandı.
        _logger.LogInformation(
            "Verified Instagram webhook received ({Length} bytes)",
            payload.Length);

        // 7. Webhook'u işle ve MySQL'e kaydet.
        try
        {
            await _processor.ProcessAsync(payload, ct);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(
                ex,
                "Invalid Instagram webhook JSON.");

            return BadRequest(new
            {
                error = "Invalid webhook payload."
            });
        }
        catch (OperationCanceledException) when (
            ct.IsCancellationRequested)
        {
            // İstek iptal edildiyse normal hata gibi işleme.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Instagram webhook processing failed.");

            // İşlem başarısız oldu.
            // Meta'nın yeniden denemesine izin veriyoruz.
            return StatusCode(500, new
            {
                error = "Webhook processing failed."
            });
        }

        // 8. Başarılı.
        return Ok();
    }
}
