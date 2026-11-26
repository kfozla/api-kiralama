using api_kiralama.Data;
using api_kiralama.Services;
using Microsoft.AspNetCore.Mvc;

namespace api_kiralama.Controllers;

[ApiController]
[Route("api/whatsapp/webhook")]
public sealed class WhatsAppController
    : WhatsAppWebhookController<AppDbContext>
{
    public WhatsAppController(
        IConfiguration configuration,
        WhatsAppWebhookProcessor<AppDbContext> processor,
        ILogger<WhatsAppWebhookController<AppDbContext>> logger)
        : base(configuration, processor, logger)
    {
    }
}