using EcommerceHue.Models;
using EcommerceHue.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EcommerceHue.Data;

/// <summary>
/// Cơ chế tự động nạp dữ liệu mẫu ban đầu (Seed Data Automation) cho SQLite và môi trường Cloud.
/// Tự động sinh danh mục, 6 sản phẩm đặc sản Huế và 2 tài khoản quản trị/khách hàng.
/// </summary>
public static class SeedData
{
    private static readonly Dictionary<string, string> ProductImages = new()
    {
        ["me-xung-thien-huong"]          = "https://images.unsplash.com/photo-1594100889583-a421e2b8265c?w=400&h=300&fit=crop&q=80",
        ["me-xung-lac-phu-huong"]        = "https://images.unsplash.com/photo-1772984960196-b387b4f2f524?w=400&h=300&fit=crop&q=80",
        ["tom-chua-trong-duc"]           = "https://plus.unsplash.com/premium_photo-1709146097755-f5f9ba107de8?w=400&h=300&fit=crop&q=80",
        ["tom-chua-ba-dang-500g"]        = "https://upload.wikimedia.org/wikipedia/commons/c/c0/Mam_tom_chua_di_Can.jpg",
        ["tra-cung-dinh-hue-100g"]       = "https://images.unsplash.com/photo-1758899058841-d70f58437fe5?w=400&h=300&fit=crop&q=80",
        ["tra-sen-cung-dinh-50-tui-loc"] = "https://plus.unsplash.com/premium_photo-1674406481284-43eba097a291?w=400&h=300&fit=crop&q=80"
    };

    private static readonly Dictionary<string, string> CategoryImages = new()
    {
        ["Mè xửng"]           = "https://images.unsplash.com/photo-1772984960196-b387b4f2f524?w=400&h=300&fit=crop&q=80",
        ["Tôm chua"]          = "https://upload.wikimedia.org/wikipedia/commons/c/c0/Mam_tom_chua_di_Can.jpg",
        ["Trà cung đình Huế"] = "https://images.unsplash.com/photo-1758899058841-d70f58437fe5?w=400&h=300&fit=crop&q=80"
    };

