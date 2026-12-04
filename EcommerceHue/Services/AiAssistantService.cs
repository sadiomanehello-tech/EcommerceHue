using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EcommerceHue.Data;
using EcommerceHue.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EcommerceHue.Services;

/// <summary>
/// Dịch vụ Trí tuệ nhân tạo thông minh tích hợp Google Gemini API kết hợp dữ liệu thực tế từ SQLite.
/// Phục vụ đồng thời cho khung Chat trên Website và Telegram Bot.
/// </summary>
public class AiAssistantService
{
    private readonly IConfiguration _configuration;
    private readonly EcommerceContext _context;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AiAssistantService> _logger;

    // Bộ nhớ đệm lưu tên model Groq hợp lệ đang mở sẵn trên tài khoản
    private static string? _cachedWorkingModel;
    private static readonly object _modelCacheLock = new();

    private static readonly string[] PreferredModelKeywords =
    [
        "llama-3.3",
        "llama-3.1-8b-instant",
        "qwen",
        "gpt-oss",
        "gemma",
        "llama-3"
    ];

    public AiAssistantService(
        IConfiguration configuration,
        EcommerceContext context,
        IHttpClientFactory httpClientFactory,
        ILogger<AiAssistantService> logger)
    {
        _configuration = configuration;
        _context = context;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Xử lý tin nhắn của người dùng (hỗ trợ lịch sử hội thoại Multi-turn Chat) và trả về câu trả lời thông minh
    /// </summary>
    public async Task<string> GetSmartReplyAsync(string userMessage, List<ChatMessageItem>? history = null)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return "Dạ, em là Trợ Lý Ẩm Thực Cố Đô. Quý khách cần tra cứu đơn hàng hay tư vấn đặc sản Huế nào ạ? 🏮";
        }

        var trimmedMessage = userMessage.Trim();

        // =====================================================================
        // PHẦN A: TRA CỨU ĐƠN HÀNG TỰ ĐỘNG BẰNG REGEX (TRUY VẤN TRỰC TIẾP SQLITE)
        // Tiết kiệm lượt gọi API Gemini, phản hồi tức thì và chính xác tuyệt đối.
        // =====================================================================
        var orderMatch = Regex.Match(trimmedMessage, @"\b(HUE-[0-9-]+)\b", RegexOptions.IgnoreCase);
        if (orderMatch.Success)
        {
            var orderCode = orderMatch.Groups[1].Value.Trim();
            return await LookupOrderAsync(orderCode);
        }

        // =====================================================================
        // PHẦN B: TƯ VẤN THÔNG MINH QUA GROQ API (LLAMA 3.3 70B) DỰA TRÊN DỮ LIỆU THỰC TẾ
        // =====================================================================
        try
        {
            var apiKey = (_configuration["Groq:ApiKey"]
                       ?? _configuration["Groq__ApiKey"]
                       ?? Environment.GetEnvironmentVariable("Groq__ApiKey")
                       ?? Environment.GetEnvironmentVariable("Groq:ApiKey")
                       ?? "").Trim();

            // Dự phòng đọc từ Gemini__ApiKey nếu người dùng dán khóa gsk_... vào biến cũ
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                apiKey = (_configuration["Gemini:ApiKey"]
                       ?? _configuration["Gemini__ApiKey"]
                       ?? Environment.GetEnvironmentVariable("Gemini__ApiKey")
                       ?? Environment.GetEnvironmentVariable("Gemini:ApiKey")
                       ?? "").Trim();
            }

