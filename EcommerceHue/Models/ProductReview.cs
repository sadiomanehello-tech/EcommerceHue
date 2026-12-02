using System.ComponentModel.DataAnnotations;

namespace EcommerceHue.Models;

/// <summary>
/// Đánh giá & phản hồi của khách hàng cho từng sản phẩm đặc sản Huế.
/// </summary>
public class ProductReview
{
    public int Id { get; set; }

    [Required]
    public int ProductId { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập tên của bạn.")]
    [StringLength(100, ErrorMessage = "Tên không vượt quá 100 ký tự.")]
    public string UserName { get; set; } = string.Empty;

    [Range(1, 5, ErrorMessage = "Điểm đánh giá từ 1 đến 5 sao.")]
    public int Rating { get; set; } = 5;

    [Required(ErrorMessage = "Vui lòng nhập nội dung nhận xét.")]
    [StringLength(1000, ErrorMessage = "Nhận xét tối đa 1000 ký tự.")]
    public string Comment { get; set; } = string.Empty;

    [StringLength(500)]
    public string? ImageUrl { get; set; }

    public int? ParentReviewId { get; set; }

    public bool IsAdminReply { get; set; } = false;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Product? Product { get; set; }
}
