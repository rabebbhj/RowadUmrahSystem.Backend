using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using RowadUmrahSystem.Web.Services;
using RowadUmrahSystem.Web.ViewModels.Api;

namespace RowadUmrahSystem.Web.Controllers.Api;

/// <summary>
/// Validates the antiforgery token in production but skips it in Development,
/// where the mobile app connects directly (no shared cookie jar with the proxy).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ValidateCsrfUnlessDevAttribute : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var env = context.HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>();
        if (env.IsDevelopment()) return;
        if (!context.HttpContext.Request.Headers.ContainsKey("Origin")) return;
        var antiforgery = context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
        try { await antiforgery.ValidateRequestAsync(context.HttpContext); }
        catch (AntiforgeryValidationException)
        {
            // The code lets the app tell an expired token from a validation error.
            context.Result = new BadRequestObjectResult(new { code = "CSRF_EXPIRED" });
        }
    }
}

[ApiController, Authorize(Policy = "AssistantAccess"), Route("api/assistant"), EnableRateLimiting("assistant")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AssistantController(IVoiceAssistantService service, IAntiforgery antiforgery, IWebHostEnvironment environment) : ControllerBase
{
    [HttpGet("session"), AllowAnonymous]
    public IActionResult Session() => Ok(new {
        configured = service.IsConfigured,
        demo = !service.IsConfigured && environment.IsDevelopment(),
        csrfToken = antiforgery.GetAndStoreTokens(HttpContext).RequestToken
    });

    [HttpPost("chat"), AllowAnonymous, ValidateCsrfUnlessDev, RequestSizeLimit(65536)]
    public Task<IActionResult> Chat(AssistantChatRequest input, CancellationToken ct) => Guard(async () =>
    {
        if (string.IsNullOrWhiteSpace(input.Message) || (input.History ?? []).Any(turn => turn == null || string.IsNullOrWhiteSpace(turn.Content)))
            return BadRequest(new { message = "اكتب سؤالاً واضحاً." });
        if (!service.IsConfigured && environment.IsDevelopment())
            return Ok(new { reply = "هذا رد تجريبي: أنا رواد، معاك خطوة بخطوة. يمكنك الاستماع إلى الترحيب والدعاء العام. المحادثة الذكية تحتاج تفعيل الخدمة.", demo = true, actions = Array.Empty<string>() });
        var answer = await service.ChatAsync(input, ct);
        return Ok(new { reply = answer.Reply, demo = false, actions = answer.Actions });
    }, ct);

    [HttpPost("transcribe"), AllowAnonymous, ValidateCsrfUnlessDev, RequestSizeLimit(6 * 1024 * 1024), RequestFormLimits(MultipartBodyLengthLimit = 6 * 1024 * 1024)]
    public Task<IActionResult> Transcribe(IFormFile file, CancellationToken ct) => Guard(async () =>
    {
        Console.WriteLine($"[Ruwad] transcribe: name={file.FileName} type={file.ContentType} size={file.Length}");
        var formats = new[] { "audio/webm", "audio/mp4", "audio/m4a", "audio/x-m4a", "audio/ogg", "audio/wav", "audio/mpeg" };
        if (file.Length is <= 0 or > 5 * 1024 * 1024 || !formats.Contains(file.ContentType.Split(';')[0]))
            return BadRequest(new { message = "اختر تسجيلاً صوتياً مدعوماً لا يتجاوز 5 ميغابايت." });
        return Ok(new { text = await service.TranscribeAsync(file, ct) });
    }, ct);

    /// <summary>Opens a live voice conversation: returns a one-minute token, never the OpenAI key.</summary>
    /// <remarks>Each call is billed. Before production, remove AllowAnonymous if the app signs users in.</remarks>
    [HttpPost("realtime"), AllowAnonymous, ValidateCsrfUnlessDev, RequestSizeLimit(32768)]
    public Task<IActionResult> Realtime(AssistantRealtimeRequest input, CancellationToken ct) => Guard(async () =>
    {
        var caller = User.Identity?.Name ?? HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return Ok(new { token = await service.CreateRealtimeTokenAsync(input.Context, caller, ct) });
    }, ct);

    [HttpPost("speech"), AllowAnonymous, ValidateCsrfUnlessDev, RequestSizeLimit(32768)]
    public Task<IActionResult> Speech(AssistantSpeechRequest input, CancellationToken ct) => Guard(async () =>
        string.IsNullOrWhiteSpace(input.Text) ? BadRequest(new { message = "النص فارغ." }) : File(await service.SpeechAsync(input.Text, ct), "audio/mpeg"), ct);

    private async Task<IActionResult> Guard(Func<Task<IActionResult>> action, CancellationToken ct)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(504, new { message = "انتهت مهلة المساعد. حاول مرة أخرى." }); }
        catch (Exception ex) when (ex is VoiceProviderException or HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Console.WriteLine($"[Ruwad] Assistant error ({ex.GetType().Name}): {ex.Message}");
            var userMessage = ex switch
            {
                VoiceProviderException => "المساعد الصوتي غير مفعّل. تحقق من إعدادات الخدمة.",
                HttpRequestException => "تعذر الاتصال بخدمة الذكاء الاصطناعي. حاول لاحقاً.",
                _ => "المساعد الصوتي غير متاح الآن. حاول لاحقاً."
            };
            return StatusCode(503, new { message = userMessage });
        }
    }
}
