using System.ComponentModel.DataAnnotations;

namespace EcommerceHue.Models.ViewModels;

/// <summary>
/// ViewModel cho biểu mẫu Liên hệ & Yêu cầu tư vấn quà biếu số lượng lớn (/Home/Contact).
/// </summary>
public sealed class ContactViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập họ và tên của bạn.")]
    [StringLength(100, ErrorMessage = "Họ tên không vượt quá 100 ký tự.")]
    [Display(Name = "Họ và tên")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập số điện thoại liên hệ.")]
    [StringLength(20, ErrorMessage = "Số điện thoại không hợp lệ.")]
    [Display(Name = "Số điện thoại")]
    public string Phone { get; set; } = string.Empty;

    [EmailAddress(ErrorMessage = "Địa chỉ email không đúng định dạng.")]
    [StringLength(120, ErrorMessage = "Email không vượt quá 120 ký tự.")]
    [Display(Name = "Email (tùy chọn)")]
    public string? Email { get; set; }

    [Required(ErrorMessage = "Vui lòng chọn nhu cầu tư vấn.")]
    [StringLength(150)]
    [Display(Name = "Nhu cầu / Chủ đề")]
    public string Subject { get; set; } = "Tư vấn quà biếu đặc sản Huế số lượng lớn";

    [Required(ErrorMessage = "Vui lòng nhập nội dung lời nhắn.")]
    [StringLength(2000, ErrorMessage = "Nội dung tối đa 2000 ký tự.")]
    [Display(Name = "Nội dung lời nhắn")]
    public string Message { get; set; } = string.Empty;
}