    /// <summary>
    /// Hàm khởi tạo tự động toàn bộ dữ liệu mẫu vào cơ sở dữ liệu.
    /// </summary>
    public static async Task Initialize(IServiceProvider serviceProvider)
    {
        var context = serviceProvider.GetRequiredService<EcommerceContext>();
        var backupService = serviceProvider.GetService<DatabaseBackupService>();

        // 1. Đảm bảo cấu trúc các bảng đã được tạo sẵn
        if (context.Database.IsSqlite())
        {
            await context.Database.EnsureCreatedAsync();
        }
        else if (context.Database.IsRelational())
        {
            await context.Database.MigrateAsync();
        }

        // Đảm bảo bảng Coupons có đầy đủ các cột mới mở rộng (ALTER TABLE cho SQLite cũ tải từ Supabase)
        await EnsureCouponColumnsAsync(context);

        // Đảm bảo bảng Products có đầy đủ 3 cột mới mở rộng cho sản phẩm thực phẩm / thủ công
        await EnsureProductColumnsAsync(context);

        // Đảm bảo bảng Categories có đầy đủ cột DisplayOrder và IsActive (ALTER TABLE cho SQLite an toàn)
        await EnsureCategoryColumnsAsync(context);

        // Đảm bảo bảng Banners tồn tại và có 3 Banner quảng bá mặc định
        await EnsureBannerTableAndSeedAsync(context);

        // Đảm bảo bảng BlogPosts tồn tại và có 4 bài viết mẫu chuẩn cố đô nếu bảng trống hoàn toàn
        await EnsureBlogPostsTableAndSeedAsync(context, backupService);

        // Đảm bảo bảng SiteSettings tồn tại và có cấu hình BrandLogoUrl, BrandName mặc định
        await EnsureSiteSettingsTableAndSeedAsync(context);

        // Đảm bảo bảng ProductReviews tồn tại và khởi tạo đánh giá mẫu nếu đang trống
        await EnsureProductReviewsTableAndSeedAsync(context, backupService);

        // 2. Khởi tạo danh mục đặc sản Huế mẫu CHỈ KHI bảng Categories đang trống hoàn toàn
        if (!await context.Categories.AnyAsync())
        {
            var defaultCategories = new (string Name, string Description, string ImageUrl, int Order)[]
            {
                ("Mè xửng", "Mè xửng Huế – đặc sản truyền thống ngọt thanh, thơm bùi mè rang.",
                 CategoryImages.GetValueOrDefault("Mè xửng", "https://images.unsplash.com/photo-1772984960196-b387b4f2f524?w=400&h=300&fit=crop&q=80"), 1),
                ("Tôm chua", "Tôm chua Huế – hương vị cung đình lên men tự nhiên, đậm đà bản sắc cố đô.",
                 CategoryImages.GetValueOrDefault("Tôm chua", "https://upload.wikimedia.org/wikipedia/commons/c/c0/Mam_tom_chua_di_Can.jpg"), 2),
                ("Trà cung đình Huế", "Trà cung đình Huế – thảo mộc hoàng gia quý phái, thanh nhiệt dưỡng sinh.",
                 CategoryImages.GetValueOrDefault("Trà cung đình Huế", "https://images.unsplash.com/photo-1758899058841-d70f58437fe5?w=400&h=300&fit=crop&q=80"), 3),
                ("Nem & Tré Huế", "Nem chua, tré gia truyền chuẩn vị Cố Đô",
                 "https://images.unsplash.com/photo-1544025162-d76694265947?w=400&h=300&fit=crop&q=80", 4),
                ("Bánh & Kẹo truyền thống", "Bánh ép, bánh bột lọc, kẹo cau xứ Huế",
                 "https://images.unsplash.com/photo-1509440159596-0249088772ff?w=400&h=300&fit=crop&q=80", 5),
                ("Combo Quà Biếu Huế", "Các bộ quà tặng đặc sản đóng hộp sang trọng",
                 "https://images.unsplash.com/photo-1549465220-1a8b9238cd48?w=400&h=300&fit=crop&q=80", 6)
            };

            foreach (var catInfo in defaultCategories)
            {
                await context.Categories.AddAsync(new Category
                {
                    Name = catInfo.Name,
                    Description = catInfo.Description,
                    ImageUrl = catInfo.ImageUrl,
                    DisplayOrder = catInfo.Order,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                });
                Console.WriteLine($"=== [SEED DATA] Đã tạo danh mục mẫu: '{catInfo.Name}' ===");
            }

            await context.SaveChangesAsync();
            try
            {
                if (backupService != null)
                {
                    await backupService.UploadDatabaseAsync();
                    Console.WriteLine("=== [SEED DATA] Đã đồng bộ danh mục ban đầu lên Supabase Storage thành công! ===");
                }
            }
            catch (Exception exSync)
            {
                Console.WriteLine("=== [SEED DATA BACKUP ERROR]: " + exSync.Message);
            }
        }
        else
        {
            Console.WriteLine("=== [SEED DATA INFO] Bảng Categories đã có dữ liệu, bảo toàn danh mục hiện tại của Admin. ===");
        }

        // Lấy danh mục để liên kết khóa ngoại Foreign Key (fallback an toàn nếu Admin đã đổi tên danh mục)
        var catMeXung = await context.Categories.FirstOrDefaultAsync(c => c.Name == "Mè xửng") ?? await context.Categories.FirstOrDefaultAsync();
        var catTomChua = await context.Categories.FirstOrDefaultAsync(c => c.Name == "Tôm chua") ?? catMeXung;
        var catTra = await context.Categories.FirstOrDefaultAsync(c => c.Name == "Trà cung đình Huế") ?? catMeXung;

        // 3. Khởi tạo 6 sản phẩm đặc sản Huế mẫu nếu bảng Products trống
        if (!await context.Products.AnyAsync())
        {
            var products = new List<Product>
            {
                // Nhóm Mè xửng
                new()
                {
                    Name          = "Mè xửng Thiên Hương",
                    Description   = "Mè xửng Thiên Hương – thương hiệu lâu đời nức tiếng cố đô Huế. Vị kẹo dẻo thơm, ngọt dịu quyện cùng mè vừng rang bùi béo.",
                    Price         = 45_000m,
                    ImageUrl      = ProductImages["me-xung-thien-huong"],
                    Slug          = "me-xung-thien-huong",
                    StockQuantity = 200,
                    ExpiryDate    = new DateOnly(2027, 4, 13),
                    IsAvailable   = true,
                    CategoryId    = catMeXung?.Id ?? 1,
                    CreatedAt     = DateTime.UtcNow,
                    UpdatedAt     = DateTime.UtcNow
                },
                new()
                {
                    Name          = "Mè xửng lạc Phú Hương",
                    Description   = "Mè xửng lạc Phú Hương – kẹo mè giòn rụm kết hợp đậu phộng rang giòn thơm ngon, món quà biếu ý nghĩa đậm đà phong vị xứ Huế.",
                    Price         = 55_000m,
                    ImageUrl      = ProductImages["me-xung-lac-phu-huong"],
                    Slug          = "me-xung-lac-phu-huong",
                    StockQuantity = 200,
                    ExpiryDate    = new DateOnly(2027, 3, 31),
                    IsAvailable   = true,
                    CategoryId    = catMeXung?.Id ?? 1,
                    CreatedAt     = DateTime.UtcNow,
                    UpdatedAt     = DateTime.UtcNow
                },

                // Nhóm Tôm chua
                new()
                {
                    Name          = "Tôm chua Trọng Đức",
                    Description   = "Tôm chua Trọng Đức – tôm sú tươi ngon ủ men chua cay mặn ngọt chuẩn vị cung đình, ăn kèm thịt ba chỉ luộc và rau sống tuyệt hảo.",
                    Price         = 120_000m,
                    ImageUrl      = ProductImages["tom-chua-trong-duc"],
                    Slug          = "tom-chua-trong-duc",
                    StockQuantity = 200,
                    ExpiryDate    = new DateOnly(2026, 11, 12),
                    IsAvailable   = true,
                    CategoryId    = catTomChua?.Id ?? 2,
                    CreatedAt     = DateTime.UtcNow,
                    UpdatedAt     = DateTime.UtcNow
                },
                new()
                {
                    Name          = "Tôm chua Bà Đặng hũ 500g",
                    Description   = "Tôm chua Bà Đặng – gia truyền 3 đời tại chợ Đông Ba. Hũ 500g đầy đặn, tôm đỏ au ngâm riềng ớt cay nồng đậm đà khó quên.",
                    Price         = 155_000m,
                    ImageUrl      = ProductImages["tom-chua-ba-dang-500g"],
                    Slug          = "tom-chua-ba-dang-500g",
                    StockQuantity = 200,
                    ExpiryDate    = new DateOnly(2026, 11, 30),
                    IsAvailable   = true,
                    CategoryId    = catTomChua?.Id ?? 2,
                    CreatedAt     = DateTime.UtcNow,
                    UpdatedAt     = DateTime.UtcNow
                },

                // Nhóm Trà cung đình Huế
                new()
                {
                    Name          = "Trà cung đình Huế hộp 100g",
                    Description   = "Trà cung đình Huế hộp 100g – phối trộn 16 vị thảo mộc quý theo công thức bí truyền triều Nguyễn, giúp an thần ngủ ngon và dưỡng nhan.",
                    Price         = 180_000m,
                    ImageUrl      = ProductImages["tra-cung-dinh-hue-100g"],
                    Slug          = "tra-cung-dinh-hue-100g",
                    StockQuantity = 200,
                    ExpiryDate    = new DateOnly(2028, 10, 13),
                    IsAvailable   = true,
                    CategoryId    = catTra?.Id ?? 3,
                    CreatedAt     = DateTime.UtcNow,
                    UpdatedAt     = DateTime.UtcNow
                },
                new()
                {
                    Name          = "Trà sen cung đình hộp 50 túi lọc",
                    Description   = "Trà sen cung đình hộp 50 túi lọc – trà xanh ướp hoa sen đầm Tịnh Tâm thanh khiết, tiện lợi mang theo thưởng thức mỗi ngày.",
                    Price         = 95_000m,
                    ImageUrl      = ProductImages["tra-sen-cung-dinh-50-tui-loc"],
                    Slug          = "tra-sen-cung-dinh-50-tui-loc",
                    StockQuantity = 200,
                    ExpiryDate    = new DateOnly(2028, 6, 30),
                    IsAvailable   = true,
                    CategoryId    = catTra?.Id ?? 3,
                    CreatedAt     = DateTime.UtcNow,
                    UpdatedAt     = DateTime.UtcNow
                }
            };

            await context.Products.AddRangeAsync(products);
            await context.SaveChangesAsync();
        }

        // 4. BẢO TOÀN DỮ LIỆU ĐƠN HÀNG VÀ KHÁCH HÀNG
        // Đã xóa bỏ hoàn toàn khối lệnh RemoveRange để đảm bảo không xóa dữ liệu đơn hàng và khách hàng khi restart.

        // 5. Khởi tạo mã giảm giá mẫu nếu chưa có
        await EnsureCouponColumnsAsync(context);

        if (!await context.Coupons.AnyAsync(c => c.Code == "HUEWELCOME10"))
        {
            await context.Coupons.AddAsync(new Coupon
            {
                Code = "HUEWELCOME10",
                DiscountPercentage = 10,
                Description = "Mã ưu đãi 10% dành riêng cho đơn hàng đầu tiên của thành viên mới",
                MinOrderValue = 0m,
                MaxDiscountAmount = 50_000m,
                StartDate = DateTime.UtcNow.AddDays(-1),
                EndDate = DateTime.UtcNow.AddMonths(12),
                UsageLimit = 1000,
                UsedCount = 0,
                EventTag = "Normal",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        // Mã SALE1111: Giảm 15%, đơn tối thiểu 200.000đ, giảm tối đa 50.000đ, EventTag = 'DoubleDay'
        if (!await context.Coupons.AnyAsync(c => c.Code == "SALE1111"))
        {
            await context.Coupons.AddAsync(new Coupon
            {
                Code = "SALE1111",
                DiscountPercentage = 15,
                Description = "Siêu hội ngày đôi 11/11 - Giảm 15% cho đơn từ 200k (Tối đa 50k)",
                MinOrderValue = 200_000m,
                MaxDiscountAmount = 50_000m,
                StartDate = DateTime.UtcNow.AddDays(-1),
                EndDate = DateTime.UtcNow.AddMonths(1),
                UsageLimit = 200,
                UsedCount = 0,
                EventTag = "DoubleDay",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        // Mã CUOITUAN10: Giảm 10%, đơn tối thiểu 150.000đ, EventTag = 'Weekend'
        if (!await context.Coupons.AnyAsync(c => c.Code == "CUOITUAN10"))
        {
            await context.Coupons.AddAsync(new Coupon
            {
                Code = "CUOITUAN10",
                DiscountPercentage = 10,
                Description = "Rộn ràng cuối tuần - Giảm 10% cho đơn từ 150k",
                MinOrderValue = 150_000m,
                MaxDiscountAmount = null,
                StartDate = DateTime.UtcNow.AddDays(-1),
                EndDate = DateTime.UtcNow.AddMonths(2),
                UsageLimit = 150,
                UsedCount = 0,
                EventTag = "Weekend",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        // Mã HUELOVE20: Giảm 20%, đơn tối thiểu 350.000đ, giảm tối đa 80.000đ, EventTag = 'Holiday'
        if (!await context.Coupons.AnyAsync(c => c.Code == "HUELOVE20"))
        {
            await context.Coupons.AddAsync(new Coupon
            {
                Code = "HUELOVE20",
                DiscountPercentage = 20,
                Description = "Tri ân du khách - Giảm 20% cho đơn đặc sản từ 350k (Tối đa 80k)",
                MinOrderValue = 350_000m,
                MaxDiscountAmount = 80_000m,
                StartDate = DateTime.UtcNow.AddDays(-1),
                EndDate = DateTime.UtcNow.AddMonths(1),
                UsageLimit = 100,
                UsedCount = 0,
                EventTag = "Holiday",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }
        await context.SaveChangesAsync();

        // Đóng và giải phóng connection pool SQLite để tránh khóa tệp DB trước khi upload
        SqliteConnection.ClearAllPools();

        // Đồng bộ cơ sở dữ liệu đã nâng cấp cấu trúc lên lại Supabase Storage
        if (backupService != null)
        {
            try
            {
                await backupService.UploadDatabaseAsync();
                Console.WriteLine("=== [SUPABASE BACKUP] Đã đồng bộ bản DB đã nâng cấp cột lên lại Supabase Storage! ===");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"=== [SUPABASE BACKUP WARNING] Lỗi khi upload DB sau khi seed: {ex.Message} ===");
            }
        }

        // 6. Khởi tạo bài viết Blog ẩm thực Huế mẫu nếu chưa có
        if (!await context.Posts.AnyAsync())
        {
            var posts = new List<Post>
            {
                new()
                {
                    Title = "Top 5 quán bún bò Huế ngon thưởng thức quên lối về",
                    Slug = "top-5-quan-bun-bo-hue-ngon-thuong-thuc-quen-loi-ve",
                    Summary = "Khám phá những quán bún bò Huế gia truyền nức tiếng cố đô với nước dùng thanh ngọt thơm mùi sả, mắm ruốc cùng sợi bún to dai ngon khó cưỡng.",
                    ImageUrl = "https://images.unsplash.com/photo-1582878826629-29b7ad1cdc43?w=800&h=500&fit=crop&q=80",
                    CreatedDate = DateTime.UtcNow.AddDays(-5),
                    IsPublished = true,
                    Content = @"<p class=""lead text-muted"">Bún bò Huế từ lâu đã trở thành biểu tượng ẩm thực không thể thiếu khi nhắc về vùng đất cố đô cổ kính. Tô bún bò xứ Huế chuẩn vị luôn quyến rũ thực khách bởi làn khói nghi ngút, sắc đỏ óng ánh của sa tế ớt cay nồng, vị thơm thảo của củ sả tươi quyện cùng mắm ruốc truyền thống đậm đà khó quên.</p>"
                },
                new()
                {
                    Title = "Tré Huế – Thơm ngon ngất ngây, gợi nhớ hồi ức",
                    Slug = "tre-hue-thom-ngon-ngat-ngay-goi-nho-hoi-uc",
                    Summary = "Tré Huế mang hương vị cay nồng của ớt, thơm ấm của củ riềng và độ giòn sần sật của tai heo, là món mồi nhắm và đặc sản biếu tặng trứ danh xứ cố đô.",
                    ImageUrl = "https://images.unsplash.com/photo-1544025162-d76694265947?w=800&h=500&fit=crop&q=80",
                    CreatedDate = DateTime.UtcNow.AddDays(-2),
                    IsPublished = true,
                    Content = @"<p class=""lead text-muted"">Cùng với nem chua và chả lụa, tré Huế là món ăn truyền thống đặc sắc luôn xuất hiện trang trọng trong các mâm cỗ tiệc, ngày Tết và những dịp sum họp gia đình của người dân xứ Huế.</p>"
                }
            };

            await context.Posts.AddRangeAsync(posts);
            await context.SaveChangesAsync();
        }

        // 7. Khởi tạo tài khoản Quản trị viên kiểm thử (Admin Demo) nếu chưa có
        await EnsureAdminDemoAccountAsync(context, backupService);
    }

    /// <summary>
    /// Đảm bảo hệ thống luôn có sẵn tài khoản Quản trị viên kiểm thử (Admin Demo)
    /// Email: admin.demo@ecommercehue.vn | Mật khẩu: Hue@2026 (BCrypt hash)
    /// Có đầy đủ quyền truy cập Quản trị (/Admin/Orders, /Admin/Products, /Admin/Coupons) và App Shipper (/Shipper).
    /// </summary>
    private static async Task EnsureAdminDemoAccountAsync(EcommerceContext context, DatabaseBackupService? backupService)
    {
        const string adminEmail = "admin.demo@ecommercehue.vn";
        const string adminUsername = "admin.demo";
        const string adminPhone = "0901234567";

        var existingAdmin = await context.Customers.FirstOrDefaultAsync(c => c.Email == adminEmail || c.Username == adminUsername);
        if (existingAdmin == null)
        {
            var adminCustomer = new Customer
            {
                Username = adminUsername,
                FullName = "Giảng viên Kiểm thử (Admin Demo)",
                Email = adminEmail,
                PhoneNumber = adminPhone,
                Address = "Ban Quản Trị Đặc Sản Huế, 25 Lê Lợi, TP. Huế",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Hue@2026"),
                CreatedAt = DateTime.UtcNow
            };

            await context.Customers.AddAsync(adminCustomer);
            await context.SaveChangesAsync();
            Console.WriteLine("=== [SEED DATA] Đã tạo thành công tài khoản Quản trị viên kiểm thử: admin.demo@ecommercehue.vn ===");

            if (backupService != null)
            {
                try
                {
                    await backupService.UploadDatabaseAsync();
                    Console.WriteLine("=== [SEED DATA] Đã sao lưu tài khoản Admin Demo lên Supabase Storage thành công! ===");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("=== [SEED DATA BACKUP ERROR]: " + ex.Message);
                }
            }
        }
        else
        {
            // Đảm bảo mật khẩu luôn khớp với Hue@2026 trong trường hợp bị đổi
            if (!BCrypt.Net.BCrypt.Verify("Hue@2026", existingAdmin.PasswordHash))
            {
                existingAdmin.PasswordHash = BCrypt.Net.BCrypt.HashPassword("Hue@2026");
                existingAdmin.FullName = "Giảng viên Kiểm thử (Admin Demo)";
                existingAdmin.PhoneNumber = adminPhone;
                await context.SaveChangesAsync();
                Console.WriteLine("=== [SEED DATA] Đã cập nhật mật khẩu chuẩn Hue@2026 cho Admin Demo! ===");
            }
        }
    }

    /// <summary>
    /// Đảm bảo bảng Products chắc chắn có đủ 3 cột mới mở rộng (IngredientsOrMaterials, PackagingSpecs, UsageAndStorage)
    /// bằng SqliteConnection độc lập và PRAGMA table_info('Products');
    /// Giúp bảo toàn dữ liệu sản phẩm cũ khi tải file SQLite từ Supabase Storage về.
    /// </summary>
    private static async Task EnsureProductColumnsAsync(EcommerceContext context)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            // Giải phóng các pool trước để tránh database is locked
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            // 1. Kiểm tra bảng Products đã tồn tại chưa
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='Products';";
                var tableName = await checkCmd.ExecuteScalarAsync();
                if (tableName == null)
                {
                    Console.WriteLine("=== [SQLITE PRAGMA] Bảng Products chưa tồn tại trong SQLite, bỏ qua ALTER TABLE. ===");
                    return;
                }
            }

            // 2. Lấy danh sách các cột hiện có trong bảng Products bằng PRAGMA
            var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info('Products');";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var colName = reader.GetString(1);
                    existingColumns.Add(colName);
                }
            }

            Console.WriteLine($"=== [SQLITE PRAGMA] Bảng Products hiện có các cột: {string.Join(", ", existingColumns)} ===");

            // 3. Danh sách các cột cần kiểm tra và bổ sung bằng ALTER TABLE
            var requiredColumns = new (string Name, string Sql)[]
            {
                ("IngredientsOrMaterials", "ALTER TABLE Products ADD COLUMN IngredientsOrMaterials TEXT NULL;"),
                ("PackagingSpecs", "ALTER TABLE Products ADD COLUMN PackagingSpecs TEXT NULL;"),
                ("UsageAndStorage", "ALTER TABLE Products ADD COLUMN UsageAndStorage TEXT NULL;"),
                ("Brand", "ALTER TABLE Products ADD COLUMN Brand TEXT NULL;")
            };

            foreach (var col in requiredColumns)
            {
                if (!existingColumns.Contains(col.Name))
                {
                    try
                    {
                        using var alterCmd = connection.CreateCommand();
                        alterCmd.CommandText = col.Sql;
                        await alterCmd.ExecuteNonQueryAsync();
                        Console.WriteLine($"=== [SQLITE MIGRATION SUCCESS] Đã bổ sung thành công cột '{col.Name}' vào bảng Products! ===");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"=== [SQLITE MIGRATION ERROR] Lỗi khi thêm cột '{col.Name}' vào Products: {ex.Message} ===");
                    }
                }
                else
                {
                    Console.WriteLine($"=== [SQLITE CHECK] Cột '{col.Name}' đã tồn tại trong bảng Products. ===");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CONNECTION ERROR] Lỗi khi kiểm tra cấu trúc bảng Products: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// Đảm bảo bảng Coupons chắc chắn có đủ các cột mới mở rộng bằng SqliteConnection độc lập và PRAGMA table_info.
    /// Giúp tránh lỗi transaction EF Core và kiểu dữ liệu SQLite trên Render Cloud.
    /// </summary>
    private static async Task EnsureCouponColumnsAsync(EcommerceContext context)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            // Giải phóng các pool trước để tránh database is locked
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            // 1. Kiểm tra bảng Coupons đã tồn tại chưa
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='Coupons';";
                var tableName = await checkCmd.ExecuteScalarAsync();
                if (tableName == null)
                {
                    Console.WriteLine("=== [SQLITE PRAGMA] Bảng Coupons chưa tồn tại trong SQLite, bỏ qua ALTER TABLE. ===");
                    return;
                }
            }

            // 2. Lấy danh sách các cột hiện có trong bảng Coupons bằng PRAGMA
            var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info('Coupons');";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var colName = reader.GetString(1);
                    existingColumns.Add(colName);
                }
            }

            Console.WriteLine($"=== [SQLITE PRAGMA] Bảng Coupons hiện có các cột: {string.Join(", ", existingColumns)} ===");

            // 3. Danh sách các cột cần kiểm tra và bổ sung bằng ALTER TABLE (chuẩn kiểu dữ liệu SQLite)
            var requiredColumns = new (string Name, string Sql)[]
            {
                ("Description", "ALTER TABLE Coupons ADD COLUMN Description TEXT NULL;"),
                ("MinOrderValue", "ALTER TABLE Coupons ADD COLUMN MinOrderValue NUMERIC NOT NULL DEFAULT 0;"),
                ("MaxDiscountAmount", "ALTER TABLE Coupons ADD COLUMN MaxDiscountAmount NUMERIC NULL;"),
                ("StartDate", "ALTER TABLE Coupons ADD COLUMN StartDate TEXT NOT NULL DEFAULT '2026-01-01 00:00:00';"),
                ("EndDate", "ALTER TABLE Coupons ADD COLUMN EndDate TEXT NOT NULL DEFAULT '2027-01-01 00:00:00';"),
                ("UsageLimit", "ALTER TABLE Coupons ADD COLUMN UsageLimit INTEGER NOT NULL DEFAULT 100;"),
                ("UsedCount", "ALTER TABLE Coupons ADD COLUMN UsedCount INTEGER NOT NULL DEFAULT 0;"),
                ("EventTag", "ALTER TABLE Coupons ADD COLUMN EventTag TEXT NOT NULL DEFAULT 'Normal';")
            };

            foreach (var col in requiredColumns)
            {
                if (!existingColumns.Contains(col.Name))
                {
                    try
                    {
                        using var alterCmd = connection.CreateCommand();
                        alterCmd.CommandText = col.Sql;
                        await alterCmd.ExecuteNonQueryAsync();
                        Console.WriteLine($"=== [SQLITE MIGRATION SUCCESS] Đã bổ sung thành công cột '{col.Name}' vào bảng Coupons! ===");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"=== [SQLITE MIGRATION ERROR] Lỗi khi thêm cột '{col.Name}': {ex.Message} ===");
                    }
                }
                else
                {
                    Console.WriteLine($"=== [SQLITE CHECK] Cột '{col.Name}' đã tồn tại trong bảng Coupons. ===");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CONNECTION ERROR] Lỗi khi kiểm tra cấu trúc bảng Coupons: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// Đảm bảo bảng Categories có đầy đủ thuộc tính IsActive và DisplayOrder trong SQLite bằng ALTER TABLE an toàn.
    /// Giúp quản lý ẩn/hiện và sắp xếp danh mục mà không làm mất dữ liệu hiện có khi khởi động trên server.
    /// </summary>
    private static async Task EnsureCategoryColumnsAsync(EcommerceContext context)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            // 1. Kiểm tra bảng Categories đã tồn tại chưa
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='Categories';";
                var tableName = await checkCmd.ExecuteScalarAsync();
                if (tableName == null)
                {
                    Console.WriteLine("=== [SQLITE PRAGMA] Bảng Categories chưa tồn tại trong SQLite, bỏ qua ALTER TABLE. ===");
                    return;
                }
            }

            // 2. Lấy danh sách cột hiện có trong bảng Categories
            var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info('Categories');";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var colName = reader.GetString(1);
                    existingColumns.Add(colName);
                }
            }

            // 3. Danh sách các cột cần kiểm tra và bổ sung bằng ALTER TABLE
            var requiredColumns = new (string Name, string Sql)[]
            {
                ("DisplayOrder", "ALTER TABLE Categories ADD COLUMN DisplayOrder INTEGER NOT NULL DEFAULT 0;"),
                ("IsActive", "ALTER TABLE Categories ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1;")
            };

            foreach (var col in requiredColumns)
            {
                if (!existingColumns.Contains(col.Name))
                {
                    try
                    {
                        using var alterCmd = connection.CreateCommand();
                        alterCmd.CommandText = col.Sql;
                        await alterCmd.ExecuteNonQueryAsync();
                        Console.WriteLine($"=== [SQLITE MIGRATION SUCCESS] Đã bổ sung thành công cột '{col.Name}' vào bảng Categories! ===");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"=== [SQLITE MIGRATION ERROR] Lỗi khi thêm cột '{col.Name}' vào Categories: {ex.Message} ===");
                    }
                }
            }

