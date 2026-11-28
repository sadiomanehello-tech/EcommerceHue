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
            // Làm sạch hoàn toàn thẻ HTML, giải mã HTML Entities và loại bỏ Markdown thừa thành văn bản thuần sạch đẹp trên Messenger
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
    /// Làm sạch hoàn toàn thẻ HTML (&lt;b&gt;, &lt;i&gt;, &lt;br&gt;), giải mã HTML Entities (&amp;#243;, &amp;#224;, &amp;amp;)
    /// và loại bỏ ký tự Markdown thừa (** và *) thành văn bản thuần sạch đẹp, hiển thị chuẩn xác trên Facebook Messenger.
    /// </summary>
    public static string CleanMarkdownForMessenger(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var cleaned = text;

        // 1. Chuyển đổi thẻ xuống dòng HTML (<br>, <br/>, <br />) thành ký tự xuống dòng thuần \n
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"(?i)<\s*br\s*/?>", "\n");

        // 2. Chuyển đổi thẻ kết thúc đoạn/khối (</p>, </div>) thành ký tự xuống dòng để nội dung không bị dính chữ
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"(?i)</\s*(p|div)\s*>", "\n");

        // 3. Loại bỏ toàn bộ thẻ HTML còn lại (<b>, </b>, <i>, </i>, <code>, </code>, <strong>, v.v.)
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"<[^>]+>", string.Empty);

        // 4. Giải mã toàn bộ HTML Entities (ví dụ: x&#243;m 11 -> xóm 11, Tr&#224; sen -> Trà sen, &amp; -> &, &quot; -> ", v.v.)
        cleaned = System.Net.WebUtility.HtmlDecode(cleaned);

        // 5. Loại bỏ cặp dấu ** in đậm trong Markdown (ví dụ: **Mè xửng** -> Mè xửng)
        cleaned = cleaned.Replace("**", "");

        // 6. Chuyển đổi ký tự gạch đầu dòng Markdown "* " ở đầu dòng thành ký tự bullet tròn đẹp mắt "• "
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"(?m)^\s*\*\s+", "• ");

        // 7. Loại bỏ ký tự * in nghiêng còn lại (ví dụ: *chú ý* -> chú ý)
        cleaned = cleaned.Replace("*", "");

        // 8. Thu gọn nhiều dòng trống liên tiếp xuống tối đa 2 dòng để giao diện gọn gàng
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\n{3,}", "\n\n");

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
