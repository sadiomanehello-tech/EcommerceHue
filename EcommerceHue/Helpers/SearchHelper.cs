using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EcommerceHue.Helpers;

/// <summary>
/// Tiện ích chuẩn hóa chuỗi và hỗ trợ tìm kiếm tiếng Việt thông minh (Smart Search)
/// Khắc phục hoàn toàn hạn chế của SQLite với ký tự Unicode có dấu và chữ hoa/thường.
/// </summary>
public static class SearchHelper
{
    /// <summary>
    /// Chuẩn hóa chuỗi tìm kiếm:
    /// 1. Chuyển về chữ thường (ToLowerInvariant).
    /// 2. Thay thế đ/Đ thành d.
    /// 3. Phân rã ký tự có dấu (FormD) và loại bỏ các dấu thanh (NonSpacingMark).
    /// 4. Xóa các ký tự đặc biệt thừa và chuẩn hóa khoảng trắng thành 1 dấu cách duy nhất.
    /// </summary>
    public static string NormalizeSearchText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        // 1. Chuyển về chữ thường
        var lower = input.Trim().ToLowerInvariant();

        // 2. Chuyển đổi ký tự đặc biệt tiếng Việt: đ -> d
        lower = lower.Replace("đ", "d");

        // 3. Phân tách tổ hợp dấu bằng Unicode FormD
        var normalizedString = lower.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();

        foreach (var c in normalizedString)
        {
            var unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(c);
            if (unicodeCategory != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        // 4. Trả về dạng FormC chuẩn và gom nhiều khoảng trắng liên tiếp thành 1
        var result = sb.ToString().Normalize(NormalizationForm.FormC);
        return Regex.Replace(result, @"\s+", " ").Trim();
    }

    /// <summary>
    /// Tách chuỗi tìm kiếm thành các token từ đơn đã chuẩn hóa không dấu.
    /// </summary>
    public static string[] TokenizeSearchText(string? input)
    {
        var normalized = NormalizeSearchText(input);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Array.Empty<string>();
        }

        return normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