            // Nếu chưa cấu hình Groq API Key -> fallback về FAQ thông minh
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                _logger.LogWarning("[AiAssistant] Chưa cấu hình Groq API Key. Sử dụng bộ phản hồi FAQ nội bộ.");
                return await GenerateFallbackReplyAsync(trimmedMessage);
            }

            // 1. Tải TOÀN BỘ danh sách sản phẩm đang bán từ SQLite (kèm thông số chi tiết)
            var products = await _context.Products
                .Include(p => p.Category)
                .AsNoTracking()
                .Where(p => p.IsAvailable)
                .OrderBy(p => p.CategoryId)
                .ThenBy(p => p.Name)
                .ToListAsync();

            // 2. Tải TOÀN BỘ danh sách mã giảm giá đang hoạt động từ SQLite
            var nowUtc = DateTime.UtcNow;
            var coupons = await _context.Coupons
                .AsNoTracking()
                .Where(c => c.IsActive && c.EndDate >= nowUtc)
                .OrderByDescending(c => c.DiscountPercentage)
                .ToListAsync();

            // 3. Xây dựng ngữ cảnh dữ liệu thực tế (Context Data)
            var sbContext = new StringBuilder();
            sbContext.AppendLine("--- DANH SÁCH SẢN PHẨM & TỒN KHO THỰC TẾ CỦA CỬA HÀNG ---");
            foreach (var p in products)
            {
                var catName = p.Category?.Name ?? "Đặc sản Huế";
                var stockText = p.StockQuantity > 0 ? $"Còn {p.StockQuantity} sản phẩm" : "Tạm hết hàng";
                var expText = p.ExpiryDate.ToString("dd/MM/yyyy");
                sbContext.AppendLine($"• [{catName}] {p.Name}: Giá {p.Price:N0}đ | Tồn kho: {stockText} | HSD: {expText}");

                if (!string.IsNullOrWhiteSpace(p.Description))
                    sbContext.AppendLine($"  Mô tả: {p.Description}");

                if (!string.IsNullOrWhiteSpace(p.IngredientsOrMaterials))
                    sbContext.AppendLine($"  Nguyên liệu/Chất liệu: {p.IngredientsOrMaterials}");

                if (!string.IsNullOrWhiteSpace(p.PackagingSpecs))
                    sbContext.AppendLine($"  Quy cách đóng gói: {p.PackagingSpecs}");

                if (!string.IsNullOrWhiteSpace(p.UsageAndStorage))
                    sbContext.AppendLine($"  Cách dùng & Bảo quản: {p.UsageAndStorage}");
            }

            sbContext.AppendLine();
            sbContext.AppendLine("--- DANH SÁCH MÃ GIẢM GIÁ ĐANG ÁP DỤNG TRONG NGÀY ---");
            if (coupons.Any())
            {
                foreach (var c in coupons)
                {
                    var minVal = c.MinOrderValue > 0 ? $"đơn từ {c.MinOrderValue:N0}đ" : "mọi đơn hàng";
                    var maxDiscount = c.MaxDiscountAmount.HasValue ? $" (Tối đa {c.MaxDiscountAmount.Value:N0}đ)" : "";
                    sbContext.AppendLine($"• Mã '{c.Code}': Giảm {c.DiscountPercentage}%{maxDiscount} cho {minVal}. {c.Description}");
                }
            }
            else
            {
                sbContext.AppendLine("• Hiện tại chưa có mã giảm giá chung. Khách đăng ký email ở chân trang nhận ngay mã giảm 10%!");
            }

            // 4. Thiết lập System Instruction tối ưu cho Trợ Lý Ẩm Thực Cố Đô
            var systemInstruction =
                "Bạn là 'Trợ Lý Ẩm Thực Cố Đô' của cửa hàng đặc sản Huế EcommerceHue. Hãy cư xử như một chuyên viên tư vấn ẩm thực am hiểu, nhiệt tình và lịch thiệp với phong vị xứ Huế nhẹ nhàng, duyên dáng.\n\n" +
                "QUY TẮC CỐT LÕI:\n" +
                "1. Luôn sử dụng số liệu thật từ danh sách sản phẩm và mã giảm giá được cung cấp để trả lời. Tuyệt đối không bịa đặt hoặc đề xuất sản phẩm không có trong cửa hàng.\n" +
                "2. GỢI Ý BÁN KÈM (CROSS-SELLING) THÔNG MINH:\n" +
                "   - Khi khách hỏi mua Mè xửng hoặc Bánh kẹo, chủ động gợi ý dùng kèm Trà Cung Đình Nhất Dạ Đế Vương để thưởng thức trọn vị thanh tao.\n" +
                "   - Khi khách hỏi mua quà biếu, tặng người thân/đối tác, hãy gợi ý Combo Quà Biếu Huế hoặc kèm Dịch vụ Gói quà Cố Đô trang trọng (+15.000đ có thiệp viết tay).\n" +
                "3. GIẢI ĐÁP VĂN HÓA & MÓN ĂN: Giải thích tự nhiên, giàu cảm xúc về nguồn gốc, hương vị đặc trưng, cách thưởng thức và cách bảo quản chuẩn Huế.\n" +
                "4. CHÍNH SÁCH GIAO HÀNG & THANH TOÁN:\n" +
                "   - Nội thành Huế giao nhanh trong 24h bằng shipper riêng.\n" +
                "   - Toàn quốc giao từ 2-3 ngày, đóng thùng xốp hút chân không bảo quản tiêu chuẩn.\n" +
                "   - Hỗ trợ Chuyển khoản VietQR tự động (PayOS/BIDV) và Thu hộ tiền mặt khi nhận hàng (COD).\n" +
                "5. TRA CỨU ĐƠN HÀNG: Nếu khách muốn tra cứu nhưng chưa cung cấp mã, hãy nhắc khách nhập mã đơn dạng HUE-...\n" +
                "6. Trả lời súc tích, định dạng gạch đầu dòng rõ ràng, tránh dong dài quá 250 từ.\n" +
                "7. Hotline hỗ trợ CSKH: 0901 234 567.";

            // 5. Chuẩn bị danh sách tin nhắn theo chuẩn OpenAI Chat Completions (Groq API)
            var messagesList = new List<object>
            {
                new
                {
                    role = "system",
                    content = $"{systemInstruction}\n\n{sbContext}"
                }
            };

            // Nếu có lịch sử hội thoại trước đó, đưa vào mảng messages (lấy tối đa 8 lượt gần nhất)
            if (history != null && history.Any())
            {
                foreach (var item in history.TakeLast(8))
                {
                    if (string.IsNullOrWhiteSpace(item.Text)) continue;

                    var role = string.Equals(item.Role, "model", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                               ? "assistant" : "user";

                    messagesList.Add(new
                    {
                        role = role,
                        content = item.Text
                    });
                }
            }

            // Lượt tin nhắn hiện tại của khách
            messagesList.Add(new
            {
                role = "user",
                content = trimmedMessage
            });

            // 6. Lấy danh sách model Groq khả dụng (ưu tiên dùng _cachedWorkingModel nếu đã lưu)
            const string endpoint = "https://api.groq.com/openai/v1/chat/completions";
            var client = _httpClientFactory.CreateClient("GroqApiClient");
            client.Timeout = TimeSpan.FromSeconds(20);

            var candidateModels = new List<string>();
            string? cachedModel;
            lock (_modelCacheLock)
            {
                cachedModel = _cachedWorkingModel;
            }

            if (!string.IsNullOrWhiteSpace(cachedModel))
            {
                candidateModels.Add(cachedModel);
            }
            else
            {
                candidateModels.AddRange(await GetAvailableGroqModelsAsync(client, apiKey));
            }

            bool fetchedFreshModels = string.IsNullOrWhiteSpace(cachedModel);

            for (int i = 0; i < candidateModels.Count; i++)
            {
                var modelName = candidateModels[i];
                try
                {
                    var requestPayload = new
                    {
                        model = modelName,
                        messages = messagesList,
                        temperature = 0.7,
                        max_tokens = 1000
                    };

                    var jsonContent = JsonSerializer.Serialize(requestPayload);

                    using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
                    httpRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
                    httpRequest.Content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

                    var response = await client.SendAsync(httpRequest);

                    if (response.IsSuccessStatusCode)
                    {
                        var responseBody = await response.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(responseBody);
                        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                            choices.GetArrayLength() > 0 &&
                            choices[0].TryGetProperty("message", out var messageObj) &&
                            messageObj.TryGetProperty("content", out var contentProp))
                        {
                            var groqText = contentProp.GetString();
                            if (!string.IsNullOrWhiteSpace(groqText))
                            {
                                lock (_modelCacheLock)
                                {
                                    _cachedWorkingModel = modelName;
                                }
                                return groqText.Trim();
                            }
                        }
                    }
                    else
                    {
                        var errBody = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"[Groq Error] Model '{modelName}' | {response.StatusCode}: {errBody}");
                        _logger.LogWarning("[AiAssistant] Groq model {Model} trả về HTTP {Status}: {Error}",
                            modelName, response.StatusCode, errBody);

                        // Nếu gặp lỗi model_not_found (hoặc 404), xóa cache và bổ sung danh sách model từ /v1/models để thử tiếp
                        if (errBody.Contains("model_not_found", StringComparison.OrdinalIgnoreCase)
                            || response.StatusCode == HttpStatusCode.NotFound)
                        {
                            lock (_modelCacheLock)
                            {
                                if (string.Equals(_cachedWorkingModel, modelName, StringComparison.OrdinalIgnoreCase))
                                {
                                    _cachedWorkingModel = null;
                                }
                            }

                            if (!fetchedFreshModels)
                            {
                                fetchedFreshModels = true;
                                var freshModels = await GetAvailableGroqModelsAsync(client, apiKey);
                                foreach (var fm in freshModels)
                                {
                                    if (!candidateModels.Contains(fm, StringComparer.OrdinalIgnoreCase))
                                    {
                                        candidateModels.Add(fm);
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception modelEx)
                {
                    Console.WriteLine($"[Groq Error] Exception ({modelName}): {modelEx.Message}");
                    _logger.LogWarning(modelEx, "[AiAssistant] Ngoại lệ khi gọi Groq model {Model}: {Message}", modelName, modelEx.Message);
                }
            }

            return await GenerateFallbackReplyAsync(trimmedMessage);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Groq Error] Exception: {ex.Message}");
            _logger.LogError(ex, "[AiAssistant] Ngoại lệ tổng thể khi gọi Groq API: {Message}. Kích hoạt Fallback FAQ.", ex.Message);
            return await GenerateFallbackReplyAsync(trimmedMessage);
        }
    }

    /// <summary>
    /// Tự động gọi GET https://api.groq.com/openai/v1/models để lấy danh sách model chat đang mở trên tài khoản Groq,
    /// loại bỏ model âm thanh/kiểm duyệt và sắp xếp theo thứ tự ưu tiên hỗ trợ tiếng Việt tốt nhất.
    /// </summary>
    private async Task<List<string>> GetAvailableGroqModelsAsync(HttpClient client, string apiKey)
    {
        var fallbackModels = new List<string> { "llama-3.3-70b-versatile", "llama-3.1-8b-instant", "gemma2-9b-it" };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.groq.com/openai/v1/models");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);

            var res = await client.SendAsync(req);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadAsStringAsync();
                Console.WriteLine($"[Groq Error] GET /v1/models {res.StatusCode}: {err}");
                return fallbackModels;
            }

            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataArr) || dataArr.ValueKind != JsonValueKind.Array)
            {
                return fallbackModels;
            }

            var chatModels = new List<string>();
            foreach (var item in dataArr.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProp)) continue;
                var id = idProp.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(id)) continue;

                var lower = id.ToLowerInvariant();
                // Loại bỏ các model âm thanh (whisper, tts, playai, orpheus) hoặc kiểm duyệt (guard)
                if (lower.Contains("whisper") || lower.Contains("guard") || lower.Contains("tts") || lower.Contains("playai") || lower.Contains("orpheus"))
                {
                    continue;
                }

                chatModels.Add(id);
            }

            if (!chatModels.Any())
            {
                return fallbackModels;
            }

            // Sắp xếp ưu tiên theo PreferredModelKeywords
            var ordered = chatModels
                .OrderBy(id =>
                {
                    var lower = id.ToLowerInvariant();
                    for (int idx = 0; idx < PreferredModelKeywords.Length; idx++)
                    {
                        if (lower.Contains(PreferredModelKeywords[idx]))
                            return idx;
                    }
                    return PreferredModelKeywords.Length;
                })
                .ThenBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _logger.LogInformation("[AiAssistant] Đã nhận diện {Count} model chat khả dụng trên Groq. Ưu tiên: {First}",
                ordered.Count, ordered.First());

            return ordered;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Groq Error] Exception GET /v1/models: {ex.Message}");
            return fallbackModels;
        }
    }

    /// <summary>
    /// Tra cứu chi tiết đơn hàng trong SQLite theo mã OrderCode
    /// </summary>
    private async Task<string> LookupOrderAsync(string orderCode)
    {
        try
        {
            var cleanCode = orderCode.Trim();
            var order = await _context.Orders
                .Include(o => o.OrderDetails)
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.OrderCode == cleanCode || o.OrderCode.ToLower() == cleanCode.ToLower());

            if (order == null)
            {
                return $"Dạ, hệ thống không tìm thấy đơn hàng có mã <code>{WebUtility.HtmlEncode(cleanCode)}</code>. Quý khách vui lòng kiểm tra lại mã đơn trong Email xác nhận hoặc tin nhắn SMS nhé! 🏮";
            }

            var statusText = order.Status switch
            {
                OrderStatus.PendingPayment => "⏳ Chờ thanh toán chuyển khoản",
                OrderStatus.Paid           => "✅ Đã thanh toán (Đang chuẩn bị gói hàng)",
                OrderStatus.Confirmed      => "📦 Đã xác nhận đơn (Chờ đóng gói)",
                OrderStatus.Shipping       => "🚚 Đang giao hàng đến bạn",
                OrderStatus.Delivered      => "🎉 Đã giao hàng thành công",
                OrderStatus.Cancelled      => "❌ Đơn hàng đã bị hủy",
                _                          => order.Status.ToString()
            };

            bool isCod = (order.PaymentMethod != null && order.PaymentMethod.Contains("COD"))
                         || (order.Note != null && order.Note.Contains("COD"));

            var paymentMethodText = isCod ? "Thanh toán khi nhận hàng (COD)" : "Chuyển khoản VietQR tự động";
            var orderTimeVn = order.CreatedAt.AddHours(7);

            var sb = new StringBuilder();
            sb.AppendLine($"📦 <b>THÔNG TIN ĐƠN HÀNG #{WebUtility.HtmlEncode(order.OrderCode)}</b>");
            sb.AppendLine("━━━━━━━━━━━━━━━━━━━━━━━━━");
            sb.AppendLine($"📊 <b>Trạng thái:</b> <b>{statusText}</b>");
            sb.AppendLine($"💳 <b>Phương thức:</b> {paymentMethodText}");
            sb.AppendLine($"👤 <b>Người nhận:</b> {WebUtility.HtmlEncode(order.CustomerName)} (📞 {WebUtility.HtmlEncode(order.CustomerPhone)})");
            sb.AppendLine($"📍 <b>Địa chỉ:</b> {WebUtility.HtmlEncode(order.ShippingAddress)}");
            sb.AppendLine($"⏰ <b>Thời gian đặt:</b> {orderTimeVn:dd/MM/yyyy HH:mm} (Giờ VN)");
            sb.AppendLine();
            sb.AppendLine("🛍️ <b>Chi tiết sản phẩm:</b>");
            if (order.OrderDetails != null && order.OrderDetails.Any())
            {
                int index = 1;
                foreach (var d in order.OrderDetails)
                {
                    sb.AppendLine($"  {index++}. <b>{WebUtility.HtmlEncode(d.ProductName)}</b> × <b>{d.Quantity}</b> ({d.UnitPrice:N0}đ)");
                }
            }
            else
            {
                sb.AppendLine("  <i>(Xem chi tiết trên hệ thống)</i>");
            }

            sb.AppendLine();
            sb.AppendLine($"💰 <b>Tổng thanh toán:</b> <b>{order.TotalAmount:N0} VNĐ</b>");
            if (!string.IsNullOrWhiteSpace(order.Note))
            {
                sb.AppendLine($"📝 <b>Ghi chú:</b> <i>{WebUtility.HtmlEncode(order.Note)}</i>");
            }

            sb.AppendLine();
            sb.AppendLine("💡 <i>Cần hỗ trợ thay đổi địa chỉ hoặc hối giao gấp, Quý khách vui lòng gọi Hotline 0901 234 567 nhé!</i>");

            return sb.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AiAssistant] Lỗi khi tra cứu đơn hàng #{OrderCode}: {Message}", orderCode, ex.Message);
            return $"Dạ, đã xảy ra lỗi trong quá trình tra cứu đơn hàng #{orderCode}. Quý khách vui lòng thử lại sau ít phút hoặc liên hệ Hotline 0901 234 567 ạ!";
        }
    }

    /// <summary>
    /// Bộ phản hồi thông minh dự phòng (Fallback FAQ) khi không có mạng hoặc chưa cấu hình Gemini API
    /// </summary>
    private async Task<string> GenerateFallbackReplyAsync(string query)
    {
        var lower = query.ToLower();

        // 1. Hỏi về mã giảm giá
        if (lower.Contains("giảm giá") || lower.Contains("mã") || lower.Contains("voucher") || lower.Contains("coupon") || lower.Contains("khuyến mãi"))
        {
            try
            {
                var coupons = await _context.Coupons
                    .AsNoTracking()
                    .Where(c => c.IsActive && c.EndDate >= DateTime.UtcNow)
                    .OrderByDescending(c => c.DiscountPercentage)
                    .Take(3)
                    .ToListAsync();

                if (coupons.Any())
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("🎁 <b>CÁC MÃ GIẢM GIÁ ĐANG ÁP DỤNG HÔM NAY:</b>");
                    foreach (var c in coupons)
                    {
                        var minVal = c.MinOrderValue > 0 ? $"đơn từ {c.MinOrderValue:N0}đ" : "mọi đơn hàng";
                        var maxVal = c.MaxDiscountAmount.HasValue ? $" (Tối đa {c.MaxDiscountAmount.Value:N0}đ)" : "";
                        sb.AppendLine($"• Nhập <code>{c.Code}</code>: Giảm {c.DiscountPercentage}%{maxVal} cho {minVal}.");
                    }
                    sb.AppendLine("👉 Quý khách hãy nhập mã ở bước Thanh toán để được giảm giá ngay nhé!");
                    return sb.ToString();
                }
            }
            catch
            {
                // Bỏ qua lỗi DB fallback
            }

            return "🎁 Bạn chỉ cần nhập Email vào ô Đăng ký nhận bản tin ở chân trang, hệ thống sẽ tự động gửi mã <code>HUEDACSAN10</code> giảm 10% vào Gmail của bạn ngay lập tức ạ!";
        }

        // 2. Hỏi về vận chuyển / ship
        if (lower.Contains("vận chuyển") || lower.Contains("ship") || lower.Contains("giao hàng") || lower.Contains("bao lâu") || lower.Contains("thời gian"))
        {
            return "🚚 <b>Chính sách giao nhận đặc sản Huế:</b>\n" +
                   "• Nội thành TP Huế: Giao nhanh trong 24h bằng shipper riêng.\n" +
                   "• Các tỉnh thành khác: Giao từ 2-3 ngày qua bưu điện/GHN, đóng thùng xốp hút chân không bảo quản tiêu chuẩn.\n" +
                   "• Miễn phí giao hàng cho đơn từ 500.000đ!";
        }

        // 3. Hỏi về phương thức thanh toán
        if (lower.Contains("thanh toán") || lower.Contains("vietqr") || lower.Contains("cod") || lower.Contains("chuyển khoản") || lower.Contains("tiền mặt"))
        {
            return "💳 <b>Phương thức thanh toán tiện lợi:</b>\n" +
                   "1. <b>Chuyển khoản VietQR tự động (PayOS/BIDV):</b> Quét mã QR thanh toán tức thì, hệ thống tự động gạch nợ và xác nhận đơn.\n" +
                   "2. <b>Thanh toán khi nhận hàng (COD):</b> Khách hàng được kiểm tra đúng đặc sản Huế trước khi thanh toán tiền mặt cho shipper.";
        }

        // 4. Hỏi về quà biếu hoặc đặc sản nổi bật
        if (lower.Contains("quà biếu") || lower.Contains("tặng") || lower.Contains("gói quà"))
        {
            return "🎁 <b>Gợi ý quà biếu xứ Huế ý nghĩa:</b>\n" +
                   "• Quý khách có thể chọn <b>Combo Quà Biếu Cố Đô</b> kết hợp Mè xửng giòn Thuận An và Trà Cung Đình Nhất Dạ Đế Vương thanh tao.\n" +
                   "• Đặc biệt tại bước Đặt hàng, Quý khách có thể tích chọn <b>Dịch vụ Gói quà Cố Đô (+15.000đ)</b> với hộp thắt nơ sang trọng kèm thiệp viết tay theo yêu cầu nhé! 🎀";
        }

        // 5. Hỏi về đặc sản nổi bật / gợi ý món ngon
        if (lower.Contains("đặc sản") || lower.Contains("nổi bật") || lower.Contains("gợi ý") || lower.Contains("mua gì"))
        {
            try
            {
                var topProducts = await _context.Products
                    .AsNoTracking()
                    .Where(p => p.IsAvailable && p.StockQuantity > 0)
                    .OrderByDescending(p => p.Price)
                    .Take(4)
                    .ToListAsync();

                if (topProducts.Any())
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("🏮 <b>TOP ĐẶC SẢN HUẾ ĐƯỢC YÊU THÍCH NHẤT:</b>");
                    foreach (var p in topProducts)
                    {
                        sb.AppendLine($"• <b>{p.Name}</b>: {p.Price:N0}đ (Tồn kho: {p.StockQuantity})");
                    }
                    sb.AppendLine("💡 Mè xửng thưởng thức cùng một ấm Trà Cung Đình ấm nóng là chuẩn vị Cố Đô nhất đấy ạ!");
                    return sb.ToString();
                }
            }
            catch
            {
                // Bỏ qua lỗi
            }

            return "🏮 Đặc sản Huế nổi tiếng gồm có: Mè xửng giòn Thuận An, Tôm chua gia truyền, Trà Cung Đình Nhất Dạ Đế Vương, Bánh ép khô giòn rụm và Nem tré Cố Đô. Mời Quý khách dạo xem trên trang chủ để chọn món ưng ý nhé!";
        }

        // 6. Câu trả lời mặc định
        return "Dạ, cảm ơn Quý khách đã nhắn tin! Em là Trợ Lý Ẩm Thực Cố Đô. Quý khách có thể:\n" +
               "• Nhập mã đơn hàng dạng <code>HUE-...</code> để tra cứu lộ trình đơn.\n" +
               "• Hỏi về sản phẩm, giá bán, bảo quản hoặc các mã giảm giá hôm nay.\n" +
               "• Gọi ngay Hotline <b>0901 234 567</b> để được chuyên viên ẩm thực Huế tư vấn trực tiếp 24/7 ạ! 🏮";
    }
}
