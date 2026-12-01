namespace EcommerceHue.Models.ViewModels;

/// <summary>
/// ViewModel cho trang Sản phẩm chuyên biệt (/Home/Products): hỗ trợ lọc danh mục, khoảng giá, từ khóa và sắp xếp.
/// </summary>
public sealed class ProductsPageViewModel
{
    /// <summary>Danh sách sản phẩm sau khi áp dụng bộ lọc và sắp xếp</summary>
    public IEnumerable<Product> Products { get; set; } = [];

    /// <summary>Danh sách danh mục đặc sản đang hoạt động (IsActive == true)</summary>
    public IEnumerable<Category> Categories { get; set; } = [];

    /// <summary>Số lượng sản phẩm theo từng danh mục</summary>
    public Dictionary<int, int> CategoryProductCounts { get; set; } = [];

    /// <summary>Ảnh đại diện cho từng danh mục (ưu tiên Category.ImageUrl, dự phòng ảnh sản phẩm đầu tiên)</summary>
    public Dictionary<int, string> CategoryImages { get; set; } = [];

    /// <summary>Ảnh đại diện riêng cho mục 'Tất cả sản phẩm' (lấy từ Banner đầu tiên đang hoạt động)</summary>
    public string AllProductsImageUrl { get; set; } = "https://images.unsplash.com/photo-1582878826629-29b7ad1cdc43?w=600&h=600&fit=crop&q=80";

    /// <summary>Tổng số sản phẩm đang kinh doanh</summary>
    public int TotalAllProductsCount { get; set; }

    /// <summary>Từ khóa tìm kiếm</summary>
    public string? SearchString { get; set; }

    /// <summary>Id danh mục đang chọn</summary>
    public int? SelectedCategoryId { get; set; }

    /// <summary>Tên danh mục đang chọn</summary>
    public string? SelectedCategoryName { get; set; }

    /// <summary>Khoảng giá đang chọn: all, under50, 50to150, 150to300, over300</summary>
    public string PriceRange { get; set; } = "all";

    /// <summary>Chỉ hiển thị sản phẩm đang giảm giá</summary>
    public bool OnlyDiscounted { get; set; }

    /// <summary>Tiêu chí sắp xếp: newest, price_asc, price_desc</summary>
    public string SortOrder { get; set; } = "newest";
}