            // Đảm bảo các dòng dữ liệu Categories cũ không bị NULL cho IsActive hoặc DisplayOrder
            try
            {
                using var fixCmd = connection.CreateCommand();
                fixCmd.CommandText = "UPDATE Categories SET IsActive = 1 WHERE IsActive IS NULL; UPDATE Categories SET DisplayOrder = 0 WHERE DisplayOrder IS NULL;";
                await fixCmd.ExecuteNonQueryAsync();
            }
            catch (Exception exFix)
            {
                Console.WriteLine($"=== [SQLITE MIGRATION INFO] Bỏ qua lỗi cập nhật giá trị mặc định Categories: {exFix.Message} ===");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CONNECTION ERROR] Lỗi khi kiểm tra cấu trúc bảng Categories: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// Đảm bảo bảng Banners tồn tại trong SQLite và tự động khởi tạo 3 Banner mặc định (Thương hiệu, Combo quà, Ưu đãi 20%)
    /// </summary>
    private static async Task EnsureBannerTableAndSeedAsync(EcommerceContext context)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            // 1. Tạo bảng Banners nếu chưa tồn tại
            using (var createCmd = connection.CreateCommand())
            {
                createCmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS Banners (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        BadgeText TEXT NULL,
                        Title TEXT NOT NULL,
                        Subtitle TEXT NULL,
                        ImageUrl TEXT NOT NULL,
                        ButtonText TEXT NULL,
                        ActionType TEXT NOT NULL DEFAULT 'NONE',
                        ActionValue TEXT NULL,
                        DisplayOrder INTEGER NOT NULL DEFAULT 0,
                        IsActive INTEGER NOT NULL DEFAULT 1,
                        CreatedAt TEXT NOT NULL
                    );";
                await createCmd.ExecuteNonQueryAsync();
                Console.WriteLine("=== [SQLITE PRAGMA] Đã kiểm tra và đảm bảo bảng Banners tồn tại trong SQLite! ===");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CREATE TABLE ERROR] Lỗi khi tạo bảng Banners: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        // 2. Khởi tạo 3 Banner mặc định nếu bảng đang rỗng
        try
        {
            if (!await context.Banners.AnyAsync())
            {
                var defaultBanners = new List<Banner>
                {
                    new()
                    {
                        BadgeText = "🏮 Tinh hoa ẩm thực cố đô Huế",
                        Title = "Đặc Sản Xứ Huế Chuẩn Vị Hoàng Gia",
                        Subtitle = "Mè xửng dẻo bùi, tôm chua đậm đà, trà cung đình thanh tao — chuẩn vị truyền thống triều Nguyễn giao tận nơi toàn quốc.",
                        ImageUrl = "https://images.unsplash.com/photo-1582878826629-29b7ad1cdc43?w=1600&h=700&fit=crop&q=80",
                        ButtonText = "Khám phá đặc sản ngay",
                        ActionType = "SCROLL_PRODUCTS",
                        ActionValue = "#san-pham",
                        DisplayOrder = 1,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    },
                    new()
                    {
                        BadgeText = "🎁 Tinh hoa quà biếu cố đô",
                        Title = "Combo Quà Biếu Cố Đô Sang Trọng",
                        Subtitle = "Set quà tặng mè xửng, tôm chua, trà sen tinh tế — đóng hộp cao cấp kèm thiệp chúc mừng ý nghĩa gửi trao trọn tình thân.",
                        ImageUrl = "https://images.unsplash.com/photo-1549465220-1a8b9238cd48?w=1600&h=700&fit=crop&q=80",
                        ButtonText = "🤖 Nhờ AI tư vấn phối quà",
                        ActionType = "OPEN_AI_CHAT",
                        ActionValue = "Tư vấn cho tôi các set combo quà biếu đặc sản Huế ý nghĩa nhất",
                        DisplayOrder = 2,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    },
                    new()
                    {
                        BadgeText = "🎉 Ưu đãi tri ân du khách",
                        Title = "Ưu Đãi Tri Ân Du Khách - Giảm 20%",
                        Subtitle = "Nhập mã HUELOVE20 tại bước thanh toán để nhận ngay ưu đãi giảm 20% cho toàn bộ giỏ hàng đặc sản Huế hôm nay.",
                        ImageUrl = "https://images.unsplash.com/photo-1758899058841-d70f58437fe5?w=1600&h=700&fit=crop&q=80",
                        ButtonText = "🎟️ Sao chép mã HUELOVE20",
                        ActionType = "COPY_COUPON",
                        ActionValue = "HUELOVE20",
                        DisplayOrder = 3,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    }
                };

                await context.Banners.AddRangeAsync(defaultBanners);
                await context.SaveChangesAsync();
                Console.WriteLine("=== [SEED DATA] Đã khởi tạo thành công 3 Banner quảng bá mặc định! ===");
            }

            // Đảm bảo mã coupon HUELOVE20 tồn tại trong bảng Coupons
            if (!await context.Coupons.AnyAsync(c => c.Code == "HUELOVE20"))
            {
                await context.Coupons.AddAsync(new Coupon
                {
                    Code = "HUELOVE20",
                    Description = "Mã ưu đãi tri ân du khách trên Banner trang chủ - Giảm 20%",
                    DiscountPercentage = 20,
                    MinOrderValue = 0,
                    MaxDiscountAmount = 100000,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                });
                await context.SaveChangesAsync();
                Console.WriteLine("=== [SEED DATA] Đã tạo mã coupon HUELOVE20 (Giảm 20%) đồng bộ với Banner! ===");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SEED BANNER ERROR] Lỗi khi khởi tạo dữ liệu Banner: {ex.Message} ===");
        }
    }

    /// <summary>
    /// Đảm bảo bảng BlogPosts tồn tại trong SQLite và chỉ khởi tạo 4 bài viết mẫu khi bảng đang trống hoàn toàn.
    /// </summary>
    private static async Task EnsureBlogPostsTableAndSeedAsync(EcommerceContext context, DatabaseBackupService? backupService)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            using var createCmd = connection.CreateCommand();
            createCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS BlogPosts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Slug TEXT NOT NULL,
                    Category TEXT NOT NULL DEFAULT 'Văn hóa & Ẩm thực Huế',
                    Summary TEXT NOT NULL DEFAULT '',
                    Content TEXT NOT NULL,
                    CoverImageUrl TEXT NOT NULL DEFAULT '',
                    Author TEXT NOT NULL DEFAULT 'Ban biên tập EcommerceHue',
                    IsFeatured INTEGER NOT NULL DEFAULT 0,
                    IsPublished INTEGER NOT NULL DEFAULT 1,
                    ViewCount INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NULL
                );";
            await createCmd.ExecuteNonQueryAsync();
            Console.WriteLine("=== [SQLITE PRAGMA] Đã kiểm tra và đảm bảo bảng BlogPosts tồn tại trong SQLite! ===");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CREATE TABLE ERROR] Lỗi khi tạo bảng BlogPosts: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        try
        {
            if (!await context.BlogPosts.AnyAsync())
            {
                var now = DateTime.UtcNow;
                var defaultBlogs = new List<BlogPost>
                {
                    new()
                    {
                        Title = "Bí quyết chọn Mè xửng Thiên Hương chuẩn vị dẻo thơm làm quà biếu Huế",
                        Slug = "bi-quyet-chon-me-xung-thien-huong-chuan-vi-deo-thom-lam-qua-bieu-hue",
                        Category = "Cẩm nang quà biếu",
                        Summary = "Hướng dẫn chi tiết cách phân biệt mè xửng Thiên Hương chính gốc, kiểm tra độ dẻo của mạch nha và chọn hộp quà biếu trang trọng gửi tặng người thân.",
                        Content = """
                            Nhắc đến ẩm thực Cố Đô, không thể không nhắc đến Mè xửng Thiên Hương — thức quà ngọt thanh, dẻo bùi đã làm say lòng biết bao du khách thập phương. Tuy nhiên, giữa vô vàn thương hiệu trên thị trường, làm sao để chọn được những gói mè xửng chuẩn vị truyền thống?

                            1. Quan sát lớp mè vàng óng và đậu phộng giòn bùi:
                            Mè xửng ngon phải có lớp mè trắng hoặc mè vàng rang chín đều phủ kín bề mặt, tỏa hương thơm tự nhiên ngay khi mở gói. Nhân đậu phộng bên trong phải nguyên hạt, giòn rụm, không bị hôi dầu.

                            2. Độ dẻo dai vừa phải từ mạch nha nguyên chất:
                            Khi bẻ nhẹ miếng mè xửng, mạch nha kéo sợi dẻo mềm nhưng không dính răng. Vị ngọt thanh tao từ đường mía và mạch nha hòa quyện cùng vị bùi của đậu phộng tạo nên dư vị khó quên.

                            3. Kiểm tra bao bì hút chân không và hạn sử dụng mới:
                            Tại EcommerceHue, toàn bộ mè xửng Thiên Hương đều được nhập mới mỗi tuần từ lò gốc TP. Huế, đóng gói hút chân không cẩn thận giúp bảo quản tốt lên đến 6 tháng mà không dùng chất bảo quản.

                            4. Gợi ý kết hợp làm quà biếu sang trọng:
                            Một hộp quà kết hợp Mè xửng dẻo, Mè xửng giòn và một hộp Trà Cung Đình Huế sẽ là món quà tri ân vô cùng tinh tế dành cho gia đình, đồng nghiệp và đối tác.
                            """,
                        CoverImageUrl = "https://images.unsplash.com/photo-1772984960196-b387b4f2f524?w=1000&h=600&fit=crop&q=80",
                        Author = "Ban biên tập EcommerceHue",
                        IsFeatured = true,
                        IsPublished = true,
                        ViewCount = 128,
                        CreatedAt = now.AddDays(-7)
                    },
                    new()
                    {
                        Title = "Nghệ thuật thưởng thức Trà Cung Đình Huế và công dụng dưỡng sinh ít người biết",
                        Slug = "nghe-thuat-thuong-thuc-tra-cung-dinh-hue-va-cong-dung-duong-sinh-it-nguoi-biet",
                        Category = "Bí quyết thưởng thức",
                        Summary = "Khám phá sự kết hợp của 16 vị thảo mộc quý trong Trà Cung Đình Huế, cách pha trà đúng nhiệt độ để giữ trọn tinh chất thanh nhiệt và an thần.",
                        Content = """
                            Xưa kia, Trà Cung Đình Huế là thức uống quý tộc chỉ dành riêng cho bậc đế vương và hoàng thân quốc thích trong triều Nguyễn. Ngày nay, nét văn hóa thưởng trà tao nhã ấy đã trở thành niềm tự hào của người dân đất Thần Kinh.

                            1. Thành phần 16 vị thảo mộc quý giá:
                            Trà Cung Đình chuẩn vị là sự phối trộn hài hòa giữa Atiso, Cúc hoa, Cỏ ngọt, Hoài sơn, Đẳng sâm, Đại táo, Hồng táo, Hồi hoa, Cam thảo Bắc, Hoa lài, Hoa hòe, Thảo quyết minh, Khổ qua, Kỷ tử, Vối nụ và Tim sen.

                            2. Công dụng dưỡng sinh tuyệt vời:
                            - Thanh nhiệt, giải độc gan và làm mát cơ thể trong những ngày oi bức.
                            - Hỗ trợ an thần, giúp giấc ngủ sâu và ngon hơn nhờ tim sen và hoa cúc.
                            - Điều hòa huyết áp, giảm cholesterol xấu và tăng cường sức đề kháng tự nhiên.

                            3. Bí quyết pha Trà Cung Đình ngon đúng điệu:
                            - Tráng ấm bằng nước sôi để làm ấm bình trà.
                            - Cho khoảng 15–20g trà vào ấm (lưu ý trộn đều gói trà để lấy đủ các vị thảo mộc nặng nhẹ khác nhau).
                            - Châm nước sôi 90–95°C, hãm trong 5–7 phút rồi rót ra chén nhỏ thưởng thức hương thơm thanh khiết cùng vài miếng mè xửng dẻo.
                            """,
                        CoverImageUrl = "https://images.unsplash.com/photo-1758899058841-d70f58437fe5?w=1000&h=600&fit=crop&q=80",
                        Author = "Ban biên tập EcommerceHue",
                        IsFeatured = true,
                        IsPublished = true,
                        ViewCount = 96,
                        CreatedAt = now.AddDays(-5)
                    },
                    new()
                    {
                        Title = "Top 5 đặc sản Huế dễ bảo quản, tiện mang đi xa bằng máy bay và tàu hỏa",
                        Slug = "top-5-dac-san-hue-de-bao-quan-tien-mang-di-xa-bang-may-bay-va-tau-hoa",
                        Category = "Cẩm nang quà biếu",
                        Summary = "Tổng hợp 5 món đặc sản Huế gọn nhẹ, đóng gói hút chân không chắc chắn, không lo đổ vỡ hay mùi khó chịu khi ký gửi máy bay, đi tàu xe đường dài.",
                        Content = """
                            Nhiều du khách đến Huế thường băn khoăn không biết nên mua đặc sản nào vừa ngon chuẩn vị, vừa dễ đóng gói mang theo hành lý máy bay hoặc tàu hỏa đường dài. Dưới đây là 5 gợi ý an toàn và được ưa chuộng nhất:

                            1. Mè xửng Huế (dẻo, giòn, mè đen):
                            Nhỏ gọn, nhẹ, đóng túi hút chân không kín đáo, bảo quản ở nhiệt độ thường từ 4–6 tháng. Cực kỳ phù hợp để xách tay lên máy bay.

                            2. Trà Cung Đình & Trà Sen Huế:
                            Đóng hộp giấy sang trọng hoặc túi zip bạc, không có chất lỏng, rất dễ sắp xếp vào vali và làm quà tặng sếp, người lớn tuổi.

                            3. Tré Huế & Nem chua Huế đóng hộp:
                            Khi được bọc lá ổi, lá chuối và hút chân không kỹ càng, nem tré giữ được độ tươi ngon trong 3–5 ngày ở nhiệt độ mát, tiện lợi mang đi xa.

                            4. Hạt sen khô Tịnh Tâm:
                            Đặc sản tiến vua nức tiếng, đóng gói hút chân không 500g rất gọn nhẹ, dễ chế biến chè sen, cháo dinh dưỡng bồi bổ sức khỏe.

                            5. Tôm chua đóng hũ nhựa cao cấp (bọc màng co chống tràn):
                            Tại EcommerceHue, các hũ tôm chua đều được niêm phong nắp kép và quấn xốp nổ nhiều lớp giúp bạn an tâm vận chuyển đi xa hoặc gửi chuyển phát nhanh toàn quốc.
                            """,
                        CoverImageUrl = "https://images.unsplash.com/photo-1549465220-1a8b9238cd48?w=1000&h=600&fit=crop&q=80",
                        Author = "Ban biên tập EcommerceHue",
                        IsFeatured = false,
                        IsPublished = true,
                        ViewCount = 74,
                        CreatedAt = now.AddDays(-3)
                    },
                    new()
                    {
                        Title = "Hương vị Tôm chua xứ Huế – Tinh hoa từ sự khéo léo của người phụ nữ Cố đô",
                        Slug = "huong-vi-tom-chua-xu-hue-tinh-hoa-tu-su-kheo-leo-cua-nguoi-phu-nu-co-do",
                        Category = "Văn hóa & Ẩm thực Huế",
                        Summary = "Tìm hiểu nguồn gốc, nguyên liệu và quy trình ủ lên men tự nhiên tạo nên vị chua thanh, cay nồng, ngọt hậu trứ danh của món Tôm chua Huế.",
                        Content = """
                            Trong mâm cơm truyền thống của người Huế, bên cạnh đĩa thịt luộc thanh đạm và rổ rau sống xanh mướt luôn có chén Tôm chua đỏ au, thơm lừng mùi riềng tỏi. Món ăn dân dã ấy lại là kết tinh tuyệt vời của sự tỉ mỉ và khéo léo trong nghệ thuật ẩm thực Cố Đô.

                            1. Sự hòa quyện của âm dương ngũ hành:
                            Tôm đất sông Hương mang tính hàn, được ủ lên men tự nhiên cùng xôi nếp, riềng thái chỉ, tỏi Lý Sơn, ớt đỏ và nước mắm nhĩ tạo nên sự cân bằng hoàn hảo: vị ngọt của tôm, vị chua thanh của thính gạo nếp, vị cay nồng ấm áp của riềng ớt.

                            2. Bí quyết chọn tôm tươi và ủ đúng ngày:
                            Tôm làm mắm phải là tôm sông còn tươi rói, kích cỡ đồng đều, rửa sạch bằng nước muối loãng rồi ngâm rượu trắng để khử tanh và giữ màu đỏ au tự nhiên. Hũ tôm được phơi nắng nhẹ những ngày đầu rồi ủ nơi thoáng mát đủ ngày mới đạt độ chín thơm nức mũi.

                            3. Thưởng thức tôm chua chuẩn vị Huế:
                            Tuyệt vời nhất là cuốn bánh tráng cùng thịt ba chỉ luộc, vả thái lát, khế chua, chuối chát và rau thơm, chấm ngập trong chén tôm chua pha chút đường ớt tỏi. Chỉ một miếng thôi cũng đủ cảm nhận trọn vẹn hồn quê xứ Huế.
                            """,
                        CoverImageUrl = "https://upload.wikimedia.org/wikipedia/commons/c/c0/Mam_tom_chua_di_Can.jpg",
                        Author = "Ban biên tập EcommerceHue",
                        IsFeatured = false,
                        IsPublished = true,
                        ViewCount = 85,
                        CreatedAt = now.AddDays(-1)
                    }
                };

                await context.BlogPosts.AddRangeAsync(defaultBlogs);
                await context.SaveChangesAsync();
                Console.WriteLine("=== [SEED DATA] Đã khởi tạo thành công 4 bài viết Blog mẫu chuẩn Cố Đô! ===");

                try
                {
                    if (backupService != null)
                    {
                        await backupService.UploadDatabaseAsync();
                    }
                }
                catch (Exception exSync)
                {
                    Console.WriteLine("=== [SEED BLOG BACKUP ERROR]: " + exSync.Message);
                }
            }
            else
            {
                Console.WriteLine("=== [SEED DATA INFO] Bảng BlogPosts đã có dữ liệu, giữ nguyên bài viết hiện tại. ===");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SEED BLOG ERROR] Lỗi khi khởi tạo dữ liệu BlogPosts: {ex.Message} ===");
        }
    }

    /// <summary>
    /// Đảm bảo bảng SiteSettings tồn tại trong SQLite và khởi tạo BrandName, BrandLogoUrl mặc định nếu chưa có.
    /// </summary>
    private static async Task EnsureSiteSettingsTableAndSeedAsync(EcommerceContext context)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            using var createCmd = connection.CreateCommand();
            createCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS SiteSettings (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Key TEXT NOT NULL UNIQUE,
                    Value TEXT NULL,
                    UpdatedAt TEXT NOT NULL
                );";
            await createCmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CREATE TABLE ERROR] Lỗi khi tạo bảng SiteSettings: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        try
        {
            if (!await context.SiteSettings.AnyAsync(s => s.Key == "BrandName"))
            {
                await context.SiteSettings.AddAsync(new SiteSetting
                {
                    Key = "BrandName",
                    Value = "Đặc sản Huế",
                    UpdatedAt = DateTime.UtcNow
                });
            }

            if (!await context.SiteSettings.AnyAsync(s => s.Key == "BrandLogoUrl"))
            {
                await context.SiteSettings.AddAsync(new SiteSetting
                {
                    Key = "BrandLogoUrl",
                    Value = "",
                    UpdatedAt = DateTime.UtcNow
                });
            }

            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SEED SITE SETTINGS ERROR] {ex.Message} ===");
        }
    }

    /// <summary>
    /// Đảm bảo bảng ProductReviews tồn tại trong SQLite và khởi tạo 2-3 đánh giá mẫu chân thực cho mỗi sản phẩm khi bảng đang trống.
    /// </summary>
    private static async Task EnsureProductReviewsTableAndSeedAsync(EcommerceContext context, DatabaseBackupService? backupService)
    {
        var connectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        try
        {
            SqliteConnection.ClearAllPools();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();

            using var createCmd = connection.CreateCommand();
            createCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS ProductReviews (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProductId INTEGER NOT NULL,
                    UserName TEXT NOT NULL,
                    Rating INTEGER NOT NULL DEFAULT 5,
                    Comment TEXT NOT NULL,
                    ImageUrl TEXT NULL,
                    ParentReviewId INTEGER NULL,
                    IsAdminReply INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE CASCADE
                );";
            await createCmd.ExecuteNonQueryAsync();

            // Đảm bảo các cột mở rộng tồn tại nếu bảng ProductReviews được tạo từ phiên bản trước
            var reviewCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pragmaCmd = connection.CreateCommand())
            {
                pragmaCmd.CommandText = "PRAGMA table_info('ProductReviews');";
                using var reader = await pragmaCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    reviewCols.Add(reader.GetString(1));
                }
            }
            var requiredReviewCols = new (string Col, string Sql)[]
            {
                ("ImageUrl", "ALTER TABLE ProductReviews ADD COLUMN ImageUrl TEXT NULL;"),
                ("ParentReviewId", "ALTER TABLE ProductReviews ADD COLUMN ParentReviewId INTEGER NULL;"),
                ("IsAdminReply", "ALTER TABLE ProductReviews ADD COLUMN IsAdminReply INTEGER NOT NULL DEFAULT 0;")
            };
            foreach (var col in requiredReviewCols)
            {
                if (!reviewCols.Contains(col.Col))
                {
                    using var alterCmd = connection.CreateCommand();
                    alterCmd.CommandText = col.Sql;
                    await alterCmd.ExecuteNonQueryAsync();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SQLITE CREATE TABLE ERROR] Lỗi khi tạo bảng ProductReviews: {ex.Message} ===");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        try
        {
            if (!await context.ProductReviews.AnyAsync())
            {
                var productIds = await context.Products.AsNoTracking().Select(p => p.Id).ToListAsync();
                if (!productIds.Any()) return;

                var now = DateTime.UtcNow;
                var sampleTemplates = new (string UserName, int Rating, string Comment)[]
                {
                    ("Nguyễn Minh Anh (Hà Nội)", 5, "Đặc sản chuẩn vị Huế gốc, đóng gói hút chân không rất cẩn thận và sạch sẽ. Mình đặt làm quà biếu ai cũng khen ngon!"),
                    ("Trần Quốc Bảo (TP.HCM)", 5, "Hạn sử dụng rất mới, giao hàng nhanh chóng. Hương vị đậm đà đúng chất Cố Đô, chắc chắn sẽ ủng hộ shop lâu dài."),
                    ("Lê Thị Thu Hà (Đà Nẵng)", 4, "Chất lượng sản phẩm tuyệt vời, giá cả hợp lý, nhân viên tư vấn nhiệt tình. Hộp quà rất lịch sự và tinh tế.")
                };

                var reviewsToAdd = new List<ProductReview>();
                foreach (var pid in productIds)
                {
                    for (int i = 0; i < sampleTemplates.Length; i++)
                    {
                        var tpl = sampleTemplates[i];
                        reviewsToAdd.Add(new ProductReview
                        {
                            ProductId = pid,
                            UserName = tpl.UserName,
                            Rating = tpl.Rating,
                            Comment = tpl.Comment,
                            CreatedAt = now.AddDays(-(i + 1))
                        });
                    }
                }

                await context.ProductReviews.AddRangeAsync(reviewsToAdd);
                await context.SaveChangesAsync();
                Console.WriteLine($"=== [SEED DATA] Đã khởi tạo {reviewsToAdd.Count} đánh giá mẫu cho {productIds.Count} sản phẩm! ===");

                if (backupService != null)
                {
                    try { await backupService.UploadDatabaseAsync(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"=== [SEED REVIEWS ERROR] {ex.Message} ===");
        }
    }
}
