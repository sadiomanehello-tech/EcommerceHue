using System;
using System.ComponentModel.DataAnnotations;

namespace EcommerceHue.Models;

/// <summary>
/// Thực thể Banner quảng bá động trên trang chủ (No-Code Banner Management)
/// </summary>
public sealed class Banner
{
    public int Id { get; set; }

    /// <summary>Nhãn phụ nhỏ phía trên tiêu đề (Ví dụ: '🏮 Tinh hoa ẩm thực cố đô Huế')</summary>
    [MaxLength(150)]
    public string? BadgeText { get; set; }

    /// <summary>Tiêu đề chính của Banner</summary>
    [Required(ErrorMessage = "Tiêu đề banner không được để trống.")]
    [MaxLength(250)]
    public required string Title { get; set; }

    /// <summary>Mô tả ngắn gọn, thu hút khách hàng</summary>
    [MaxLength(500)]
    public string? Subtitle { get; set; }

    /// <summary>Đường dẫn hình ảnh nền của Banner</summary>
    [Required(ErrorMessage = "Đường dẫn ảnh nền không được để trống.")]
    [MaxLength(500)]
    public required string ImageUrl { get; set; }

    /// <summary>Nhãn văn bản hiển thị trên nút bấm (Tùy chọn)</summary>
    [MaxLength(100)]
    public string? ButtonText { get; set; }

    /// <summary>
    /// Loại hành động khi khách hàng nhấp vào nút:
    /// 'NONE' - Không thực hiện hành động gì
    /// 'SCROLL_PRODUCTS' - Cuộn trang xuống danh sách sản phẩm (#san-pham)
    /// 'OPEN_AI_CHAT' - Mở khung chat Trợ lý Ẩm thực AI Cố Đô
    /// 'COPY_COUPON' - Sao chép mã voucher vào clipboard và thông báo
    /// </summary>
    [Required]
    [MaxLength(50)]
    public string ActionType { get; set; } = "NONE";

    /// <summary>Giá trị tương ứng với hành động (mã giảm giá nếu COPY_COUPON, link hoặc selector)</summary>
    [MaxLength(250)]
    public string? ActionValue { get; set; }

    /// <summary>Thứ tự hiển thị trên Carousel (số nhỏ hiển thị trước)</summary>
    public int DisplayOrder { get; set; } = 0;

    /// <summary>Trạng thái kích hoạt hiển thị trên trang chủ</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Thời điểm tạo banner</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
