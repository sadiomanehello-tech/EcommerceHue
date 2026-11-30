using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using EcommerceHue.Data;
using EcommerceHue.Helpers;
using EcommerceHue.Models;
using EcommerceHue.Models.ViewModels;
using EcommerceHue.Services;

namespace EcommerceHue.Controllers;

public class HomeController(
    EcommerceContext context,
    IOrderExpirationService orderExpirationService,
    AiAssistantService aiAssistantService) : Controller
{
    // =========================================================================
    // API CHAT TRỢ LÝ ẨM THỰC CỐ ĐÔ (TÍCH HỢP GEMINI API & DỮ LIỆU SQLITE)
    // =========================================================================

    /// <summary>
    /// API xử lý câu hỏi từ khung chat 'Trợ Lý Ẩm Thực Cố Đô' trên Website (hỗ trợ lịch sử hội thoại)
    /// </summary>
    [HttpPost("/api/chat")]
    [HttpPost("/Home/Chat")]
    public async Task<IActionResult> Chat([FromBody] ChatRequest? request)
    {
        var userMessage = request?.Message ?? string.Empty;
        var reply = await aiAssistantService.GetSmartReplyAsync(userMessage, request?.History);
        return Json(new { success = true, reply });
    }
    // =========================================================================
    // Action: Trang chủ – danh sách đặc sản Huế có tìm kiếm & lọc danh mục
    // =========================================================================

    /// <summary>
    /// Truy vấn danh mục và sản phẩm đặc sản Huế theo từ khóa tìm kiếm và ID danh mục.
    /// Dùng AsNoTracking để tối ưu hiệu năng đọc dữ liệu.
    /// </summary>
    /// <param name="searchString">Từ khóa tìm kiếm theo tên hoặc mô tả sản phẩm</param>
    /// <param name="categoryId">ID danh mục được chọn từ Sidebar để lọc</param>
    public async Task<IActionResult> Index(string? searchString, int? categoryId)
    {
        // 0. Tự động kiểm tra & giải phóng tồn kho cho các đơn hàng quá hạn thanh toán 15 phút
        try
        {
            await orderExpirationService.ReleaseExpiredOrdersAsync();
        }
        catch
        {
            // Bỏ qua lỗi ngắt mạch để không ảnh hưởng đến trải nghiệm tải trang chủ của khách hàng
        }

        // 1. Lấy toàn bộ danh mục đang hoạt động để hiển thị Sidebar bên trái
        var categories = await context.Categories
            .AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.DisplayOrder)
            .ThenBy(c => c.Id)
            .ToListAsync();

        // 1.1. Lấy danh sách Banner quảng bá động đang kích hoạt trên trang chủ
        var banners = await context.Banners
            .AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.DisplayOrder)
            .ThenBy(b => b.Id)
            .ToListAsync();

        // 1.2. Lấy danh sách các mã giảm giá đang kích hoạt, còn hạn sử dụng và còn lượt dùng
        var nowUtc = DateTime.UtcNow;
        var activeCoupons = await context.Coupons
            .AsNoTracking()
            .Where(c => c.IsActive && c.EndDate >= nowUtc && (c.UsageLimit <= 0 || c.UsedCount < c.UsageLimit))
            .OrderByDescending(c => c.DiscountPercentage)
            .ThenBy(c => c.Id)
            .ToListAsync();

        // 2. Thống kê số lượng sản phẩm theo từng danh mục đang kích hoạt
        var categoryCounts = await context.Products
            .AsNoTracking()
            .Where(p => p.IsAvailable && (p.Category == null || p.Category.IsActive))
            .GroupBy(p => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CategoryId, x => x.Count);

        var totalAllCount = await context.Products
            .AsNoTracking()
            .CountAsync(p => p.IsAvailable && (p.Category == null || p.Category.IsActive));

        // 3. Khởi tạo truy vấn lọc sản phẩm (chỉ hiển thị sản phẩm thuộc danh mục đang hoạt động)
        var query = context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Where(p => p.IsAvailable && (p.Category == null || p.Category.IsActive));

        // Lọc theo ID danh mục nếu người dùng chọn trên Sidebar
        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(p => p.CategoryId == categoryId.Value);
        }

        // Tải toàn bộ sản phẩm thỏa mãn điều kiện danh mục lên bộ nhớ (In-memory)
        // để áp dụng thuật toán Smart Search tiếng Việt chuẩn hóa không dấu (vượt qua giới hạn SQLite Unicode)
        var allCandidateProducts = await query.ToListAsync();

        List<Product> products;

        if (!string.IsNullOrWhiteSpace(searchString))
        {
            var cleanQuery = searchString.Trim();
            var normalizedQuery = SearchHelper.NormalizeSearchText(cleanQuery);
            var queryTokens = SearchHelper.TokenizeSearchText(cleanQuery);

            if (queryTokens.Length > 0)
            {
                // Lọc sản phẩm: chuỗi gộp (Tên + Danh mục + Mô tả) chuẩn hóa phải chứa TẤT CẢ các từ khóa người dùng nhập
                // Đồng thời tính điểm xếp hạng theo độ ưu tiên:
                // 1. Khớp chính xác cụm từ trong Tên sản phẩm (Score: 100)
                // 2. Chứa tất cả từ khóa trong Tên sản phẩm (Score: 50)
                // 3. Khớp cụm từ trong Tên danh mục (Score: 30)
                // 4. Khớp các từ đơn trong Tên danh mục/Mô tả (Score: 10)
                var matchedProductsWithScore = allCandidateProducts
                    .Select(p =>
                    {
                        var normName = SearchHelper.NormalizeSearchText(p.Name);
                        var normCat = SearchHelper.NormalizeSearchText(p.Category?.Name);
                        var normDesc = SearchHelper.NormalizeSearchText(p.Description);
                        var combined = $"{normName} {normCat} {normDesc}";

                        // Kiểm tra chứa TẤT CẢ tokens
                        bool isMatchAllTokens = queryTokens.All(token => combined.Contains(token));
                        if (!isMatchAllTokens)
                        {
                            return new { Product = p, IsMatch = false, Score = 0 };
                        }

                        int score = 0;

                        // Ưu tiên 1: Khớp chính xác cụm từ hoàn chỉnh trong Tên sản phẩm
                        if (!string.IsNullOrEmpty(normalizedQuery) && normName.Contains(normalizedQuery))
                        {
                            score += 100;
                            if (normName.StartsWith(normalizedQuery))
                            {
                                score += 20; // Thưởng điểm nếu bắt đầu bằng cụm từ tìm kiếm
                            }
                        }
                        // Ưu tiên 2: Tất cả tokens đều xuất hiện trong Tên sản phẩm
                        else if (queryTokens.All(token => normName.Contains(token)))
                        {
                            score += 50;
                        }

                        // Ưu tiên 3: Khớp trong Danh mục
                        if (!string.IsNullOrEmpty(normalizedQuery) && normCat.Contains(normalizedQuery))
                        {
                            score += 30;
                        }
                        else if (queryTokens.All(token => normCat.Contains(token)))
                        {
                            score += 20;
                        }

                        // Ưu tiên 4: Khớp trong Mô tả
                        if (!string.IsNullOrEmpty(normalizedQuery) && normDesc.Contains(normalizedQuery))
                        {
                            score += 10;
                        }

                        return new { Product = p, IsMatch = true, Score = score };
                    })
                    .Where(x => x.IsMatch)
                    .OrderByDescending(x => x.Score)
                    .ThenBy(x => x.Product.Category?.DisplayOrder ?? 99)
                    .ThenBy(x => x.Product.Name)
                    .Select(x => x.Product)
                    .ToList();

                products = matchedProductsWithScore;
            }
            else
            {
                products = allCandidateProducts
                    .OrderBy(p => p.Category?.DisplayOrder ?? 99)
                    .ThenBy(p => p.Name)
                    .ToList();
            }
        }
        else
        {
            products = allCandidateProducts
                .OrderBy(p => p.Category?.DisplayOrder ?? 99)
                .ThenBy(p => p.Name)
                .ToList();
        }

        // 4. Thiết lập giá gốc khuyến mãi mẫu (OriginalPrice) cho một số sản phẩm
        // để kích hoạt hiển thị gạch ngang giá gốc kèm giá mới màu đỏ
        foreach (var product in products)
        {
            if (!product.OriginalPrice.HasValue && product.Id % 2 != 0)
            {
                // Làm tròn lên hàng nghìn (ví dụ giá 45k -> giá gốc 55k)
                product.OriginalPrice = Math.Round((product.Price * 1.25m) / 1000m) * 1000m;
            }
        }

        // Tên danh mục đang chọn (nếu có)
        var selectedCategoryName = categoryId.HasValue && categoryId.Value > 0
            ? categories.FirstOrDefault(c => c.Id == categoryId.Value)?.Name
            : null;

        var viewModel = new HomeIndexViewModel
        {
            Banners                = banners,
            ActiveCoupons          = activeCoupons,
            Products               = products,
            Categories             = categories,
            CategoryProductCounts  = categoryCounts,
            SearchString           = searchString?.Trim(),
            SelectedCategoryId     = categoryId,
            SelectedCategoryName   = selectedCategoryName,
            TotalAllProductsCount  = totalAllCount
        };

        return View(viewModel);
    }

    public IActionResult Privacy()
    {
        return View();
    }

    // =========================================================================
    // HƯỚNG DẪN & CHÍNH SÁCH (CÁC TRANG TĨNH CHÂN TRANG)
    // =========================================================================

    /// <summary>
    /// Hướng dẫn quy trình đặt mua đặc sản Huế trực tuyến.
    /// </summary>
    [HttpGet]
    public IActionResult HuongDanDatHang()
    {
        return View();
    }

    /// <summary>
    /// Hướng dẫn các hình thức thanh toán: cổng VnPay và COD khi nhận hàng.
    /// </summary>
    [HttpGet]
    public IActionResult HuongDanThanhToan()
    {
        return View();
    }

    /// <summary>
    /// Chính sách bảo mật thông tin cá nhân và giao dịch của khách hàng.
    /// </summary>
    [HttpGet]
    public IActionResult ChinhSachBaoMat()
    {
        return View();
    }

    /// <summary>
    /// Chính sách và quy định đổi trả, hoàn tiền đối với các mặt hàng đặc sản, thực phẩm Huế.
    /// </summary>
    [HttpGet]
    public IActionResult ChinhSachDoiTra()
    {
        return View();
    }

    // =========================================================================
    // NEWSLETTER: Đăng ký nhận bản tin ẩm thực & ưu đãi – POST /Home/RegisterNewsletter
    // =========================================================================

    /// <summary>
    /// Tiếp nhận email đăng ký nhận bản tin khuyến mãi & tin tức đặc sản Huế qua AJAX.
    /// Kiểm tra định dạng hợp lệ (validation) và trả về thông báo JSON.
    /// </summary>
    /// <param name="email">Địa chỉ email người dùng nhập</param>
    [HttpPost]
    public IActionResult RegisterNewsletter(string email)
    {
        // 1. Kiểm tra chuỗi email có trống hay không
        if (string.IsNullOrWhiteSpace(email))
        {
            return Json(new { success = false, message = "Vui lòng nhập địa chỉ email của bạn." });
        }

        var trimmedEmail = email.Trim();

        // 2. Kiểm tra định dạng email hợp lệ
        var emailChecker = new System.ComponentModel.DataAnnotations.EmailAddressAttribute();
        if (!emailChecker.IsValid(trimmedEmail) || !trimmedEmail.Contains('@') || !trimmedEmail.Contains('.'))
        {
            return Json(new { success = false, message = "Địa chỉ email không đúng định dạng. Vui lòng kiểm tra lại." });
        }

        // 3. Trả về kết quả JSON thành công
        return Json(new
        {
            success = true,
            message = "Đăng ký nhận ưu đãi giảm 10% thành công! Vui lòng kiểm tra hộp thư Email của bạn."
        });
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}

/// <summary>
/// Dữ liệu đầu vào cho API chat Trợ lý Ẩm thực Cố Đô
/// </summary>
public class ChatRequest
{
    public string? Message { get; set; }
    public List<ChatMessageItem>? History { get; set; }
}

