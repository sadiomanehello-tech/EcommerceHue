namespace EcommerceHue.Models.ViewModels;

/// <summary>
/// ViewModel cho trang chủ: hiển thị danh sách sản phẩm, thanh tìm kiếm và sidebar danh mục đặc sản Huế.
/// </summary>
public sealed class HomeIndexViewModel
{
    /// <summary>Danh sách Banner quảng bá động trên trang chủ</summary>
    public IEnumerable<Banner> Banners { get; set; } = [];

    /// <summary>Danh sách các mã giảm giá đang hoạt động để hiển thị trên Banner Khuyến mãi</summary>
    public IEnumerable<Coupon> ActiveCoupons { get; set; } = [];

    /// <summary>Danh sách sản phẩm sau khi lọc</summary>
    public IEnumerable<Product> Products { get; set; } = [];

    /// <summary>Toàn bộ danh mục để hiển thị Sidebar bên trái</summary>
    public IEnumerable<Category> Categories { get; set; } = [];

    /// <summary>Số lượng sản phẩm theo từng danh mục (Key: CategoryId, Value: Count)</summary>
    public Dictionary<int, int> CategoryProductCounts { get; set; } = [];

    /// <summary>Ảnh đại diện cho từng danh mục (ưu tiên Category.ImageUrl, fallback ảnh sản phẩm đầu tiên)</summary>
    public Dictionary<int, string> CategoryImages { get; set; } = [];

    /// <summary>Ảnh đại diện cho mục Tất cả đặc sản (lấy từ Banner đầu tiên đang hoạt động)</summary>
    public string AllProductsImageUrl { get; set; } = "https://images.unsplash.com/photo-1582878826629-29b7ad1cdc43?w=600&h=600&fit=crop&q=80";

    /// <summary>Từ khóa tìm kiếm hiện tại</summary>
    public string? SearchString { get; set; }

    /// <summary>Id danh mục đang chọn để lọc (nếu có)</summary>
    public int? SelectedCategoryId { get; set; }

    /// <summary>Tên danh mục đang chọn (nếu có)</summary>
    public string? SelectedCategoryName { get; set; }

    /// <summary>Tổng số lượng sản phẩm toàn bộ hệ thống</summary>
    public int TotalAllProductsCount { get; set; }

    /// <summary>3 sản phẩm thuộc Bộ sưu tập Quà biếu / Combo cao cấp</summary>
    public IEnumerable<Product> GiftProducts { get; set; } = [];

    /// <summary>Id danh mục Quà biếu (nếu có) để dẫn link Xem tất cả quà biếu</summary>
    public int? GiftCategoryId { get; set; }

    /// <summary>3 bài viết Blog mới nhất / nổi bật nhất từ bảng BlogPosts</summary>
    public IEnumerable<BlogPost> LatestBlogs { get; set; } = [];
}
