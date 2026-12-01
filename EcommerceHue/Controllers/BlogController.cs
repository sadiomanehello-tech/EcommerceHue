using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using EcommerceHue.Data;
using EcommerceHue.Helpers;
using EcommerceHue.Models.ViewModels;

namespace EcommerceHue.Controllers;

/// <summary>
/// Quản lý luồng hiển thị Blog & Cẩm nang ẩm thực cố đô Huế kết nối dữ liệu động từ bảng BlogPosts.
/// </summary>
public class BlogController(EcommerceContext context, ILogger<BlogController> logger) : Controller
{
    private static readonly string[] DefaultCategories =
    [
        "Văn hóa & Ẩm thực Huế",
        "Cẩm nang quà biếu",
        "Bí quyết thưởng thức",
        "Tin tức cửa hàng"
    ];

    // =========================================================================
    // DANH SÁCH BÀI VIẾT – GET /Blog hoặc GET /Blog/Index
    // =========================================================================

    /// <summary>
    /// Hiển thị danh sách các bài viết đã xuất bản từ bảng BlogPosts, hỗ trợ lọc chủ đề và tìm kiếm.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index(string? category, string? search)
    {
        var query = context.BlogPosts
            .AsNoTracking()
            .Where(b => b.IsPublished);

        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category.Trim(), "Tất cả", StringComparison.OrdinalIgnoreCase))
        {
            var cleanCategory = category.Trim();
            query = query.Where(b => b.Category == cleanCategory);
        }

        var posts = await query
            .OrderByDescending(b => b.IsFeatured)
            .ThenByDescending(b => b.CreatedAt)
            .ToListAsync();

        // Lọc từ khóa hỗ trợ tiếng Việt có dấu & không dấu
        if (!string.IsNullOrWhiteSpace(search))
        {
            var cleanSearch = search.Trim();
            var tokens = SearchHelper.TokenizeSearchText(cleanSearch);
            if (tokens.Length > 0)
            {
                posts = posts
                    .Where(b =>
                    {
                        var combined = $"{SearchHelper.NormalizeSearchText(b.Title)} {SearchHelper.NormalizeSearchText(b.Summary)} {SearchHelper.NormalizeSearchText(b.Category)} {SearchHelper.NormalizeSearchText(b.Content)}";
                        return tokens.All(t => combined.Contains(t));
                    })
                    .ToList();
            }
        }

        // Tổng hợp danh sách chủ đề từ dữ liệu thực tế + mặc định
        var dbCategories = await context.BlogPosts
            .AsNoTracking()
            .Where(b => b.IsPublished && !string.IsNullOrEmpty(b.Category))
            .Select(b => b.Category)
            .Distinct()
            .ToListAsync();

        var allCategories = DefaultCategories
            .Concat(dbCategories)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var viewModel = new BlogIndexViewModel
        {
            FeaturedPosts = posts.Where(b => b.IsFeatured).ToList(),
            RegularPosts = posts.Where(b => !b.IsFeatured).ToList(),
            Categories = allCategories,
            SelectedCategory = string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            SearchQuery = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            TotalCount = posts.Count
        };

        return View(viewModel);
    }

    // =========================================================================
    // CHI TIẾT BÀI VIẾT – GET /Blog/Detail/{id} hoặc GET /blog/{id}
    // =========================================================================

    /// <summary>
    /// Hiển thị chi tiết bài viết (hỗ trợ cả Slug lẫn Id), tăng ViewCount và gợi ý 3 bài liên quan + 4 sản phẩm đặc sản Huế.
    /// </summary>
    [HttpGet("/Blog/Detail/{id}")]
    [HttpGet("/blog/{id}")]
    public async Task<IActionResult> Detail(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return RedirectToAction(nameof(Index));

        var trimmed = id.Trim();
        var normalizedSlug = trimmed.ToLowerInvariant();

        Models.BlogPost? post;
        if (int.TryParse(trimmed, out var numericId))
        {
            post = await context.BlogPosts
                .FirstOrDefaultAsync(b => b.IsPublished && (b.Id == numericId || b.Slug == normalizedSlug));
        }
        else
        {
            post = await context.BlogPosts
                .FirstOrDefaultAsync(b => b.IsPublished && b.Slug == normalizedSlug);
        }

        if (post is null)
        {
            logger.LogWarning("[Blog] Không tìm thấy bài viết với tham số: '{Id}'", id);
            return NotFound();
        }

        // Tăng lượt xem thực tế mỗi khi có người đọc
        try
        {
            post.ViewCount += 1;
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Blog] Không thể cập nhật ViewCount cho bài viết #{Id}: {Message}", post.Id, ex.Message);
        }

        // Lấy 3 bài viết liên quan (ưu tiên cùng chủ đề, sau đó mới nhất)
        var relatedPosts = await context.BlogPosts
            .AsNoTracking()
            .Where(b => b.IsPublished && b.Id != post.Id)
            .OrderByDescending(b => b.Category == post.Category)
            .ThenByDescending(b => b.CreatedAt)
            .Take(3)
            .ToListAsync();

        // Lấy 4 sản phẩm đặc sản Huế nổi bật đang kinh doanh để gợi ý mua sắm ngay dưới bài viết
        var suggestedProducts = await context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Where(p => p.IsAvailable && p.StockQuantity > 0 && (p.Category == null || p.Category.IsActive))
            .OrderByDescending(p => p.StockQuantity)
            .ThenByDescending(p => p.Id)
            .Take(4)
            .ToListAsync();

        foreach (var product in suggestedProducts)
        {
            if (!product.OriginalPrice.HasValue && product.Id % 2 != 0)
            {
                product.OriginalPrice = Math.Round((product.Price * 1.25m) / 1000m) * 1000m;
            }
        }

        var viewModel = new BlogDetailViewModel
        {
            Post = post,
            RelatedPosts = relatedPosts,
            SuggestedProducts = suggestedProducts
        };

        return View("Detail", viewModel);
    }
}
