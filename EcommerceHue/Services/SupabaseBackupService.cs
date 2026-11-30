using System;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace EcommerceHue.Services
{
    /// <summary>
    /// Dịch vụ tương tác với Supabase Storage: Sao lưu cơ sở dữ liệu và lưu trữ hình ảnh công khai.
    /// Kế thừa và đồng bộ hoàn toàn với DatabaseBackupService.
    /// </summary>
    public class SupabaseBackupService : DatabaseBackupService
    {
        public SupabaseBackupService(IConfiguration configuration, IServiceProvider serviceProvider)
            : base(configuration, serviceProvider)
        {
        }
    }
}
