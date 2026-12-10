using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using EcommerceHue.Data;
using EcommerceHue.Models;
using EcommerceHue.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EcommerceHue.Controllers
{
    /// <summary>
    /// Phân hệ quản trị tổng thể hệ thống EcommerceHue:
    /// - Quản lý Voucher / Mã giảm giá thông minh & Gửi Email Marketing qua Brevo
    /// - Quản lý Đơn hàng & Đóng gói vận chuyển GHN
    /// - Quản lý Tồn kho & Hạn sử dụng đặc sản Huế
    /// </summary>
    public class AdminController(
        EcommerceContext context,
        DatabaseBackupService backupService,
        IEmailService emailService,
        ILogger<AdminController> logger,
        IOrderExpirationService orderExpirationService,
        TelegramService telegramService,
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory) : Controller
    {
        private readonly EcommerceContext _context = context;
        private readonly DatabaseBackupService _backupService = backupService;
        private readonly IEmailService _emailService = emailService;
        private readonly ILogger<AdminController> _logger = logger;
        private readonly IOrderExpirationService _orderExpirationService = orderExpirationService;
        private readonly TelegramService _telegramService = telegramService;
        private readonly IConfiguration _configuration = configuration;
        private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;

        // Cờ lưu vết thời điểm gửi cảnh báo sản phẩm cận date gần nhất (chỉ gửi tối đa 1 lần mỗi 6 tiếng)
        private static DateTime? _lastExpiryAlertTime;

        /// <summary>
        /// Kiểm tra tức thì tồn kho thấp (<= 10) và cận hạn sử dụng (<= 15 ngày) để gửi cảnh báo Telegram Admin ngay lập tức.
        /// </summary>
        private async Task CheckAndSendProductAlertsAsync(Product product, bool checkLowStock, bool checkExpiry)
        {
            try
            {
                var nowVn = DateTime.UtcNow.AddHours(7);
                if (checkLowStock && product.IsAvailable && product.StockQuantity <= 10)
                {
                    await _telegramService.SendLowStockAlertAsync(product);
                }

                if (checkExpiry && product.IsAvailable && product.StockQuantity > 0 && product.ExpiryDate <= DateOnly.FromDateTime(nowVn.AddDays(15)))
                {
                    _lastExpiryAlertTime = nowVn;
                    await _telegramService.SendExpiryAlertAsync(new List<Product> { product });
                }
            }
            catch (Exception alertEx)
            {
                _logger.LogWarning(alertEx, "[Admin-ProductAlert] Bỏ qua lỗi gửi cảnh báo Telegram cho sản phẩm #{Id}: {Message}", product.Id, alertEx.Message);
            }
        }

        /// <summary>
        /// Kiểm tra phân quyền Admin: Cho phép nếu có Role Admin hoặc cờ Session IsAdmin
        /// </summary>
        private bool IsAdminAuthorized()
        {
            if (User.IsInRole("Admin")) return true;
            if (HttpContext.Session.GetString("IsAdmin") == "true") return true;
            if (HttpContext.Session.GetString("Role") == "Admin") return true;

            var email = User.FindFirstValue(ClaimTypes.Email)?.ToLowerInvariant() ?? string.Empty;
            var name = User.Identity?.Name?.ToLowerInvariant() ?? string.Empty;
            return email.Contains("admin") || name.Contains("admin") || email == "sadiomanehello@gmail.com";
        }

        private IActionResult DenyOrLogin()
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return RedirectToAction("Login", "Account", new { returnUrl = Request.Path });
            }
            return RedirectToAction("AccessDenied", "Account");
        }

        // =====================================================================
        // TRANG CHỦ ADMIN / REDIRECT
        // =====================================================================
        [HttpGet("/Admin")]
        [HttpGet("/Admin/Index")]
        public IActionResult Index()
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();
            return RedirectToAction(nameof(Orders));
        }

        // =====================================================================
        // 1. QUẢN LÝ MÃ GIẢM GIÁ (VOUCHER / COUPON MANAGEMENT)
        // =====================================================================

        /// <summary>
        /// Danh sách mã giảm giá, thống kê lượt dùng và gửi email chiến dịch
        /// </summary>
        [HttpGet("/Admin/Coupons")]
        [HttpGet("/Admin/Vouchers")]
        public async Task<IActionResult> Coupons()
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var coupons = await _context.Coupons
                    .AsNoTracking()
                    .OrderByDescending(c => c.CreatedAt)
                    .ToListAsync();

                return View("~/Views/Admin/Coupons/Index.cshtml", coupons);
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ERROR] Lỗi tải danh sách Coupons: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi nạp dữ liệu Voucher: " + ex.Message;
                return View("~/Views/Admin/Coupons/Index.cshtml", new List<Coupon>());
            }
        }

        /// <summary>
        /// Thêm mới mã giảm giá thông minh
        /// </summary>
        [HttpPost("/Admin/CreateCoupon")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateCoupon(Coupon model)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var cleanCode = (model.Code ?? string.Empty).Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(cleanCode))
                {
                    TempData["AdminError"] = "Mã giảm giá không được để trống.";
                    return RedirectToAction(nameof(Coupons));
                }

                var exists = await _context.Coupons.AnyAsync(c => c.Code == cleanCode);
                if (exists)
                {
                    TempData["AdminError"] = $"Mã '{cleanCode}' đã tồn tại trong hệ thống. Vui lòng chọn mã khác!";
                    return RedirectToAction(nameof(Coupons));
                }

                model.Code = cleanCode;
                model.CreatedAt = DateTime.UtcNow;
                if (model.EndDate <= model.StartDate)
                {
                    model.EndDate = model.StartDate.AddMonths(1);
                }

                await _context.Coupons.AddAsync(model);
                await _context.SaveChangesAsync();

                // Sao lưu tức thì lên Supabase Storage
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Coupon] Đã tạo mã giảm giá mới: {Code} ({Discount}%)", model.Code, model.DiscountPercentage);
                TempData["AdminSuccess"] = $"🎉 Đã tạo thành công mã giảm giá '{model.Code}' giảm {model.DiscountPercentage}%!";
                return RedirectToAction(nameof(Coupons));
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ERROR] Lỗi tạo mã giảm giá: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi tạo mã giảm giá: " + ex.Message;
                return RedirectToAction(nameof(Coupons));
            }
        }

        /// <summary>
        /// Cập nhật thông tin mã giảm giá
        /// </summary>
        [HttpPost("/Admin/EditCoupon")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditCoupon(Coupon model)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var coupon = await _context.Coupons.FindAsync(model.Id);
                if (coupon == null)
                {
                    TempData["AdminError"] = "Không tìm thấy mã giảm giá cần chỉnh sửa.";
                    return RedirectToAction(nameof(Coupons));
                }

                var cleanCode = (model.Code ?? string.Empty).Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(cleanCode))
                {
                    TempData["AdminError"] = "Mã giảm giá không được để trống.";
                    return RedirectToAction(nameof(Coupons));
                }

                // Kiểm tra trùng lặp nếu đổi tên mã
                if (coupon.Code != cleanCode)
                {
                    var exists = await _context.Coupons.AnyAsync(c => c.Code == cleanCode && c.Id != model.Id);
                    if (exists)
                    {
                        TempData["AdminError"] = $"Mã '{cleanCode}' đã tồn tại ở bản ghi khác!";
                        return RedirectToAction(nameof(Coupons));
                    }
                    coupon.Code = cleanCode;
                }

                coupon.Description = model.Description?.Trim();
                coupon.DiscountPercentage = model.DiscountPercentage;
                coupon.MinOrderValue = Math.Max(0, model.MinOrderValue);
                coupon.MaxDiscountAmount = model.MaxDiscountAmount > 0 ? model.MaxDiscountAmount : null;
                coupon.StartDate = model.StartDate;
                coupon.EndDate = model.EndDate;
                coupon.UsageLimit = Math.Max(1, model.UsageLimit);
                coupon.EventTag = string.IsNullOrWhiteSpace(model.EventTag) ? "Normal" : model.EventTag.Trim();
                coupon.IsActive = model.IsActive;

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Coupon] Đã cập nhật mã giảm giá #{Id} - {Code}", coupon.Id, coupon.Code);
                TempData["AdminSuccess"] = $"✅ Đã cập nhật thành công thông tin mã '{coupon.Code}'!";
                return RedirectToAction(nameof(Coupons));
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ERROR] Lỗi cập nhật mã giảm giá: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi cập nhật mã giảm giá: " + ex.Message;
                return RedirectToAction(nameof(Coupons));
            }
        }

        /// <summary>
        /// Bật/Tắt trạng thái hoạt động của mã giảm giá (AJAX)
        /// </summary>
        [HttpPost("/Admin/ToggleCoupon/{id:int}")]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> ToggleCoupon(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403, new { success = false, message = "Bạn không có quyền quản trị!" });

            try
            {
                var coupon = await _context.Coupons.FindAsync(id);
                if (coupon == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy mã giảm giá." });
                }

                coupon.IsActive = !coupon.IsActive;
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                return Json(new
                {
                    success = true,
                    isActive = coupon.IsActive,
                    message = coupon.IsActive ? $"Đã kích hoạt mã '{coupon.Code}'." : $"Đã tạm khóa mã '{coupon.Code}'."
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ERROR] Lỗi toggle mã giảm giá #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi cập nhật trạng thái mã: " + ex.Message });
            }
        }

        /// <summary>
        /// Xóa mã giảm giá (AJAX)
        /// </summary>
        [HttpPost("/Admin/DeleteCoupon/{id:int}")]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> DeleteCoupon(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403, new { success = false, message = "Bạn không có quyền quản trị!" });

            try
            {
                var coupon = await _context.Coupons.FindAsync(id);
                if (coupon == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy mã giảm giá." });
                }

                var code = coupon.Code;
                _context.Coupons.Remove(coupon);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Coupon] Đã xóa mã giảm giá {Code}", code);
                return Json(new { success = true, message = $"Đã xóa vĩnh viễn mã giảm giá '{code}' thành công!" });
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ERROR] Lỗi xóa mã giảm giá #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi xóa mã giảm giá: " + ex.Message });
            }
        }

        /// <summary>
        /// Gửi Email chiến dịch khuyến mãi (Voucher Marketing) tới toàn bộ khách hàng qua Brevo API
        /// Có thêm độ trễ 200ms giữa mỗi email để tránh vượt rate limit của gói Brevo Free.
        /// </summary>
        [HttpPost("/Admin/SendPromotionEmail")]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> SendPromotionEmail(int couponId)
        {
            if (!IsAdminAuthorized()) return StatusCode(403, new { success = false, message = "Bạn không có quyền quản trị!" });

            try
            {
                var coupon = await _context.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Id == couponId);
                if (coupon == null || !coupon.IsActive)
                {
                    return Json(new { success = false, message = "Mã giảm giá không tồn tại hoặc đang bị tạm khóa!" });
                }

                // Lấy danh sách email khách hàng duy nhất trong hệ thống
                var customers = await _context.Customers
                    .AsNoTracking()
                    .Where(c => !string.IsNullOrEmpty(c.Email))
                    .ToListAsync();

                if (customers.Count == 0)
                {
                    return Json(new { success = false, message = "Chưa có khách hàng nào trong cơ sở dữ liệu để gửi email." });
                }

                int sentCount = 0;
                int failedCount = 0;

                _logger.LogInformation("[Admin-EmailMarketing] Bắt đầu chiến dịch gửi mã {Code} tới {Count} khách hàng...", coupon.Code, customers.Count);

                foreach (var customer in customers)
                {
                    try
                    {
                        bool result = await _emailService.SendPromotionEmailAsync(customer.Email, customer.FullName, coupon);
                        if (result)
                        {
                            sentCount++;
                        }
                        else
                        {
                            failedCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        failedCount++;
                        _logger.LogError(ex, "[Admin-EmailMarketing] Lỗi gửi email tới {Email}", customer.Email);
                    }

                    // Độ trễ 200ms giữa mỗi lượt gửi để tôn trọng giới hạn tốc độ của Brevo REST API
                    await Task.Delay(200);
                }

                _logger.LogInformation("[Admin-EmailMarketing] Hoàn tất chiến dịch mã {Code}: {Sent}/{Total} thành công.", coupon.Code, sentCount, customers.Count);

                return Json(new
                {
                    success = true,
                    sentCount = sentCount,
                    failedCount = failedCount,
                    totalCount = customers.Count,
                    message = $"Đã bắn thành công {sentCount}/{customers.Count} email chiến dịch mã '{coupon.Code}' qua Brevo!"
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ERROR] Lỗi chiến dịch email mã #{Id}: {Message}", couponId, ex.Message);
                return Json(new { success = false, message = "Lỗi khi xử lý chiến dịch email: " + ex.Message });
            }
        }

        // =====================================================================
        // 2. QUẢN LÝ ĐƠN HÀNG (ORDERS MANAGEMENT)
        // =====================================================================

        [HttpGet("/Admin/Orders")]
        [HttpGet("/Admin/Orders/Index")]
        public async Task<IActionResult> Orders(string? search, int? status, DateTime? filterDate, int? filterStatus)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                // 1. Tải toàn bộ danh sách đơn hàng về bộ nhớ RAM trước để tránh lỗi NotSupportedException
                // do SQLite không hỗ trợ hàm tính toán tổng hợp, ép kiểu decimal hoặc hàm ngày tháng phức tạp trong LINQ to SQL
                var allOrders = await _context.Orders
                    .Include(o => o.OrderDetails)
                        .ThenInclude(od => od.Product)
                    .AsNoTracking()
                    .ToListAsync();

                // 2. Lọc và sắp xếp an toàn trên bộ nhớ RAM (C#)
                var query = allOrders.AsEnumerable();

                var effectiveStatus = status ?? filterStatus;
                if (effectiveStatus.HasValue && effectiveStatus.Value >= 0)
                {
                    query = query.Where(o => (int)o.Status == effectiveStatus.Value);
                }

                if (filterDate.HasValue)
                {
                    var targetDate = filterDate.Value.Date;
                    query = query.Where(o => o.CreatedAt.ToLocalTime().Date == targetDate || o.CreatedAt.Date == targetDate);
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var s = search.Trim().ToLowerInvariant();
                    query = query.Where(o => (o.OrderCode ?? "").ToLowerInvariant().Contains(s)
                                          || (o.CustomerName ?? "").ToLowerInvariant().Contains(s)
                                          || (o.CustomerPhone ?? "").Contains(s)
                                          || (o.CustomerEmail ?? "").ToLowerInvariant().Contains(s));
                }

                // Mặc định luôn sắp xếp đơn hàng mới nhất lên đầu trên RAM
                var orders = query.OrderByDescending(o => o.CreatedAt).ToList();

                ViewData["FilterDate"] = filterDate?.ToString("yyyy-MM-dd");
                ViewData["FilterStatus"] = effectiveStatus;

                return View("~/Views/Admin/Orders/Index.cshtml", orders);
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN ORDERS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN ORDERS ERROR] Lỗi tải danh sách đơn hàng: {Message}", ex.Message);
                return View("~/Views/Admin/Orders/Index.cshtml", new List<Order>());
            }
        }

        [HttpGet("/Admin/Orders/GetOrderDetails")]
        public async Task<IActionResult> GetOrderDetails(int orderId)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            var order = await _context.Orders
                .Include(o => o.OrderDetails)
                    .ThenInclude(od => od.Product)
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.Id == orderId);

            if (order == null)
            {
                return Json(new { success = false, message = "Không tìm thấy đơn hàng." });
            }

            var items = order.OrderDetails.Select(d =>
            {
                var prod = d.Product;
                var stock = prod?.StockQuantity ?? 0;
                var expDateStr = prod != null ? prod.ExpiryDate.ToString("dd/MM/yyyy") : "Còn hạn";
                var img = !string.IsNullOrWhiteSpace(prod?.ImageUrl) ? prod.ImageUrl : "/images/placeholder.jpg";
                var lineTotal = d.Quantity * d.UnitPrice;

                return new
                {
                    productId = d.ProductId,
                    productName = !string.IsNullOrWhiteSpace(d.ProductName) ? d.ProductName : (prod?.Name ?? "Đặc sản Huế"),
                    imageUrl = img,
                    quantity = d.Quantity,
                    unitPrice = d.UnitPrice,
                    price = d.UnitPrice,
                    stockQuantity = stock,
                    expiryDate = expDateStr,
                    totalPrice = lineTotal,
                    lineTotal = lineTotal,
                    subTotal = lineTotal
                };
            }).ToList();

            return Json(new
            {
                success = true,
                orderCode = order.OrderCode,
                customerName = order.CustomerName,
                customerPhone = order.CustomerPhone,
                shippingAddress = order.ShippingAddress,
                totalAmount = order.TotalAmount,
                note = order.Note,
                status = (int)order.Status,
                statusName = order.Status.ToString(),
                createdAt = order.CreatedAt.ToString("dd/MM/yyyy HH:mm"),
                items = items
            });
        }

        [HttpPost("/Admin/Orders/UpdateShipmentStatus")]
        [HttpPost("/Admin/Orders/UpdateOrderStatus")]
        public async Task<IActionResult> UpdateShipmentStatus(int orderId, int? nextStatus, string? status)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            var order = await _context.Orders
                .Include(o => o.OrderDetails)
                    .ThenInclude(od => od.Product)
                .FirstOrDefaultAsync(o => o.Id == orderId);

            if (order == null)
            {
                return Json(new { success = false, message = "Không tìm thấy đơn hàng." });
            }

            OrderStatus targetStatus;
            if (nextStatus.HasValue)
            {
                targetStatus = (OrderStatus)nextStatus.Value;
            }
            else if (!string.IsNullOrWhiteSpace(status))
            {
                if (int.TryParse(status, out var sInt))
                {
                    targetStatus = (OrderStatus)sInt;
                }
                else if (Enum.TryParse<OrderStatus>(status, true, out var sEnum))
                {
                    targetStatus = sEnum;
                }
                else if (status.Contains("Hủy", StringComparison.OrdinalIgnoreCase) || status.Contains("Cancel", StringComparison.OrdinalIgnoreCase))
                {
                    targetStatus = OrderStatus.Cancelled;
                }
                else
                {
                    targetStatus = order.Status;
                }
            }
            else
            {
                return Json(new { success = false, message = "Vui lòng chọn trạng thái đơn hàng hợp lệ." });
            }

            var previousStatus = order.Status;
            bool isCancelling = (targetStatus == OrderStatus.Cancelled
                                 || targetStatus.ToString().Contains("Cancel", StringComparison.OrdinalIgnoreCase)
                                 || targetStatus.ToString().Contains("Hủy", StringComparison.OrdinalIgnoreCase));

            // TỰ ĐỘNG HOÀN TRẢ TỒN KHO KHI ADMIN HỦY ĐƠN HÀNG:
            // Kiểm tra: Nếu trạng thái mới chuyển sang trạng thái hủy VÀ trạng thái cũ trước đó CHƯA phải là hủy
            // (để tránh cộng dồn tồn kho nhiều lần nếu Admin bấm lưu 2 lần)
            bool stockRestored = false;
            if (isCancelling && previousStatus != OrderStatus.Cancelled)
            {
                foreach (var detail in order.OrderDetails)
                {
                    var product = detail.Product ?? await _context.Products.FindAsync(detail.ProductId);
                    if (product != null)
                    {
                        product.StockQuantity += detail.Quantity;
                        product.IsAvailable = true;
                        product.UpdatedAt = DateTime.UtcNow;

                        _logger.LogInformation(
                            "[Admin-HoànKho] Hủy đơn #{OrderId}: Hoàn trả {Quantity} sản phẩm '{ProductName}' (ID: {ProductId}). Tồn kho mới: {NewStock}",
                            order.Id, detail.Quantity, product.Name, product.Id, product.StockQuantity);
                    }
                }

                var cancelNote = $"[Admin hủy đơn & hoàn kho lúc {DateTime.UtcNow.AddHours(7):dd/MM/yyyy HH:mm}]";
                order.Note = string.IsNullOrWhiteSpace(order.Note) ? cancelNote : $"{order.Note} | {cancelNote}";
                stockRestored = true;
            }

            order.Status = targetStatus;
            order.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            // BẮT BUỘC: Đồng bộ số lượng tồn kho mới và trạng thái đơn hàng lên Supabase Storage
            await _backupService.UploadDatabaseAsync();

            var message = stockRestored
                ? $"Đã hủy đơn hàng #{order.Id} và tự động hoàn trả số lượng sản phẩm vào kho hàng thành công!"
                : $"Đã cập nhật trạng thái đơn hàng #{order.Id} sang {order.Status} thành công!";

            return Json(new
            {
                success = true,
                message = message,
                orderId = order.Id,
                status = (int)order.Status,
                statusName = order.Status.ToString(),
                stockRestored = stockRestored
            });
        }

        [HttpPost("/Admin/Orders/CallGhnApi")]
        public async Task<IActionResult> CallGhnApi(int orderId)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            var order = await _context.Orders.FindAsync(orderId);
            if (order == null)
            {
                return Json(new { success = false, message = "Không tìm thấy đơn hàng." });
            }

            string orderCodeGhn = $"GHN{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(100, 999)}";
            order.Note = string.IsNullOrWhiteSpace(order.Note)
                ? $"[GHN: {orderCodeGhn}]"
                : $"{order.Note} | [GHN: {orderCodeGhn}]";

            // Sau khi Admin tạo vận đơn & in tem đóng gói, đơn hàng chuyển sang Confirmed (Status = 2: Chờ Shipper lấy hàng)
            if (order.Status == OrderStatus.Paid || order.Status == OrderStatus.PendingPayment)
            {
                order.Status = OrderStatus.Confirmed;
            }
            order.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            await _backupService.UploadDatabaseAsync();

            return Json(new
            {
                success = true,
                message = "Tạo vận đơn GHN thành công! Đơn hàng đã sẵn sàng ở kho chờ Shipper đến lấy.",
                orderCode = orderCodeGhn,
                newStatus = (int)order.Status,
                finalPrintUrl = $"/Admin/Orders/PrintOrderLabel?orderId={order.Id}"
            });
        }

        [HttpGet("/Admin/Orders/PrintOrderLabel")]
        public async Task<IActionResult> PrintOrderLabel(int orderId)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            var order = await _context.Orders
                .Include(o => o.OrderDetails)
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.Id == orderId);

            if (order == null) return NotFound();
            return View("~/Views/Admin/Orders/PrintOrderLabel.cshtml", order);
        }

        // =====================================================================
        // 3. QUẢN LÝ TỒN KHO & SẢN PHẨM (PRODUCTS MANAGEMENT)
        // =====================================================================

        [HttpGet("/Admin/Products")]
        [HttpGet("/Admin/Products/Index")]
        public async Task<IActionResult> Products()
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                // 0. Tự động kiểm tra & giải phóng đơn quá hạn 15 phút để hiển thị tồn kho cập nhật nhất
                try
                {
                    await _orderExpirationService.ReleaseExpiredOrdersAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Admin-Products] Bỏ qua lỗi ReleaseExpiredOrdersAsync: {Message}", ex.Message);
                }

                // 1. Tải danh mục về RAM để gán vào ViewBag phục vụ các modal thêm/sửa sản phẩm
                ViewBag.Categories = await _context.Categories
                    .AsNoTracking()
                    .OrderBy(c => c.DisplayOrder)
                    .ToListAsync();

                // 2. Tải toàn bộ danh sách sản phẩm về RAM trước để tránh lỗi NotSupportedException của SQLite
                var allProducts = await _context.Products
                    .Include(p => p.Category)
                    .AsNoTracking()
                    .ToListAsync();

                // 2.1. Tự động kiểm tra sản phẩm cận hạn sử dụng (< 15 ngày) và gửi cảnh báo Telegram (tối đa 1 lần mỗi 6 tiếng)
                try
                {
                    var nowVn = DateTime.UtcNow.AddHours(7);
                    if (!_lastExpiryAlertTime.HasValue || (nowVn - _lastExpiryAlertTime.Value).TotalHours >= 6)
                    {
                        var thresholdDate = DateOnly.FromDateTime(nowVn.AddDays(15));
                        var expiringProducts = allProducts
                            .Where(p => p.IsAvailable && p.StockQuantity > 0 && p.ExpiryDate <= thresholdDate)
                            .ToList();

                        if (expiringProducts.Any())
                        {
                            _lastExpiryAlertTime = nowVn;
                            await _telegramService.SendExpiryAlertAsync(expiringProducts);
                        }
                    }
                }
                catch (Exception alertEx)
                {
                    _logger.LogWarning(alertEx, "[Admin-Products] Bỏ qua lỗi gửi cảnh báo cận date qua Telegram: {Message}", alertEx.Message);
                }

                // 3. Sắp xếp an toàn trên RAM C# (ưu tiên hết hàng / sắp hết lên trên)
                var products = allProducts
                    .OrderBy(p => p.StockQuantity)
                    .ThenBy(p => p.Id)
                    .ToList();

                return View("~/Views/Admin/Products/Index.cshtml", products);
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN PRODUCTS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN PRODUCTS ERROR] Lỗi tải danh sách sản phẩm: {Message}", ex.Message);
                ViewBag.Categories = new List<Category>();
                return View("~/Views/Admin/Products/Index.cshtml", new List<Product>());
            }
        }

        [HttpPost("/Admin/Products/QuickRestock")]
        [HttpPost("/Admin/Products/ImportStock")]
        public async Task<IActionResult> QuickRestock(int productId, int quantity)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var product = await _context.Products.FindAsync(productId);
                if (product == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy sản phẩm." });
                }

                if (product.StockQuantity + quantity < 0)
                {
                    return Json(new { success = false, message = "Số lượng giảm vượt quá tồn kho hiện tại!" });
                }

                product.StockQuantity += quantity;
                product.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                await CheckAndSendProductAlertsAsync(product, checkLowStock: true, checkExpiry: false);

                _logger.LogInformation("[Admin-Restock] Đã cập nhật tồn kho cho {Name}: {Old} -> {New}", product.Name, product.StockQuantity - quantity, product.StockQuantity);

                return Json(new
                {
                    success = true,
                    message = $"Đã cập nhật tồn kho '{product.Name}' thành công!",
                    newStock = product.StockQuantity,
                    newStockQuantity = product.StockQuantity
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN PRODUCTS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN PRODUCTS ERROR] Lỗi cập nhật tồn kho: {Message}", ex.Message);
                return Json(new { success = false, message = "Lỗi hệ thống khi cập nhật tồn kho: " + ex.Message });
            }
        }

        /// <summary>
        /// Chuẩn hóa đường dẫn ảnh: Chuyển đổi link trang web Unsplash dạng /photos/...
        /// thành link tải ảnh trực tiếp chuẩn hiển thị web.
        /// </summary>
        public static string? NormalizeImageUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;

            var trimmed = url.Trim();
            if (trimmed.Contains("unsplash.com", StringComparison.OrdinalIgnoreCase) &&
                trimmed.Contains("/photos/", StringComparison.OrdinalIgnoreCase))
            {
                // Nếu đã là link download trực tiếp thì giữ nguyên
                if (trimmed.Contains("/download", StringComparison.OrdinalIgnoreCase))
                {
                    return trimmed;
                }

                // Cắt bỏ query parameters (sau ?)
                var cleanUrl = trimmed.Split('?')[0].TrimEnd('/');
                var photosKeyword = "/photos/";
                var photosIndex = cleanUrl.IndexOf(photosKeyword, StringComparison.OrdinalIgnoreCase);
                if (photosIndex >= 0)
                {
                    var afterPhotos = cleanUrl.Substring(photosIndex + photosKeyword.Length);
                    var lastDash = afterPhotos.LastIndexOf('-');
                    var photoId = lastDash >= 0 ? afterPhotos.Substring(lastDash + 1) : afterPhotos;
                    photoId = photoId.Trim();

                    if (!string.IsNullOrWhiteSpace(photoId))
                    {
                        return $"https://unsplash.com/photos/{photoId}/download?force=true&w=800";
                    }
                }
            }

            return trimmed;
        }

        // =====================================================================
        // PHÂN HỆ QUẢN LÝ DANH MỤC ĐẶC SẢN (CATEGORIES MANAGEMENT)
        // =====================================================================

        /// <summary>
        /// Lấy toàn bộ danh sách danh mục kèm thống kê số lượng sản phẩm liên kết (phục vụ Modal Quản lý Danh mục)
        /// </summary>
        [HttpGet("/Admin/Categories/GetAll")]
        [HttpGet("/Admin/Categories/List")]
        public async Task<IActionResult> GetCategoriesList()
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var categories = await _context.Categories
                    .AsNoTracking()
                    .OrderBy(c => c.DisplayOrder)
                    .ThenBy(c => c.Id)
                    .Select(c => new
                    {
                        c.Id,
                        c.Name,
                        c.Description,
                        c.ImageUrl,
                        c.DisplayOrder,
                        c.IsActive,
                        ProductCount = c.Products.Count()
                    })
                    .ToListAsync();

                return Json(new { success = true, categories });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Categories] Lỗi lấy danh sách danh mục: {Message}", ex.Message);
                return Json(new { success = false, message = "Không thể tải danh sách danh mục: " + ex.Message });
            }
        }

        /// <summary>
        /// Bật / Tắt trạng thái Ẩn / Hiện của danh mục (ToggleCategoryStatus)
        /// Tự động sao lưu database lên Supabase Storage sau khi cập nhật.
        /// </summary>
        [HttpPost("/Admin/Categories/ToggleCategoryStatus")]
        [HttpPost("/Admin/Categories/ToggleStatus")]
        public async Task<IActionResult> ToggleCategoryStatus(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var category = await _context.Categories.FindAsync(id);
                if (category == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy danh mục yêu cầu." });
                }

                category.IsActive = !category.IsActive;
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Category] Đã đổi trạng thái danh mục #{Id} '{Name}' sang IsActive = {IsActive}",
                    category.Id, category.Name, category.IsActive);

                return Json(new
                {
                    success = true,
                    id = category.Id,
                    isActive = category.IsActive,
                    message = $"Đã {(category.IsActive ? "kích hoạt hiển thị" : "ẩn")} danh mục '{category.Name}' khỏi trang chủ thành công!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Category] Lỗi đổi trạng thái danh mục #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi đổi trạng thái: " + ex.Message });
            }
        }

        /// <summary>
        /// Cập nhật tên danh mục, mô tả, thứ tự hiển thị và ảnh đại diện.
        /// Tự động sao lưu database lên Supabase Storage.
        /// </summary>
        [HttpPost("/Admin/Categories/Update")]
        public async Task<IActionResult> UpdateCategory(int id, string name, string? description, int? displayOrder, string? imageUrl, IFormFile? imageFile)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            if (string.IsNullOrWhiteSpace(name))
            {
                return Json(new { success = false, message = "Tên danh mục không được để trống." });
            }

            try
            {
                var category = await _context.Categories.FindAsync(id);
                if (category == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy danh mục cần cập nhật." });
                }

                var cleanName = name.Trim();
                var isDuplicate = await _context.Categories
                    .AnyAsync(c => c.Id != id && c.Name.ToLower() == cleanName.ToLower());
                if (isDuplicate)
                {
                    return Json(new { success = false, message = $"Tên danh mục '{cleanName}' đã trùng với một danh mục khác." });
                }

                // Xử lý ảnh đại diện danh mục (ưu tiên file tải lên Supabase Storage)
                if (imageFile != null && imageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(imageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        category.ImageUrl = uploadedUrl;
                    }
                }
                else if (imageUrl != null)
                {
                    var trimmedUrl = imageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        return Json(new { success = false, message = "⚠️ Đường dẫn 'blob:' là liên kết tạm của trình duyệt. Vui lòng chọn tệp ảnh từ máy tính!" });
                    }
                    if (!string.IsNullOrEmpty(trimmedUrl))
                    {
                        category.ImageUrl = NormalizeImageUrl(trimmedUrl) ?? trimmedUrl;
                    }
                    else
                    {
                        category.ImageUrl = null;
                    }
                }

                var oldName = category.Name;
                category.Name = cleanName;
                if (description != null)
                {
                    category.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
                }
                if (displayOrder.HasValue)
                {
                    category.DisplayOrder = displayOrder.Value;
                }

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Category] Đã cập nhật danh mục #{Id}: '{OldName}' -> '{NewName}'",
                    category.Id, oldName, category.Name);

                return Json(new
                {
                    success = true,
                    category = new { category.Id, category.Name, category.Description, category.ImageUrl, category.DisplayOrder, category.IsActive },
                    message = $"Đã cập nhật danh mục '{category.Name}' thành công!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Category] Lỗi cập nhật danh mục #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi cập nhật danh mục: " + ex.Message });
            }
        }

        /// <summary>
        /// Xóa danh mục sản phẩm:
        /// - Nếu danh mục đang có sản phẩm (kể cả đã xóa mềm), cảnh báo từ chối xóa để bảo toàn dữ liệu hóa đơn cũ, gợi ý dùng tính năng Ẩn.
        /// - Nếu danh mục hoàn toàn trống, cho phép xóa vĩnh viễn và đồng bộ sao lưu lên Supabase Storage.
        /// </summary>
        [HttpPost("/Admin/Categories/Delete")]
        public async Task<IActionResult> DeleteCategory(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var category = await _context.Categories
                    .Include(c => c.Products)
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (category == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy danh mục cần xóa." });
                }

                var productCount = category.Products.Count;
                if (productCount > 0)
                {
                    return Json(new
                    {
                        success = false,
                        hasProducts = true,
                        productCount = productCount,
                        message = $"⚠️ Danh mục '{category.Name}' đang có {productCount} sản phẩm liên kết (kể cả sản phẩm trong hóa đơn cũ). Vui lòng chuyển các sản phẩm sang danh mục khác trước khi xóa, hoặc sử dụng tính năng 'Ẩn danh mục' để bảo toàn toàn vẹn dữ liệu hệ thống!"
                    });
                }

                var deletedName = category.Name;
                _context.Categories.Remove(category);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Category] Đã xóa vĩnh viễn danh mục trống #{Id}: '{Name}'", id, deletedName);

                return Json(new
                {
                    success = true,
                    message = $"Đã xóa vĩnh viễn danh mục '{deletedName}' thành công!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Category] Lỗi xóa danh mục #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi xóa danh mục: " + ex.Message });
            }
        }

        [HttpPost("/Admin/Categories/Create")]
        [HttpPost("/Admin/Categories/QuickCreate")]
        [HttpPost("/Admin/QuickCreateCategory")]
        public async Task<IActionResult> QuickCreateCategory(string name, string? description, int? displayOrder, string? imageUrl, IFormFile? imageFile)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);
            if (string.IsNullOrWhiteSpace(name))
            {
                return Json(new { success = false, message = "Tên danh mục không được để trống." });
            }

            try
            {
                var cleanName = name.Trim();
                var existing = await _context.Categories.FirstOrDefaultAsync(c => c.Name.ToLower() == cleanName.ToLower());
                if (existing != null)
                {
                    return Json(new
                    {
                        success = true,
                        category = new { existing.Id, existing.Name, existing.ImageUrl },
                        message = $"Danh mục '{existing.Name}' đã tồn tại sẵn trong hệ thống!"
                    });
                }

                string? resolvedImageUrl = null;
                if (imageFile != null && imageFile.Length > 0)
                {
                    resolvedImageUrl = await _backupService.UploadPublicImageAsync(imageFile);
                }
                else if (!string.IsNullOrWhiteSpace(imageUrl))
                {
                    var trimmedUrl = imageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        return Json(new { success = false, message = "⚠️ Đường dẫn 'blob:' là liên kết tạm của trình duyệt. Vui lòng chọn tệp ảnh từ máy tính!" });
                    }
                    resolvedImageUrl = NormalizeImageUrl(trimmedUrl) ?? trimmedUrl;
                }

                var maxOrder = await _context.Categories.MaxAsync(c => (int?)c.DisplayOrder) ?? 0;
                var category = new Category
                {
                    Name = cleanName,
                    Description = !string.IsNullOrWhiteSpace(description) ? description.Trim() : $"Đặc sản thuộc nhóm {cleanName}",
                    ImageUrl = resolvedImageUrl,
                    DisplayOrder = displayOrder.HasValue ? displayOrder.Value : (maxOrder + 1),
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                };

                await _context.Categories.AddAsync(category);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Category] Đã tạo nhanh danh mục mới #{Id}: '{Name}'", category.Id, category.Name);

                return Json(new
                {
                    success = true,
                    category = new { category.Id, category.Name, category.ImageUrl, category.DisplayOrder, category.IsActive },
                    message = $"Đã tạo thành công danh mục mới '{category.Name}'!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi tạo nhanh danh mục: {Message}", ex.Message);
                return Json(new { success = false, message = "Lỗi khi tạo danh mục: " + ex.Message });
            }
        }

        [HttpPost("/Admin/Products/Create")]
        [HttpPost("/Admin/CreateProduct")]
        public async Task<IActionResult> CreateProduct(Product product, string? newCategoryName, IFormFile? imageFile)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                // 1. Ưu tiên upload tệp ảnh trực tiếp từ máy tính lên Supabase Storage
                if (imageFile != null && imageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(imageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        product.ImageUrl = uploadedUrl;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(product.ImageUrl))
                {
                    var trimmedUrl = product.ImageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["AdminError"] = "⚠️ Đường dẫn ảnh dạng 'blob:' là liên kết tạm của trình duyệt và không thể hiển thị trên gian hàng. Vui lòng lưu ảnh về máy tính rồi sử dụng nút 'Tải ảnh trực tiếp từ máy tính' bên dưới để tải lên hệ thống!";
                        return RedirectToAction(nameof(Products));
                    }
                    product.ImageUrl = NormalizeImageUrl(trimmedUrl);
                }

                // Nếu Admin nhập tên danh mục mới ngay tại form
                if (!string.IsNullOrWhiteSpace(newCategoryName))
                {
                    var cleanCatName = newCategoryName.Trim();
                    var existingCat = await _context.Categories.FirstOrDefaultAsync(c => c.Name.ToLower() == cleanCatName.ToLower());
                    if (existingCat != null)
                    {
                        product.CategoryId = existingCat.Id;
                    }
                    else
                    {
                        var maxOrder = await _context.Categories.MaxAsync(c => (int?)c.DisplayOrder) ?? 0;
                        var newCat = new Category
                        {
                            Name = cleanCatName,
                            Description = $"Đặc sản thuộc nhóm {cleanCatName}",
                            DisplayOrder = maxOrder + 1,
                            IsActive = true,
                            CreatedAt = DateTime.UtcNow
                        };
                        await _context.Categories.AddAsync(newCat);
                        await _context.SaveChangesAsync();
                        product.CategoryId = newCat.Id;
                        _logger.LogInformation("[Admin-CreateProduct] Đã tạo tự động danh mục mới #{Id}: '{Name}'", newCat.Id, newCat.Name);
                    }
                }

                product.IngredientsOrMaterials = string.IsNullOrWhiteSpace(product.IngredientsOrMaterials) ? null : product.IngredientsOrMaterials.Trim();
                product.PackagingSpecs = string.IsNullOrWhiteSpace(product.PackagingSpecs) ? null : product.PackagingSpecs.Trim();
                product.UsageAndStorage = string.IsNullOrWhiteSpace(product.UsageAndStorage) ? null : product.UsageAndStorage.Trim();
                product.Brand = string.IsNullOrWhiteSpace(product.Brand) ? null : product.Brand.Trim();
                product.CreatedAt = DateTime.UtcNow;
                product.UpdatedAt = DateTime.UtcNow;
                if (string.IsNullOrWhiteSpace(product.Slug))
                {
                    product.Slug = (product.Name ?? "sp").ToLowerInvariant().Replace(" ", "-");
                }

                await _context.Products.AddAsync(product);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                await CheckAndSendProductAlertsAsync(product, checkLowStock: true, checkExpiry: true);

                TempData["AdminSuccess"] = $"🎉 Đã thêm mới thành công sản phẩm '{product.Name}'!";
                return RedirectToAction(nameof(Products));
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN PRODUCTS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN PRODUCTS ERROR] Lỗi thêm sản phẩm: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi thêm sản phẩm: " + ex.Message;
                return RedirectToAction(nameof(Products));
            }
        }

        [HttpPost("/Admin/Products/Edit")]
        [HttpPost("/Admin/EditProduct")]
        public async Task<IActionResult> EditProduct(
            int id,
            string name,
            int categoryId,
            decimal price,
            int stockQuantity,
            string? expiryDate,
            string? imageUrl,
            string? description,
            bool isAvailable,
            string? newCategoryName,
            string? ingredientsOrMaterials,
            string? packagingSpecs,
            string? usageAndStorage,
            string? brand,
            IFormFile? imageFile)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var product = await _context.Products.FindAsync(id);
                if (product == null)
                {
                    if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                    {
                        return Json(new { success = false, message = "Không tìm thấy sản phẩm." });
                    }
                    TempData["AdminError"] = "Không tìm thấy sản phẩm.";
                    return RedirectToAction(nameof(Products));
                }

                // 1. Ưu tiên upload tệp ảnh trực tiếp từ máy tính lên Supabase Storage
                if (imageFile != null && imageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(imageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        product.ImageUrl = uploadedUrl;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(imageUrl))
                {
                    var trimmedUrl = imageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        var errMsg = "⚠️ Đường dẫn ảnh dạng 'blob:' là liên kết tạm của trình duyệt và không thể hiển thị trên gian hàng. Vui lòng lưu ảnh về máy tính rồi sử dụng nút 'Tải ảnh trực tiếp từ máy tính' bên dưới!";
                        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                        {
                            return Json(new { success = false, message = errMsg });
                        }
                        TempData["AdminError"] = errMsg;
                        return RedirectToAction(nameof(Products));
                    }
                    product.ImageUrl = NormalizeImageUrl(trimmedUrl);
                }
                else
                {
                    product.ImageUrl = NormalizeImageUrl(imageUrl);
                }

                // Nếu Admin nhập tên danh mục mới khi sửa
                if (!string.IsNullOrWhiteSpace(newCategoryName))
                {
                    var cleanCatName = newCategoryName.Trim();
                    var existingCat = await _context.Categories.FirstOrDefaultAsync(c => c.Name.ToLower() == cleanCatName.ToLower());
                    if (existingCat != null)
                    {
                        categoryId = existingCat.Id;
                    }
                    else
                    {
                        var maxOrder = await _context.Categories.MaxAsync(c => (int?)c.DisplayOrder) ?? 0;
                        var newCat = new Category
                        {
                            Name = cleanCatName,
                            Description = $"Đặc sản thuộc nhóm {cleanCatName}",
                            DisplayOrder = maxOrder + 1,
                            IsActive = true,
                            CreatedAt = DateTime.UtcNow
                        };
                        await _context.Categories.AddAsync(newCat);
                        await _context.SaveChangesAsync();
                        categoryId = newCat.Id;
                        _logger.LogInformation("[Admin-EditProduct] Đã tạo tự động danh mục mới #{Id}: '{Name}'", newCat.Id, newCat.Name);
                    }
                }

                product.Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : product.Name;
                product.Description = description?.Trim();
                product.Price = price;
                product.StockQuantity = Math.Max(0, stockQuantity);
                product.CategoryId = categoryId;
                product.IngredientsOrMaterials = string.IsNullOrWhiteSpace(ingredientsOrMaterials) ? null : ingredientsOrMaterials.Trim();
                product.PackagingSpecs = string.IsNullOrWhiteSpace(packagingSpecs) ? null : packagingSpecs.Trim();
                product.UsageAndStorage = string.IsNullOrWhiteSpace(usageAndStorage) ? null : usageAndStorage.Trim();
                product.Brand = string.IsNullOrWhiteSpace(brand) ? null : brand.Trim();
                product.IsAvailable = isAvailable;
                product.UpdatedAt = DateTime.UtcNow;

                if (!string.IsNullOrWhiteSpace(expiryDate))
                {
                    if (DateOnly.TryParse(expiryDate, out var dOnly))
                    {
                        product.ExpiryDate = dOnly;
                    }
                    else if (DateTime.TryParse(expiryDate, out var dt))
                    {
                        product.ExpiryDate = DateOnly.FromDateTime(dt);
                    }
                }

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                await CheckAndSendProductAlertsAsync(product, checkLowStock: true, checkExpiry: true);

                _logger.LogInformation("[Admin-EditProduct] Đã cập nhật sản phẩm #{Id} ({Name}) thành công.", product.Id, product.Name);

                if (Request.Headers["X-Requested-With"] == "XMLHttpRequest" || Request.Headers.Accept.ToString().Contains("application/json"))
                {
                    return Json(new
                    {
                        success = true,
                        message = $"Đã cập nhật sản phẩm '{product.Name}' thành công!",
                        product = new
                        {
                            product.Id,
                            product.Name,
                            product.Price,
                            product.StockQuantity,
                            ExpiryDate = product.ExpiryDate.ToString("yyyy-MM-dd"),
                            product.ImageUrl,
                            product.IsAvailable
                        }
                    });
                }

                TempData["AdminSuccess"] = $"✅ Đã cập nhật sản phẩm '{product.Name}' thành công!";
                return RedirectToAction(nameof(Products));
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN PRODUCTS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN PRODUCTS ERROR] Lỗi cập nhật sản phẩm: {Message}", ex.Message);
                if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                {
                    return Json(new { success = false, message = "Lỗi khi cập nhật sản phẩm: " + ex.Message });
                }
                TempData["AdminError"] = "Lỗi khi cập nhật sản phẩm: " + ex.Message;
                return RedirectToAction(nameof(Products));
            }
        }

        [HttpPost("/Admin/Products/ToggleVisibility/{id:int}")]
        [HttpPost("/Admin/Products/ToggleVisibility")]
        [HttpPost("/Admin/ToggleProductVisibility")]
        public async Task<IActionResult> ToggleProductVisibility(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var product = await _context.Products.FindAsync(id);
                if (product == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy sản phẩm." });
                }

                product.IsAvailable = !product.IsAvailable;
                product.UpdatedAt = DateTime.UtcNow;

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                var statusText = product.IsAvailable ? "Đang mở bán" : "Đã tạm ẩn";
                _logger.LogInformation("[Admin-Visibility] Đổi trạng thái sản phẩm #{Id} ({Name}): {Status}", product.Id, product.Name, statusText);

                return Json(new
                {
                    success = true,
                    message = $"Đã chuyển trạng thái sản phẩm '{product.Name}' sang: {statusText}!",
                    isAvailable = product.IsAvailable,
                    statusText = statusText
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN PRODUCTS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN PRODUCTS ERROR] Lỗi chuyển trạng thái hiển thị: {Message}", ex.Message);
                return Json(new { success = false, message = "Lỗi khi chuyển trạng thái hiển thị: " + ex.Message });
            }
        }

        [HttpPost("/Admin/Products/Delete/{id:int}")]
        [HttpPost("/Admin/Products/Delete")]
        [HttpPost("/Admin/DeleteProduct/{id:int}")]
        [HttpPost("/Admin/DeleteProduct")]
        public async Task<IActionResult> DeleteProduct(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var product = await _context.Products.FindAsync(id);
                if (product == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy sản phẩm." });
                }

                // Kiểm tra xem sản phẩm đã từng phát sinh trong đơn hàng nào chưa
                var hasOrders = await _context.OrderDetails.AnyAsync(od => od.ProductId == id);
                if (hasOrders)
                {
                    // Nếu đã có trong đơn hàng -> Không xóa cứng mà chuyển sang ẩn bán (Soft-delete)
                    product.IsAvailable = false;
                    product.UpdatedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync();
                    await _backupService.UploadDatabaseAsync();

                    _logger.LogWarning("[Admin-Delete] Sản phẩm #{Id} ({Name}) đã có trong đơn hàng. Tự động chuyển sang Đã ẩn bán.", product.Id, product.Name);

                    return Json(new
                    {
                        success = true,
                        isSoftDeleted = true,
                        message = $"Sản phẩm '{product.Name}' đã có trong lịch sử đơn hàng nên hệ thống đã tự động chuyển sang trạng thái [Đã ẩn bán] để bảo toàn dữ liệu kế toán!"
                    });
                }

                // Nếu chưa có đơn hàng nào -> Xóa vĩnh viễn khỏi bảng Products
                _context.Products.Remove(product);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Delete] Đã xóa vĩnh viễn sản phẩm #{Id} ({Name}) thành công.", product.Id, product.Name);

                return Json(new
                {
                    success = true,
                    isSoftDeleted = false,
                    message = $"Đã xóa vĩnh viễn sản phẩm '{product.Name}' thành công!"
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("=== [ADMIN PRODUCTS ERROR]: " + ex.ToString());
                _logger.LogError(ex, "=== [ADMIN PRODUCTS ERROR] Lỗi xóa sản phẩm #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi xóa sản phẩm: " + ex.Message });
            }
        }

        // =====================================================================
        // 4. BÁO CÁO DOANH THU HÔM NAY QUA TELEGRAM BOT (ACTION KÍCH HOẠT THỦ CÔNG)
        // =====================================================================

        /// <summary>
        /// Kích hoạt gửi ngay báo cáo tổng kết doanh thu và đơn hàng trong ngày về Telegram Bot của Quản trị viên
        /// </summary>
        [HttpGet("/Admin/SendDailyReportNow")]
        [HttpPost("/Admin/SendDailyReportNow")]
        public async Task<IActionResult> SendDailyReportNow()
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var nowVn = DateTime.UtcNow.AddHours(7);
                var targetDate = nowVn.Date;
                var startUtc = targetDate.AddHours(-7);
                var endUtc = startUtc.AddDays(1);

                // Nạp danh sách đơn hàng trong ngày về RAM
                var dayOrders = await _context.Orders
                    .Include(o => o.OrderDetails)
                    .AsNoTracking()
                    .Where(o => o.CreatedAt >= startUtc && o.CreatedAt < endUtc)
                    .ToListAsync();

                int totalOrders = dayOrders.Count;
                int completedOrders = dayOrders.Count(o => 
                    o.Status == OrderStatus.Paid || 
                    o.Status == OrderStatus.Confirmed || 
                    o.Status == OrderStatus.Shipping || 
                    o.Status == OrderStatus.Delivered);
                int cancelledOrders = dayOrders.Count(o => o.Status == OrderStatus.Cancelled);

                bool IsCod(Order o) => 
                    (o.PaymentMethod != null && o.PaymentMethod.Contains("COD")) || 
                    (o.Note != null && o.Note.Contains("COD"));

                decimal payosRevenue = dayOrders
                    .Where(o => !IsCod(o) && o.Status != OrderStatus.PendingPayment && o.Status != OrderStatus.Cancelled)
                    .Sum(o => o.TotalAmount);

                decimal codRevenue = dayOrders
                    .Where(o => IsCod(o) && (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipping || o.Status == OrderStatus.Confirmed))
                    .Sum(o => o.TotalAmount);

                var topProduct = dayOrders
                    .Where(o => o.Status != OrderStatus.Cancelled)
                    .SelectMany(o => o.OrderDetails)
                    .GroupBy(d => d.ProductName)
                    .OrderByDescending(g => g.Sum(d => d.Quantity))
                    .Select(g => $"{g.Key} ({g.Sum(d => d.Quantity)} sp)")
                    .FirstOrDefault() ?? "Chưa có phát sinh";

                await _telegramService.SendDailyRevenueReportAsync(
                    targetDate, 
                    totalOrders, 
                    completedOrders, 
                    cancelledOrders, 
                    payosRevenue, 
                    codRevenue, 
                    topProduct);

                TempData["Success"] = "Đã gửi báo cáo doanh thu hôm nay về Telegram!";
                TempData["AdminSuccess"] = "Đã gửi báo cáo doanh thu hôm nay về Telegram!";
                _logger.LogInformation("[Admin] Quản trị viên đã bấm gửi báo cáo doanh thu thủ công qua Telegram thành công.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin] Lỗi khi gửi báo cáo doanh thu Telegram: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi gửi báo cáo Telegram: " + ex.Message;
            }

            return RedirectToAction(nameof(Orders));
        }

        // =====================================================================
        // 4. PHÂN HỆ QUẢN TRỊ BANNER ĐỘNG (NO-CODE BANNER MANAGEMENT)
        // =====================================================================

        /// <summary>
        /// Trang danh sách quản trị Banner
        /// </summary>
        [HttpGet("/Admin/Banners")]
        public async Task<IActionResult> Banners()
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var banners = await _context.Banners
                    .AsNoTracking()
                    .OrderBy(b => b.DisplayOrder)
                    .ThenBy(b => b.Id)
                    .ToListAsync();

                var settings = await _context.SiteSettings.AsNoTracking().ToListAsync();
                ViewBag.BrandLogoUrl = settings.FirstOrDefault(s => s.Key == "BrandLogoUrl")?.Value ?? "";
                ViewBag.BrandName = settings.FirstOrDefault(s => s.Key == "BrandName")?.Value;
                if (string.IsNullOrWhiteSpace(ViewBag.BrandName)) ViewBag.BrandName = "Đặc sản Huế";

                return View("~/Views/Admin/Banners.cshtml", banners);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Banners] Lỗi lấy danh sách Banner: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi tải danh sách Banner: " + ex.Message;
                return View("~/Views/Admin/Banners.cshtml", new List<Banner>());
            }
        }

        /// <summary>
        /// Tạo mới Banner quảng bá
        /// </summary>
        [HttpPost("/Admin/Banners/Create")]
        public async Task<IActionResult> CreateBanner(Banner banner, IFormFile? imageFile)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                // 1. Ưu tiên upload tệp ảnh trực tiếp từ máy tính lên Supabase Storage
                if (imageFile != null && imageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(imageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        banner.ImageUrl = uploadedUrl;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(banner.ImageUrl))
                {
                    var trimmedUrl = banner.ImageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["AdminError"] = "⚠️ Đường dẫn ảnh dạng 'blob:' là liên kết tạm của trình duyệt. Vui lòng tải ảnh về máy và sử dụng nút 'Tải ảnh trực tiếp từ máy tính' bên dưới để tải lên hệ thống!";
                        return RedirectToAction(nameof(Banners));
                    }
                    banner.ImageUrl = NormalizeImageUrl(trimmedUrl) ?? trimmedUrl;
                }

                if (string.IsNullOrWhiteSpace(banner.Title) || string.IsNullOrWhiteSpace(banner.ImageUrl))
                {
                    TempData["AdminError"] = "Vui lòng nhập đầy đủ Tiêu đề và Đường dẫn ảnh nền (hoặc chọn tệp ảnh tải lên).";
                    return RedirectToAction(nameof(Banners));
                }

                banner.Title = banner.Title.Trim();
                banner.BadgeText = string.IsNullOrWhiteSpace(banner.BadgeText) ? null : banner.BadgeText.Trim();
                banner.Subtitle = string.IsNullOrWhiteSpace(banner.Subtitle) ? null : banner.Subtitle.Trim();
                banner.ButtonText = string.IsNullOrWhiteSpace(banner.ButtonText) ? null : banner.ButtonText.Trim();
                banner.ActionType = string.IsNullOrWhiteSpace(banner.ActionType) ? "NONE" : banner.ActionType.Trim().ToUpperInvariant();
                banner.ActionValue = string.IsNullOrWhiteSpace(banner.ActionValue) ? null : banner.ActionValue.Trim();
                banner.CreatedAt = DateTime.UtcNow;

                await _context.Banners.AddAsync(banner);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Banner] Đã tạo Banner mới #{Id}: '{Title}'", banner.Id, banner.Title);
                TempData["AdminSuccess"] = $"Đã tạo mới Banner '{banner.Title}' thành công!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Banner] Lỗi khi tạo Banner: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi tạo Banner: " + ex.Message;
            }

            return RedirectToAction(nameof(Banners));
        }

        /// <summary>
        /// Cập nhật Banner
        /// </summary>
        [HttpPost("/Admin/Banners/Update")]
        public async Task<IActionResult> UpdateBanner(Banner banner, IFormFile? imageFile)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var existing = await _context.Banners.FindAsync(banner.Id);
                if (existing == null)
                {
                    TempData["AdminError"] = "Không tìm thấy Banner cần cập nhật.";
                    return RedirectToAction(nameof(Banners));
                }

                // 1. Ưu tiên upload tệp ảnh trực tiếp từ máy tính lên Supabase Storage
                if (imageFile != null && imageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(imageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        existing.ImageUrl = uploadedUrl;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(banner.ImageUrl))
                {
                    var trimmedUrl = banner.ImageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["AdminError"] = "⚠️ Đường dẫn ảnh dạng 'blob:' là liên kết tạm của trình duyệt. Vui lòng tải ảnh về máy và sử dụng nút 'Tải ảnh trực tiếp từ máy tính' bên dưới để tải lên hệ thống!";
                        return RedirectToAction(nameof(Banners));
                    }
                    existing.ImageUrl = NormalizeImageUrl(trimmedUrl) ?? trimmedUrl;
                }

                existing.Title = banner.Title.Trim();
                existing.BadgeText = string.IsNullOrWhiteSpace(banner.BadgeText) ? null : banner.BadgeText.Trim();
                existing.Subtitle = string.IsNullOrWhiteSpace(banner.Subtitle) ? null : banner.Subtitle.Trim();
                existing.ButtonText = string.IsNullOrWhiteSpace(banner.ButtonText) ? null : banner.ButtonText.Trim();
                existing.ActionType = string.IsNullOrWhiteSpace(banner.ActionType) ? "NONE" : banner.ActionType.Trim().ToUpperInvariant();
                existing.ActionValue = string.IsNullOrWhiteSpace(banner.ActionValue) ? null : banner.ActionValue.Trim();
                existing.DisplayOrder = banner.DisplayOrder;
                existing.IsActive = banner.IsActive;

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Banner] Đã cập nhật Banner #{Id}: '{Title}'", existing.Id, existing.Title);
                TempData["AdminSuccess"] = $"Đã cập nhật Banner '{existing.Title}' thành công!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Banner] Lỗi khi cập nhật Banner #{Id}: {Message}", banner.Id, ex.Message);
                TempData["AdminError"] = "Lỗi khi cập nhật Banner: " + ex.Message;
            }

            return RedirectToAction(nameof(Banners));
        }

        /// <summary>
        /// Bật / Tắt trạng thái Ẩn / Hiện của Banner
        /// </summary>
        [HttpPost("/Admin/Banners/ToggleStatus")]
        public async Task<IActionResult> ToggleBannerStatus(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var banner = await _context.Banners.FindAsync(id);
                if (banner == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy Banner yêu cầu." });
                }

                banner.IsActive = !banner.IsActive;
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Banner] Đã đổi trạng thái Banner #{Id} '{Title}' sang IsActive = {IsActive}",
                    banner.Id, banner.Title, banner.IsActive);

                return Json(new
                {
                    success = true,
                    isActive = banner.IsActive,
                    message = $"Đã {(banner.IsActive ? "hiển thị" : "ẩn")} Banner '{banner.Title}' khỏi trang chủ!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Banner] Lỗi khi đổi trạng thái Banner #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi đổi trạng thái: " + ex.Message });
            }
        }

        /// <summary>
        /// Xóa Banner vĩnh viễn
        /// </summary>
        [HttpPost("/Admin/Banners/Delete")]
        public async Task<IActionResult> DeleteBanner(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var banner = await _context.Banners.FindAsync(id);
                if (banner == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy Banner cần xóa." });
                }

                var title = banner.Title;
                _context.Banners.Remove(banner);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Banner] Đã xóa Banner #{Id}: '{Title}'", id, title);
                return Json(new { success = true, message = $"Đã xóa Banner '{title}' thành công!" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Banner] Lỗi khi xóa Banner #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi xóa Banner: " + ex.Message });
            }
        }

        // =====================================================================
        // PHÂN HỆ QUẢN TRỊ BLOG ĐỘNG (NO-CODE BLOG MANAGEMENT)
        // =====================================================================

        /// <summary>
        /// Tạo đường dẫn Slug chuẩn SEO tiếng Việt không dấu và tự kiểm tra trùng lặp trong BlogPosts.
        /// </summary>
        private async Task<string> GenerateUniqueBlogSlugAsync(string title, int? excludeId = null)
        {
            if (string.IsNullOrWhiteSpace(title))
                return $"bai-viet-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

            var decomposed = title.Trim().ToLowerInvariant()
                .Replace('đ', 'd')
                .Normalize(System.Text.NormalizationForm.FormD);

            var sb = new System.Text.StringBuilder(decomposed.Length);
            bool lastWasHyphen = false;

            foreach (var ch in decomposed)
            {
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == System.Globalization.UnicodeCategory.NonSpacingMark)
                    continue;

                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    sb.Append(ch);
                    lastWasHyphen = false;
                }
                else if (!lastWasHyphen && sb.Length > 0)
                {
                    sb.Append('-');
                    lastWasHyphen = true;
                }
            }

            var baseSlug = sb.ToString().Trim('-');
            if (string.IsNullOrEmpty(baseSlug))
                baseSlug = $"bai-viet-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

            var candidate = baseSlug;
            var suffix = 2;
            while (await _context.BlogPosts.AnyAsync(b => b.Slug == candidate && (!excludeId.HasValue || b.Id != excludeId.Value)))
            {
                candidate = $"{baseSlug}-{suffix++}";
            }

            return candidate;
        }

        /// <summary>
        /// Trang danh sách quản trị Blog & Cẩm nang ẩm thực Cố Đô
        /// </summary>
        [HttpGet("/Admin/Blogs")]
        public async Task<IActionResult> Blogs()
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var blogs = await _context.BlogPosts
                    .AsNoTracking()
                    .OrderByDescending(b => b.IsFeatured)
                    .ThenByDescending(b => b.CreatedAt)
                    .ToListAsync();

                return View("~/Views/Admin/Blogs.cshtml", blogs);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Blogs] Lỗi lấy danh sách bài viết Blog: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi tải danh sách bài viết: " + ex.Message;
                return View("~/Views/Admin/Blogs.cshtml", new List<BlogPost>());
            }
        }

        /// <summary>
        /// Tạo mới bài viết Blog (hỗ trợ URL hoặc upload ảnh bìa lên Supabase Storage)
        /// </summary>
        [HttpPost("/Admin/Blogs/Create")]
        public async Task<IActionResult> CreateBlog(BlogPost blog, IFormFile? coverImageFile)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                if (string.IsNullOrWhiteSpace(blog.Title) || string.IsNullOrWhiteSpace(blog.Content))
                {
                    TempData["AdminError"] = "Vui lòng nhập đầy đủ Tiêu đề và Nội dung chi tiết bài viết.";
                    return RedirectToAction(nameof(Blogs));
                }

                // Ưu tiên tải tệp ảnh bìa trực tiếp từ máy tính lên Supabase Storage
                if (coverImageFile != null && coverImageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(coverImageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        blog.CoverImageUrl = uploadedUrl;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(blog.CoverImageUrl))
                {
                    var trimmedUrl = blog.CoverImageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["AdminError"] = "⚠️ Đường dẫn ảnh dạng 'blob:' là liên kết tạm. Vui lòng chọn tệp ảnh từ máy tính để tải lên hệ thống!";
                        return RedirectToAction(nameof(Blogs));
                    }
                    blog.CoverImageUrl = NormalizeImageUrl(trimmedUrl) ?? trimmedUrl;
                }
                else
                {
                    blog.CoverImageUrl = "https://images.unsplash.com/photo-1582878826629-29b7ad1cdc43?w=1000&h=600&fit=crop&q=80";
                }

                blog.Title = blog.Title.Trim();
                blog.Slug = await GenerateUniqueBlogSlugAsync(blog.Title);
                blog.Category = string.IsNullOrWhiteSpace(blog.Category) ? "Văn hóa & Ẩm thực Huế" : blog.Category.Trim();
                blog.Summary = string.IsNullOrWhiteSpace(blog.Summary)
                    ? (blog.Content.Trim().Length > 180 ? blog.Content.Trim()[..180] + "..." : blog.Content.Trim())
                    : blog.Summary.Trim();
                blog.Content = blog.Content.Trim();
                blog.Author = string.IsNullOrWhiteSpace(blog.Author) ? "Ban biên tập EcommerceHue" : blog.Author.Trim();
                blog.CreatedAt = DateTime.UtcNow;
                blog.UpdatedAt = null;

                await _context.BlogPosts.AddAsync(blog);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Blog] Đã xuất bản bài viết #{Id}: '{Title}'", blog.Id, blog.Title);
                TempData["AdminSuccess"] = $"Đã tạo bài viết '{blog.Title}' thành công!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Blog] Lỗi khi tạo bài viết: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi tạo bài viết: " + ex.Message;
            }

            return RedirectToAction(nameof(Blogs));
        }

        /// <summary>
        /// Cập nhật nội dung bài viết Blog
        /// </summary>
        [HttpPost("/Admin/Blogs/Update")]
        public async Task<IActionResult> UpdateBlog(BlogPost blog, IFormFile? coverImageFile)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var existing = await _context.BlogPosts.FindAsync(blog.Id);
                if (existing == null)
                {
                    TempData["AdminError"] = "Không tìm thấy bài viết cần chỉnh sửa.";
                    return RedirectToAction(nameof(Blogs));
                }

                if (string.IsNullOrWhiteSpace(blog.Title) || string.IsNullOrWhiteSpace(blog.Content))
                {
                    TempData["AdminError"] = "Tiêu đề và Nội dung chi tiết không được để trống.";
                    return RedirectToAction(nameof(Blogs));
                }

                // Ưu tiên tải tệp ảnh bìa trực tiếp từ máy tính lên Supabase Storage
                if (coverImageFile != null && coverImageFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(coverImageFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        existing.CoverImageUrl = uploadedUrl;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(blog.CoverImageUrl))
                {
                    var trimmedUrl = blog.CoverImageUrl.Trim();
                    if (trimmedUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["AdminError"] = "⚠️ Đường dẫn ảnh dạng 'blob:' là liên kết tạm. Vui lòng chọn tệp ảnh từ máy tính để tải lên hệ thống!";
                        return RedirectToAction(nameof(Blogs));
                    }
                    existing.CoverImageUrl = NormalizeImageUrl(trimmedUrl) ?? trimmedUrl;
                }

                var newTitle = blog.Title.Trim();
                if (!string.Equals(existing.Title, newTitle, StringComparison.Ordinal))
                {
                    existing.Slug = await GenerateUniqueBlogSlugAsync(newTitle, existing.Id);
                }

                existing.Title = newTitle;
                existing.Category = string.IsNullOrWhiteSpace(blog.Category) ? "Văn hóa & Ẩm thực Huế" : blog.Category.Trim();
                existing.Summary = string.IsNullOrWhiteSpace(blog.Summary)
                    ? (blog.Content.Trim().Length > 180 ? blog.Content.Trim()[..180] + "..." : blog.Content.Trim())
                    : blog.Summary.Trim();
                existing.Content = blog.Content.Trim();
                existing.Author = string.IsNullOrWhiteSpace(blog.Author) ? "Ban biên tập EcommerceHue" : blog.Author.Trim();
                existing.IsFeatured = blog.IsFeatured;
                existing.IsPublished = blog.IsPublished;
                existing.UpdatedAt = DateTime.UtcNow;

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Blog] Đã cập nhật bài viết #{Id}: '{Title}'", existing.Id, existing.Title);
                TempData["AdminSuccess"] = $"Đã cập nhật bài viết '{existing.Title}' thành công!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Blog] Lỗi khi cập nhật bài viết #{Id}: {Message}", blog.Id, ex.Message);
                TempData["AdminError"] = "Lỗi khi cập nhật bài viết: " + ex.Message;
            }

            return RedirectToAction(nameof(Blogs));
        }

        /// <summary>
        /// Ẩn / Hiện bài viết tức thì (Toggle IsPublished)
        /// </summary>
        [HttpPost("/Admin/Blogs/ToggleStatus")]
        public async Task<IActionResult> ToggleBlogStatus(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var blog = await _context.BlogPosts.FindAsync(id);
                if (blog == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy bài viết yêu cầu." });
                }

                blog.IsPublished = !blog.IsPublished;
                blog.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Blog] Đã đổi trạng thái bài viết #{Id} sang IsPublished = {IsPublished}",
                    blog.Id, blog.IsPublished);

                return Json(new
                {
                    success = true,
                    isPublished = blog.IsPublished,
                    message = $"Đã {(blog.IsPublished ? "xuất bản" : "tạm ẩn")} bài viết '{blog.Title}'!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Blog] Lỗi khi đổi trạng thái bài viết #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi đổi trạng thái: " + ex.Message });
            }
        }

        /// <summary>
        /// Bật / Tắt đánh dấu bài viết nổi bật (Toggle IsFeatured)
        /// </summary>
        [HttpPost("/Admin/Blogs/ToggleFeatured")]
        public async Task<IActionResult> ToggleFeaturedBlog(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var blog = await _context.BlogPosts.FindAsync(id);
                if (blog == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy bài viết yêu cầu." });
                }

                blog.IsFeatured = !blog.IsFeatured;
                blog.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Blog] Đã đổi trạng thái nổi bật bài viết #{Id} sang IsFeatured = {IsFeatured}",
                    blog.Id, blog.IsFeatured);

                return Json(new
                {
                    success = true,
                    isFeatured = blog.IsFeatured,
                    message = $"Đã {(blog.IsFeatured ? "đánh dấu nổi bật" : "bỏ nổi bật")} bài viết '{blog.Title}'!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Blog] Lỗi khi đổi trạng thái nổi bật bài viết #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi cập nhật nổi bật: " + ex.Message });
            }
        }

        /// <summary>
        /// Xóa vĩnh viễn bài viết Blog
        /// </summary>
        [HttpPost("/Admin/Blogs/Delete")]
        public async Task<IActionResult> DeleteBlog(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var blog = await _context.BlogPosts.FindAsync(id);
                if (blog == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy bài viết cần xóa." });
                }

                var title = blog.Title;
                _context.BlogPosts.Remove(blog);
                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();

                _logger.LogInformation("[Admin-Blog] Đã xóa bài viết #{Id}: '{Title}'", id, title);
                return Json(new { success = true, message = $"Đã xóa bài viết '{title}' thành công!" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-Blog] Lỗi khi xóa bài viết #{Id}: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi khi xóa bài viết: " + ex.Message });
            }
        }

        // =====================================================================
        // CÀI ĐẶT LOGO THƯƠNG HIỆU ĐỘNG (SITE SETTINGS)
        // =====================================================================

        /// <summary>
        /// Cập nhật hoặc khôi phục mặc định Logo & Tên thương hiệu (lưu SQLite + sao lưu Supabase Storage)
        /// </summary>
        [HttpPost("/Admin/SiteSettings/UpdateLogo")]
        public async Task<IActionResult> UpdateBrandLogo(string? brandName, string? brandLogoUrl, IFormFile? logoFile, bool resetDefault = false)
        {
            if (!IsAdminAuthorized()) return DenyOrLogin();

            try
            {
                var nameSetting = await _context.SiteSettings.FirstOrDefaultAsync(s => s.Key == "BrandName");
                if (nameSetting == null)
                {
                    nameSetting = new SiteSetting { Key = "BrandName", Value = "Đặc sản Huế", UpdatedAt = DateTime.UtcNow };
                    await _context.SiteSettings.AddAsync(nameSetting);
                }

                var logoSetting = await _context.SiteSettings.FirstOrDefaultAsync(s => s.Key == "BrandLogoUrl");
                if (logoSetting == null)
                {
                    logoSetting = new SiteSetting { Key = "BrandLogoUrl", Value = "", UpdatedAt = DateTime.UtcNow };
                    await _context.SiteSettings.AddAsync(logoSetting);
                }

                if (resetDefault)
                {
                    nameSetting.Value = "Đặc sản Huế";
                    logoSetting.Value = "";
                    nameSetting.UpdatedAt = DateTime.UtcNow;
                    logoSetting.UpdatedAt = DateTime.UtcNow;

                    await _context.SaveChangesAsync();
                    await _backupService.UploadDatabaseAsync();
                    TempData["AdminSuccess"] = "Đã khôi phục Logo & Tên thương hiệu về mặc định!";
                    return RedirectToAction(nameof(Banners));
                }

                if (!string.IsNullOrWhiteSpace(brandName))
                {
                    nameSetting.Value = brandName.Trim();
                    nameSetting.UpdatedAt = DateTime.UtcNow;
                }

                if (logoFile != null && logoFile.Length > 0)
                {
                    var uploadedUrl = await _backupService.UploadPublicImageAsync(logoFile);
                    if (!string.IsNullOrWhiteSpace(uploadedUrl))
                    {
                        logoSetting.Value = uploadedUrl;
                        logoSetting.UpdatedAt = DateTime.UtcNow;
                    }
                }
                else if (brandLogoUrl != null)
                {
                    var trimmed = brandLogoUrl.Trim();
                    if (trimmed.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["AdminError"] = "⚠️ Đường dẫn ảnh 'blob:' là liên kết tạm. Vui lòng chọn tệp ảnh Logo từ máy tính để tải lên!";
                        return RedirectToAction(nameof(Banners));
                    }
                    logoSetting.Value = string.IsNullOrEmpty(trimmed) ? "" : (NormalizeImageUrl(trimmed) ?? trimmed);
                    logoSetting.UpdatedAt = DateTime.UtcNow;
                }

                await _context.SaveChangesAsync();
                await _backupService.UploadDatabaseAsync();
                TempData["AdminSuccess"] = "Đã cập nhật Logo Thương hiệu và đồng bộ lên Supabase Storage thành công!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Admin-SiteSetting] Lỗi cập nhật Logo thương hiệu: {Message}", ex.Message);
                TempData["AdminError"] = "Lỗi khi cập nhật Logo thương hiệu: " + ex.Message;
            }

            return RedirectToAction(nameof(Banners));
        }

        // =====================================================================
        // ĐĂNG BÀI BLOG LÊN FANPAGE FACEBOOK (META GRAPH API v21.0)
        // =====================================================================

        /// <summary>
        /// Tự động soạn bài đăng và phát hành lên Fanpage Facebook qua Meta Graph API để kéo truy cập về Website.
        /// </summary>
        [HttpPost("/Admin/Blogs/PublishToFacebook")]
        public async Task<IActionResult> PublishBlogToFacebook(int id)
        {
            if (!IsAdminAuthorized()) return StatusCode(403);

            try
            {
                var post = await _context.BlogPosts.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
                if (post == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy bài viết cần đăng lên Fanpage." });
                }

                var pageId = (_configuration["Facebook:PageId"]
                           ?? _configuration["FacebookPageId"]
                           ?? Environment.GetEnvironmentVariable("Facebook__PageId")
                           ?? Environment.GetEnvironmentVariable("FacebookPageId")
                           ?? _configuration["Messenger:PageId"]
                           ?? "1524556087396978").Trim();

                var accessToken = (_configuration["Facebook:PageAccessToken"]
                                ?? _configuration["FacebookPageAccessToken"]
                                ?? Environment.GetEnvironmentVariable("Facebook__PageAccessToken")
                                ?? Environment.GetEnvironmentVariable("FacebookPageAccessToken")
                                ?? _configuration["Messenger:PageAccessToken"]
                                ?? _configuration["Messenger__PageAccessToken"]
                                ?? Environment.GetEnvironmentVariable("Messenger__PageAccessToken")
                                ?? Environment.GetEnvironmentVariable("Messenger:PageAccessToken")
                                ?? "").Trim();

                if (string.IsNullOrWhiteSpace(accessToken))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Chưa cấu hình FacebookPageAccessToken (hoặc Messenger__PageAccessToken) trong hệ thống/biến môi trường."
                    });
                }

                var articleUrl = $"https://ecommercehue.onrender.com/Blog/Detail/{post.Slug}";
                var cleanContent = (post.Content ?? string.Empty).Replace("\r\n", " ").Replace("\n", " ").Trim();
                var excerpt = cleanContent.Length > 220 ? cleanContent[..220].Trim() + "..." : cleanContent;

                var messageBuilder = new System.Text.StringBuilder();
                messageBuilder.AppendLine($"🏮 {post.Title.ToUpperInvariant()}");
                messageBuilder.AppendLine();
                if (!string.IsNullOrWhiteSpace(post.Summary))
                {
                    messageBuilder.AppendLine($"✨ {post.Summary.Trim()}");
                    messageBuilder.AppendLine();
                }
                if (!string.IsNullOrWhiteSpace(excerpt))
                {
                    messageBuilder.AppendLine(excerpt);
                    messageBuilder.AppendLine();
                }
                messageBuilder.AppendLine($"👉 Đọc bài viết chi tiết & chọn mua đặc sản Cố Đô chuẩn vị tại: {articleUrl}");
                messageBuilder.AppendLine();
                messageBuilder.Append("#DacSanHue #EcommerceHue #AmThucCoDo #QuaBieuHue");

                var coverUrl = (post.CoverImageUrl ?? string.Empty).Trim();
                bool hasPublicCoverUrl = !string.IsNullOrWhiteSpace(coverUrl)
                    && (coverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                     || coverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

                var endpoint = hasPublicCoverUrl
                    ? $"https://graph.facebook.com/v21.0/{pageId}/photos"
                    : $"https://graph.facebook.com/v21.0/{pageId}/feed";

                var payload = hasPublicCoverUrl
                    ? new Dictionary<string, string>
                    {
                        ["url"] = coverUrl,
                        ["caption"] = messageBuilder.ToString(),
                        ["access_token"] = accessToken
                    }
                    : new Dictionary<string, string>
                    {
                        ["message"] = messageBuilder.ToString(),
                        ["link"] = articleUrl,
                        ["access_token"] = accessToken
                    };

                var client = _httpClientFactory.CreateClient();
                using var formContent = new FormUrlEncodedContent(payload);

                var response = await client.PostAsync(endpoint, formContent);
                var body = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    string? fbPostId = null;
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("post_id", out var postIdProp))
                        {
                            fbPostId = postIdProp.GetString();
                        }
                        else if (doc.RootElement.TryGetProperty("id", out var idProp))
                        {
                            fbPostId = idProp.GetString();
                        }
                    }
                    catch { }

                    var fbPostUrl = !string.IsNullOrWhiteSpace(fbPostId)
                        ? $"https://www.facebook.com/{fbPostId}"
                        : "https://www.facebook.com/profile.php?id=61596753042656";

                    _logger.LogInformation("[Facebook-Publish] Đã đăng bài Blog #{BlogId} lên Fanpage {PageId}: {FbPostId}",
                        post.Id, pageId, fbPostId);

                    return Json(new
                    {
                        success = true,
                        postUrl = fbPostUrl,
                        message = $"Đã đăng bài '{post.Title}' lên Fanpage Facebook thành công!"
                    });
                }

                // Phân tích lỗi chi tiết từ Meta Graph API
                var metaError = body;
                try
                {
                    using var errDoc = System.Text.Json.JsonDocument.Parse(body);
                    if (errDoc.RootElement.TryGetProperty("error", out var errObj))
                    {
                        var errMsg = errObj.TryGetProperty("message", out var m) ? m.GetString() : body;
                        var errCode = errObj.TryGetProperty("code", out var c) ? c.ToString() : "";
                        metaError = !string.IsNullOrEmpty(errCode) ? $"(Mã lỗi Meta {errCode}) {errMsg}" : (errMsg ?? body);
                    }
                }
                catch { }

                _logger.LogWarning("[Facebook-Publish] Lỗi Meta Graph API ({Status}): {Error}", response.StatusCode, metaError);
                return Json(new
                {
                    success = false,
                    message = $"Meta Graph API từ chối đăng bài: {metaError}. (Vui lòng kiểm tra Token có quyền pages_manage_posts & pages_read_engagement chưa)."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Facebook-Publish] Ngoại lệ khi đăng bài Blog #{Id} lên Fanpage: {Message}", id, ex.Message);
                return Json(new { success = false, message = "Lỗi kết nối tới Meta Graph API: " + ex.Message });
            }
        }
    }
}

