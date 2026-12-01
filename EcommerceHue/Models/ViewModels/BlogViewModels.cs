namespace EcommerceHue.Models.ViewModels;

/// <summary>
/// ViewModel cho trang danh sách Blog công khai (/Blog).
/// </summary>
public sealed class BlogIndexViewModel
{
    public IEnumerable<BlogPost> FeaturedPosts { get; set; } = [];
    public IEnumerable<BlogPost> RegularPosts { get; set; } = [];
    public IEnumerable<string> Categories { get; set; } = [];
    public string? SelectedCategory { get; set; }
    public string? SearchQuery { get; set; }
    public int TotalCount { get; set; }
}

/// <summary>
/// ViewModel cho trang chi tiết bài viết Blog (/Blog/Detail/{slug}).
/// </summary>
public sealed class BlogDetailViewModel
{
    public BlogPost Post { get; set; } = null!;
    public IEnumerable<BlogPost> RelatedPosts { get; set; } = [];
    public IEnumerable<Product> SuggestedProducts { get; set; } = [];
}
