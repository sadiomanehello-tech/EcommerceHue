using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using EcommerceHue.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace EcommerceHue.Controllers;

/// <summary>
/// Webhook tiếp nhận sự kiện và tin nhắn từ Facebook Messenger (Meta Graph API).
/// </summary>
[ApiController]
[Route("api/messenger")]
public class MessengerController : ControllerBase
{
    private readonly MessengerService _messengerService;
    private readonly AiAssistantService _aiAssistantService;
    private readonly ILogger<MessengerController> _logger;

    public MessengerController(
        MessengerService messengerService,
        AiAssistantService aiAssistantService,
        ILogger<MessengerController> logger)
    {
        _messengerService = messengerService;
        _aiAssistantService = aiAssistantService;
        _logger = logger;
    }

    /// <summary>
    /// Endpoint xác minh Webhook với Meta (GET /api/messenger/webhook)
    /// Meta gửi hub.mode, hub.verify_token và hub.challenge.
    /// Nếu hub.verify_token trùng khớp, trả về hub.challenge với mã HTTP 200 (text/plain).
    /// </summary>
    [HttpGet("webhook")]
    public IActionResult VerifyWebhook(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? token,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var configuredVerifyToken = _messengerService.GetVerifyToken();

        _logger.LogInformation("[MessengerWebhook] Xác thực Webhook: mode={Mode}, token={Token}", mode, token);

        if (!string.IsNullOrEmpty(mode) && !string.IsNullOrEmpty(token))
        {
            if (mode == "subscribe" && token == configuredVerifyToken)
            {
                _logger.LogInformation("[MessengerWebhook] Xác thực Webhook thành công!");
                return Content(challenge ?? string.Empty, "text/plain", Encoding.UTF8);
            }

            _logger.LogWarning("[MessengerWebhook] Verify token không khớp hoặc mode sai. Token nhận: {Token}", token);
            return Forbid();
        }

        return BadRequest("Thiếu tham số xác thực hub.mode hoặc hub.verify_token.");
    }

    /// <summary>
    /// Endpoint tiếp nhận sự kiện tin nhắn từ người dùng Fanpage Facebook (POST /api/messenger/webhook)
    /// </summary>
    [HttpPost("webhook")]
    public async Task<IActionResult> HandleWebhook([FromBody] JsonElement payload)
    {
        try
        {
            // Kiểm tra object type từ Meta payload (phải là "page")
            if (payload.TryGetProperty("object", out var objectProp) && objectProp.GetString() == "page")
            {
                if (payload.TryGetProperty("entry", out var entryProp) && entryProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in entryProp.EnumerateArray())
                    {
                        if (entry.TryGetProperty("messaging", out var messagingProp) && messagingProp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var messaging in messagingProp.EnumerateArray())
                            {
                                await ProcessMessagingEventAsync(messaging);
                            }
                        }
                    }
                }

                // Luôn trả về 200 OK để Meta xác nhận đã tiếp nhận sự kiện
                return Ok("EVENT_RECEIVED");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[MessengerWebhook] Lỗi xử lý sự kiện tin nhắn: {Message}", ex.Message);
        }

        return Ok("EVENT_RECEIVED");
    }

    /// <summary>
    /// Bóc tách thông tin người gửi, tin nhắn và gọi AiAssistantService để trả lời tự động.
    /// </summary>
    private async Task ProcessMessagingEventAsync(JsonElement messaging)
    {
        // 1. Lấy thông tin ID người gửi (PSID)
        if (!messaging.TryGetProperty("sender", out var senderProp) ||
            !senderProp.TryGetProperty("id", out var senderIdProp))
        {
            return;
        }

        var senderId = senderIdProp.GetString();
        if (string.IsNullOrWhiteSpace(senderId))
        {
            return;
        }

        // 2. Kiểm tra thuộc tính message
        if (!messaging.TryGetProperty("message", out var messageProp))
        {
            return;
        }

        // 3. Bỏ qua tin nhắn echo từ chính Fanpage để tránh tạo vòng lặp vô tận
        if (messageProp.TryGetProperty("is_echo", out var isEchoProp) && isEchoProp.GetBoolean())
        {
            _logger.LogInformation("[MessengerWebhook] Bỏ qua tin nhắn is_echo từ Fanpage.");
            return;
        }

        // 4. Trích xuất nội dung văn bản
        var userText = string.Empty;
        if (messageProp.TryGetProperty("text", out var textProp))
        {
            userText = textProp.GetString()?.Trim() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(userText))
        {
            return;
        }

        _logger.LogInformation("[MessengerWebhook] Nhận tin nhắn từ PSID {SenderId}: '{Text}'", senderId, userText);

        // 5. Tái sử dụng trực tiếp dịch vụ AiAssistantService (Gemini API + SQLite Products/Coupons/Orders)
        var reply = await _aiAssistantService.GetSmartReplyAsync(userText);

        // 6. Gửi câu trả lời phản hồi lại cho khách hàng qua Messenger
        await _messengerService.SendTextMessageAsync(senderId, reply);
    }
}
