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

        // 2. Lấy danh sách đánh giá khách hàng mới nhất lên đầu & tính toán điểm sao trung bình
        var reviews = await context.ProductReviews
            .AsNoTracking()
            .Where(r => r.ProductId == id)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        var reviewCount = reviews.Count;
        var averageRating = reviewCount > 0 ? Math.Round(reviews.Average(r => r.Rating), 1) : 0.0;

        ViewBag.Reviews = reviews;
        ViewBag.ReviewCount = reviewCount;
        ViewBag.AverageRating = averageRating;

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
}
