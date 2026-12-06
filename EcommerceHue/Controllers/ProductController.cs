using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using EcommerceHue.Data;
using EcommerceHue.Models;
using EcommerceHue.Services;

namespace EcommerceHue.Controllers;

/// <summary>
/// Controller hiển thị chi tiết sản phẩm, đánh giá khách hàng và các thông tin chuẩn hóa theo quy chuẩn EcommerceHue.
/// </summary>
public class ProductController(
    EcommerceContext context,
    ILogger<ProductController> logger,
    DatabaseBackupService backupService) : Controller
{
    /// <summary>
    /// Kiểm tra tài khoản hiện tại đã đăng nhập và có ít nhất 1 đơn hàng hợp lệ đã mua sản phẩm này hay chưa.
    /// </summary>
    private async Task<bool> HasPurchasedProductAsync(int productId)
    {
        if (User.Identity?.IsAuthenticated != true)
            return false;

        var email = User.FindFirstValue(ClaimTypes.Email)?.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            var idStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(idStr, out var customerId))
            {
                email = await context.Customers
                    .AsNoTracking()
                    .Where(c => c.Id == customerId)
                    .Select(c => c.Email)
                    .FirstOrDefaultAsync();
            }
        }

        if (string.IsNullOrWhiteSpace(email))
            return false;

        var normalizedEmail = email.Trim().ToLowerInvariant();

        return await context.Orders
            .AsNoTracking()
            .AnyAsync(o =>
                o.CustomerEmail.ToLower() == normalizedEmail &&
                (o.Status == OrderStatus.Paid ||
                 o.Status == OrderStatus.Confirmed ||
                 o.Status == OrderStatus.Shipping ||
                 o.Status == OrderStatus.Delivered) &&
                o.OrderDetails.Any(od => od.ProductId == productId));
    }
    // =========================================================================
    // ACTION: Chi tiết sản phẩm – GET /Product/Detail/{id} hoặc GET /Product/{id}
    // =========================================================================

    /// <summary>
    /// Hiển thị trang chi tiết sản phẩm theo Id: thông tin thương mại, mã SKU/Barcode,
    /// đánh giá khách hàng và 4 Tab thông tin mở rộng.
    /// </summary>
    /// <param name="id">Mã định danh sản phẩm</param>
    [HttpGet]
    [Route("Product/Detail/{id:int}")]
    [Route("Product/{id:int}")]
    public async Task<IActionResult> Detail(int id)
    {
        // 1. Truy vấn sản phẩm theo Id và include thông tin Category
        var product = await context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .FirstOrDefaultAsync(p => p.Id == id && p.IsAvailable);

        if (product == null)
        {
            logger.LogWarning("[ProductDetail] Không tìm thấy sản phẩm với Id = {ProductId}", id);
            return NotFound();
        }

        // 2. Lấy toàn bộ đánh giá: tách đánh giá gốc (ParentReviewId == null) và câu trả lời con
        var allReviews = await context.ProductReviews
            .AsNoTracking()
            .Where(r => r.ProductId == id)
            .ToListAsync();

        var rootReviews = allReviews
            .Where(r => r.ParentReviewId == null)
            .OrderByDescending(r => r.CreatedAt)
            .ToList();

        var repliesByParentId = allReviews
            .Where(r => r.ParentReviewId.HasValue)
            .OrderBy(r => r.CreatedAt)
            .GroupBy(r => r.ParentReviewId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var reviewCount = rootReviews.Count;
        var averageRating = reviewCount > 0 ? Math.Round(rootReviews.Average(r => r.Rating), 1) : 0.0;

        ViewBag.Reviews = rootReviews;
        ViewBag.RepliesByParentId = repliesByParentId;
        ViewBag.ReviewCount = reviewCount;
        ViewBag.AverageRating = averageRating;
        ViewBag.CanReview = await HasPurchasedProductAsync(id);
        ViewBag.CurrentUserFullName = User.FindFirst("FullName")?.Value ?? User.Identity?.Name ?? "";

        // 3. Lấy danh sách sản phẩm liên quan cùng danh mục để hiển thị ở cuối trang
        var relatedProducts = await context.Products
            .AsNoTracking()
            .Where(p => p.CategoryId == product.CategoryId && p.Id != product.Id && p.IsAvailable)
            .Take(4)
            .ToListAsync();

        ViewBag.RelatedProducts = relatedProducts;

        return View(product);
    }

    /// <summary>
    /// Alias hỗ trợ endpoint /Product/Details/{id} theo chuẩn ASP.NET Core mặc định.
    /// </summary>
    [HttpGet]
    [Route("Product/Details/{id:int}")]
    public Task<IActionResult> Details(int id) => Detail(id);

    // =========================================================================
    // ACTION: Gửi đánh giá sản phẩm – POST /Product/AddReview
    // =========================================================================

    /// <summary>
    /// Tiếp nhận đánh giá mới của khách hàng (kèm ảnh thực tế nếu có), lưu vào SQLite và tự động sao lưu lên Supabase Storage.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Product/AddReview")]
    public async Task<IActionResult> AddReview(int productId, string userName, int rating, string comment, IFormFile? reviewImageFile)
    {
        if (productId <= 0)
            return RedirectToAction("Index", "Home");

        if (!await HasPurchasedProductAsync(productId))
        {
            TempData["ReviewError"] = "Chỉ khách hàng đã đăng nhập và từng mua sản phẩm này mới có thể gửi đánh giá.";
            return Redirect($"/Product/Detail/{productId}#reviews-section");
        }

        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(comment))
        {
            TempData["ReviewError"] = "Vui lòng nhập đầy đủ Tên của bạn và Nội dung nhận xét.";
            return Redirect($"/Product/Detail/{productId}#reviews-section");
        }

        var clampedRating = Math.Clamp(rating, 1, 5);

        try
        {
            var exists = await context.Products.AnyAsync(p => p.Id == productId && p.IsAvailable);
            if (!exists)
            {
                return NotFound();
            }

            string? uploadedImageUrl = null;
            if (reviewImageFile != null && reviewImageFile.Length > 0)
            {
                uploadedImageUrl = await backupService.UploadPublicImageAsync(reviewImageFile);
            }

            var review = new ProductReview
            {
                ProductId = productId,
                UserName = userName.Trim(),
                Rating = clampedRating,
                Comment = comment.Trim(),
                ImageUrl = uploadedImageUrl,
                CreatedAt = DateTime.UtcNow
            };

            await context.ProductReviews.AddAsync(review);
            await context.SaveChangesAsync();
            await backupService.UploadDatabaseAsync();

            logger.LogInformation("[ProductReview] Đã thêm đánh giá {Rating} sao cho sản phẩm #{ProductId} từ '{UserName}'",
                clampedRating, productId, review.UserName);

            TempData["ReviewSuccess"] = "Cảm ơn bạn đã gửi đánh giá! Phản hồi của bạn đã được ghi nhận.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[ProductReview] Lỗi khi lưu đánh giá sản phẩm #{ProductId}: {Message}", productId, ex.Message);
            TempData["ReviewError"] = "Không thể gửi đánh giá lúc này. Vui lòng thử lại sau.";
        }

        return Redirect($"/Product/Detail/{productId}#reviews-section");
    }

    // =========================================================================
    // ACTION: Trả lời bình luận đánh giá – POST /Product/ReplyReview
    // =========================================================================

    /// <summary>
    /// Tiếp nhận phản hồi dưới mỗi bình luận đánh giá (giữa Cửa hàng và Khách hàng), lưu SQLite và đồng bộ Supabase Storage.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Product/ReplyReview")]
    public async Task<IActionResult> ReplyReview(int productId, int parentReviewId, string? userName, string comment)
    {
        if (productId <= 0 || parentReviewId <= 0)
            return RedirectToAction("Index", "Home");

        bool isAdmin = User.IsInRole("Admin") || HttpContext.Session.GetString("IsAdmin") == "true";
        if (User.Identity?.IsAuthenticated != true && !isAdmin)
        {
            TempData["ReviewError"] = "Vui lòng đăng nhập để gửi phản hồi bình luận.";
            return Redirect($"/Product/Detail/{productId}#reviews-section");
        }

        var resolvedName = string.IsNullOrWhiteSpace(userName)
            ? (isAdmin ? "Đặc Sản Cố Đô (Quản trị viên)" : (User.FindFirst("FullName")?.Value ?? User.Identity?.Name ?? string.Empty))
            : userName.Trim();

        if (string.IsNullOrWhiteSpace(resolvedName) || string.IsNullOrWhiteSpace(comment))
        {
            TempData["ReviewError"] = "Vui lòng nhập đầy đủ Tên và Nội dung phản hồi.";
            return Redirect($"/Product/Detail/{productId}#reviews-section");
        }

        try
        {
            var parentExists = await context.ProductReviews
                .AnyAsync(r => r.Id == parentReviewId && r.ProductId == productId && r.ParentReviewId == null);

            if (!parentExists)
            {
                TempData["ReviewError"] = "Không tìm thấy bình luận gốc để trả lời.";
                return Redirect($"/Product/Detail/{productId}#reviews-section");
            }

            var reply = new ProductReview
            {
                ProductId = productId,
                ParentReviewId = parentReviewId,
                UserName = resolvedName,
                Rating = 5,
                Comment = comment.Trim(),
                IsAdminReply = isAdmin,
                CreatedAt = DateTime.UtcNow
            };

            await context.ProductReviews.AddAsync(reply);
            await context.SaveChangesAsync();
            await backupService.UploadDatabaseAsync();

            logger.LogInformation("[ProductReview-Reply] Đã thêm phản hồi cho Review #{ParentId} (IsAdmin={IsAdmin}) từ '{UserName}'",
                parentReviewId, isAdmin, resolvedName);

            TempData["ReviewSuccess"] = "Đã gửi phản hồi bình luận thành công!";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[ProductReview-Reply] Lỗi khi gửi phản hồi cho Review #{ParentId}: {Message}", parentReviewId, ex.Message);
            TempData["ReviewError"] = "Không thể gửi phản hồi lúc này. Vui lòng thử lại sau.";
        }

        return Redirect($"/Product/Detail/{productId}#reviews-section");
    }
}
