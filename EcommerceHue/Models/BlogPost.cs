using System.ComponentModel.DataAnnotations;

namespace EcommerceHue.Models;

/// <summary>
/// Bài viết Blog / Cẩm nang văn hóa & ẩm thực cố đô Huế (Quản trị No-Code).
/// </summary>
public class BlogPost
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập tiêu đề bài viết.")]
    [StringLength(250)]
    public string Title { get; set; } = string.Empty;

    [StringLength(300)]
    public string Slug { get; set; } = string.Empty;

    [StringLength(120)]
    public string Category { get; set; } = "Văn hóa & Ẩm thực Huế";

    [StringLength(600)]
    public string Summary { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    [StringLength(500)]
    public string CoverImageUrl { get; set; } = string.Empty;

    [StringLength(120)]
    public string Author { get; set; } = "Ban biên tập EcommerceHue";

    public bool IsFeatured { get; set; } = false;

    public bool IsPublished { get; set; } = true;

    public int ViewCount { get; set; } = 0;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }
}
