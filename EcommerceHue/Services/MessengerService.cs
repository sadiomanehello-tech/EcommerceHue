using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EcommerceHue.Services;

/// <summary>
/// Dịch vụ kết nối và gửi tin nhắn tự động qua Facebook Messenger (Meta Graph API).
/// </summary>
public class MessengerService
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MessengerService> _logger;

    public MessengerService(
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        ILogger<MessengerService> logger)
    {
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Đọc cấu hình Page Access Token từ biến môi trường hoặc appsettings.
    /// </summary>
    public string GetPageAccessToken()
    {
        return (_configuration["Messenger:PageAccessToken"]
             ?? _configuration["Messenger__PageAccessToken"]
             ?? Environment.GetEnvironmentVariable("Messenger__PageAccessToken")
             ?? Environment.GetEnvironmentVariable("Messenger:PageAccessToken")
             ?? "").Trim();
    }

    /// <summary>
    /// Đọc cấu hình Verify Token xác minh Webhook với Meta.
    /// </summary>
    public string GetVerifyToken()
    {
        return (_configuration["Messenger:VerifyToken"]
             ?? _configuration["Messenger__VerifyToken"]
             ?? Environment.GetEnvironmentVariable("Messenger__VerifyToken")
             ?? Environment.GetEnvironmentVariable("Messenger:VerifyToken")
             ?? "").Trim();
    }

    /// <summary>
    /// Đọc đường dẫn Fanpage hoặc liên kết m.me để khách hàng mở chat Messenger.
    /// </summary>
    public string GetPageUrl()
    {
        var url = (_configuration["Messenger:PageUrl"]
                ?? _configuration["Messenger__PageUrl"]
                ?? Environment.GetEnvironmentVariable("Messenger__PageUrl")
                ?? Environment.GetEnvironmentVariable("Messenger:PageUrl")
                ?? "").Trim();

        return string.IsNullOrWhiteSpace(url) ? "https://m.me" : url;
    }

    /// <summary>
    /// Gửi tin nhắn văn bản tới người dùng qua PSID (Page-Scoped ID) sử dụng Meta Graph API v21.0.
    /// Tự động làm sạch các ký tự Markdown thừa (** và *) và phân đoạn tin nhắn nếu vượt quá 2000 ký tự.
    /// </summary>
    public async Task<bool> SendTextMessageAsync(string recipientId, string messageText)
    {
        if (string.IsNullOrWhiteSpace(recipientId) || string.IsNullOrWhiteSpace(messageText))
        {
            return false;
        }

        var pageAccessToken = GetPageAccessToken();
        if (string.IsNullOrWhiteSpace(pageAccessToken))
        {
            _logger.LogWarning("[Messenger] Chưa cấu hình Messenger__PageAccessToken. Bỏ qua gửi tin nhắn.");
            return false;
        }

        try
        {
            // Làm sạch ký tự Markdown (loại bỏ ** và *) thành văn bản thuần sạch đẹp trên Messenger
            var cleanText = CleanMarkdownForMessenger(messageText);

            // Facebook giới hạn độ dài tin nhắn tối đa 2000 ký tự. Cắt nhỏ an toàn ở mức 1900 ký tự.
            var chunks = SplitMessage(cleanText, 1900);
            var httpClient = _httpClientFactory.CreateClient("MessengerApiClient");
            httpClient.Timeout = TimeSpan.FromSeconds(10);

            var endpoint = $"https://graph.facebook.com/v21.0/me/messages?access_token={Uri.EscapeDataString(pageAccessToken)}";

            bool allSuccess = true;
            foreach (var chunk in chunks)
            {
                var payload = new
                {
                    recipient = new { id = recipientId },
                    messaging_type = "RESPONSE",
                    message = new { text = chunk }
                };

                var jsonPayload = JsonSerializer.Serialize(payload);
                var stringContent = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                var response = await httpClient.PostAsync(endpoint, stringContent);
                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("[Messenger] Gửi tin nhắn thành công tới PSID: {RecipientId}", recipientId);
                }
                else
                {
                    allSuccess = false;
                    var errBody = await response.Content.ReadAsStringAsync();
                    _logger.LogWarning("[Messenger] Gửi tin nhắn tới PSID {RecipientId} thất bại (HTTP {Status}): {Body}",
                        recipientId, response.StatusCode, errBody);
                }
            }

            return allSuccess;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Messenger] Ngoại lệ khi gửi tin nhắn tới PSID {RecipientId}: {Message}", recipientId, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Loại bỏ các ký tự định dạng Markdown thừa như ** và * thành văn bản thuần
    /// để hiển thị đẹp mắt, không dính dấu sao thô trong khung chat Facebook Messenger.
    /// </summary>
    public static string CleanMarkdownForMessenger(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // 1. Loại bỏ cặp ** đậm (ví dụ: **Mè xửng** -> Mè xửng)
        var cleaned = text.Replace("**", "");

        // 2. Chuyển đổi bullet markdown "* " ở đầu dòng thành ký tự tròn đẹp mắt "• "
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"(?m)^\s*\*\s+", "• ");

        // 3. Loại bỏ ký tự * nghiêng còn lại (ví dụ: *chú ý* -> chú ý)
        cleaned = cleaned.Replace("*", "");

        return cleaned.Trim();
    }

    /// <summary>
    /// Hàm chia nhỏ tin nhắn văn bản thành từng phần nhỏ hơn maxLength để tránh lỗi giới hạn của Meta Graph API.
    /// </summary>
    private static List<string> SplitMessage(string text, int maxLength)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        int index = 0;
        while (index < text.Length)
        {
            int length = Math.Min(maxLength, text.Length - index);
            result.Add(text.Substring(index, length));
            index += length;
        }

        return result;
    }
}
