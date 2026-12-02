using EcommerceHue.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using System.IO;
using EcommerceHue.Services;

var builder = WebApplication.CreateBuilder(args);


// --- Đăng ký dịch vụ Tự động sao lưu dữ liệu với Supabase Storage ---
builder.Services.AddSingleton<DatabaseBackupService>();

// --- Đăng ký dịch vụ Tự động hủy đơn quá hạn 15 phút & Hoàn trả tồn kho ---
builder.Services.AddScoped<IOrderExpirationService, OrderExpirationService>();
builder.Services.AddHostedService<OrderExpirationBackgroundService>();

// --- Đăng ký dịch vụ Tự động gửi báo cáo doanh thu cuối ngày qua Telegram (21:00 - 21:30) ---
builder.Services.AddHostedService<DailyReportBackgroundService>();


// ============================================================================
// ĐĂNG KÝ DỊCH VỤ (Service Registration)
// ============================================================================

// --- Đăng ký EcommerceContext vào DI Container ---
// Connection string được đọc an toàn qua IConfiguration (quy tắc 02-security-vnpay.md).
// Giá trị thật lấy từ:
//   - appsettings.Development.json  khi ASPNETCORE_ENVIRONMENT=Development
//   - Biến môi trường               khi triển khai Production / Docker
//     (tên biến: ConnectionStrings__DefaultConnection)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? builder.Configuration["ConnectionStrings__DefaultConnection"]
    ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
    ?? "Data Source=/tmp/ecommercehue.db";


// Sử dụng thư mục tạm của hệ điều hành để luôn có quyền ghi tệp tin trên Render
var keysFolder = Path.Combine(Path.GetTempPath(), "ecommercehue-keys");
if (!Directory.Exists(keysFolder))
{
    Directory.CreateDirectory(keysFolder);
}

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(keysFolder))
    .SetApplicationName("EcommerceHue")
    .SetDefaultKeyLifetime(TimeSpan.FromDays(90)); // Ép giữ khóa giải mã trong 90 ngày


builder.Services.AddDbContext<EcommerceContext>(options =>
{
    options.UseSqlite(connectionString);
    options.ConfigureWarnings(warnings => 
        warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));

    // Chỉ bật sensitive data logging ở môi trường Development
    if (builder.Environment.IsDevelopment())
    {
        options.EnableSensitiveDataLogging();
        options.EnableDetailedErrors();
    }
});

// --- MVC Controllers + Views ---
builder.Services.AddControllersWithViews();

// --- Đăng ký HttpClientFactory ---
builder.Services.AddHttpClient();

// --- Đăng ký Dịch vụ gửi thông báo Telegram Bot ---
builder.Services.AddScoped<TelegramService>();

// --- Đăng ký Dịch vụ Facebook Messenger ---
builder.Services.AddScoped<MessengerService>();

// --- Đăng ký Dịch vụ Trợ lý AI Thông minh (Gemini API + SQLite) ---
builder.Services.AddScoped<AiAssistantService>();

// --- Đăng ký Dịch vụ gửi Email (MailKit / Gmail SMTP) ---
builder.Services.AddScoped<EcommerceHue.Services.IEmailService, EcommerceHue.Services.EmailService>();

// --- Đăng ký PayOS SDK (Open Banking) ---
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var clientId = config["PayOS:ClientId"] ?? throw new InvalidOperationException("Chưa cấu hình PayOS:ClientId");
    var apiKey = config["PayOS:ApiKey"] ?? throw new InvalidOperationException("Chưa cấu hình PayOS:ApiKey");
    var checksumKey = config["PayOS:ChecksumKey"] ?? throw new InvalidOperationException("Chưa cấu hình PayOS:ChecksumKey");
    return new Net.payOS.PayOS(clientId, apiKey, checksumKey);
});

// --- Cấu hình Cookie Authentication & Google OAuth (quy tắc 01-coding-style.md + 02-security-vnpay.md) ---
// Mọi thông tin nhạy cảm đọc từ IConfiguration, không hardcode.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath        = "/Account/Login";         // Chuyển hướng khi chưa đăng nhập
        options.AccessDeniedPath = "/Account/AccessDenied";  // Chuyển hướng khi không đủ quyền
        options.LogoutPath       = "/Account/Logout";
        options.Cookie.Name      = ".EcommerceHue.Auth";
        options.Cookie.HttpOnly  = true;                     // Bảo vệ chống XSS
        options.Cookie.IsEssential = true;
        // Cookie persistent hết hạn sau 30 ngày (khi user chọn "Ghi nhớ đăng nhập")
        options.ExpireTimeSpan   = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;  // Tự gia hạn mỗi lần user hoạt động
    })
    .AddGoogle(options =>
    {
        options.ClientId = builder.Configuration["Authentication:Google:ClientId"]
            ?? throw new InvalidOperationException("Chưa cấu hình Authentication:Google:ClientId.");
        options.ClientSecret = builder.Configuration["Authentication:Google:ClientSecret"]
            ?? throw new InvalidOperationException("Chưa cấu hình Authentication:Google:ClientSecret.");
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
    });

// --- Cấu hình nhận diện Header chuyển tiếp (Forwarded Headers) cho ngrok / Reverse Proxy ---
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// --- Bộ nhớ đệm phân tán (In-Memory) – cần thiết cho Session ---
// Dùng MemoryCache nội bộ cho môi trường Development.
// Trên Production có thể thay bằng Redis: builder.Services.AddStackExchangeRedisCache(...).
builder.Services.AddDistributedMemoryCache();

// --- Cấu hình Session (quy trình giỏ hàng) ---
builder.Services.AddSession(options =>
{
    // Session tự động hết hạn sau 30 phút không hoạt động
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    // Cookie chỉ đọc được từ server (bảo vệ XSS)
    options.Cookie.HttpOnly = true;
    // BẮT BUỘC DÒNG NÀY: Ép hệ thống cấp Session ID ngay cả khi khách chưa đăng nhập
    options.Cookie.IsEssential = true;
    // Đồng bộ tiêu chuẩn mã hóa HTTPS của Render
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.Name = ".EcommerceHue.Session";
});

// ============================================================================
// CẤU HÌNH PIPELINE HTTP (HTTP Request Pipeline)
// ============================================================================

var app = builder.Build();

// --- Kích hoạt Forwarded Headers Middleware (cho ngrok / Reverse Proxy trên Cloud / Render) ---
app.UseForwardedHeaders();

// --- Phục vụ tệp tĩnh giao diện ---
app.UseStaticFiles();

// --- Kích hoạt Middleware Session ngay dưới StaticFiles và nằm TRÊN các bộ lọc khác ---
app.UseSession();

// --- Nhúng bộ lọc Middleware cưỡng chế khóa toàn trang, bẫy từ khóa ngoại lệ Webhook payOS ---
app.Use(async (context, next) =>
{
    string path = context.Request.Path.Value?.ToLower() ?? string.Empty;

    // ĐỤC LỖ NGOẠI LỆ: Cho phép payOS, Telegram Webhook, Facebook Messenger Webhook và API Chat hoạt động không bị chặn mật khẩu
    if (path.Contains("/payos-webhook") || 
        path.Contains("/api/telegram") || 
        path.StartsWith("/api/messenger/webhook", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/api/messenger") ||
        path.Contains("/api/chat"))
    {
        await next();
        return;
    }

    // Cho phép đi tiếp nếu truy cập vào trang nhập Passcode hoặc các tệp tĩnh CSS/JS giao diện
    if (path.Contains("/account/staginglogin") || 
        path.StartsWith("/css") || 
        path.StartsWith("/js") || 
        path.StartsWith("/lib") || 
        path.Contains("/images") ||
        path.Contains("/favicon.ico"))
    {
        await next();
        return;
    }

    // Kiểm tra nếu chưa nhập Passcode "diem10doan", lập tức đá văng về trang khóa lồng đèn
    if (context.Session.GetString("Staging_Authenticated") == null)
    {
        context.Response.Redirect("/Account/StagingLogin");
        return;
    }

    await next();
});

// ============================================================================
// TỰ ĐỘNG CẬP NHẬT DATABASE & SEED DỮ LIỆU (Migration Automation Check)
// CHÈN THÊM LUỒNG TẢI FILE .DB TỪ SUPABASE STORAGE KHI WEB CONTAINER THỨC GIẤC
// ============================================================================
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var backupService = services.GetRequiredService<DatabaseBackupService>();

    // Ép hệ thống bắt buộc đợi tải xong file SQLite cũ về thư mục tạm rồi mới xử lý tiếp
    await backupService.DownloadDatabaseAsync();

    // 1. Thực thi MigrateAsync để nâng cấp các bảng theo EF Core Migrations nếu có
    var context = services.GetRequiredService<EcommerceContext>();
    try
    {
        await context.Database.MigrateAsync();
        Console.WriteLine("=== [SYSTEM MIGRATION] Đã áp dụng EF Core Migrations thành công! ===");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"=== [SYSTEM MIGRATION INFO] Bỏ qua lỗi MigrateAsync (hoặc DB cũ tạo bằng EnsureCreated): {ex.Message} ===");
    }

    try
    {
        // Đảm bảo bảng BlogPosts tồn tại trước khi SeedData (tương thích SQLite cũ tải từ Supabase Storage)
        if (context.Database.IsSqlite())
        {
            await context.Database.ExecuteSqlRawAsync(@"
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
                );");

            await context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS SiteSettings (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Key TEXT NOT NULL UNIQUE,
                    Value TEXT NULL,
                    UpdatedAt TEXT NOT NULL
                );");

            await context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS ProductReviews (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProductId INTEGER NOT NULL,
                    UserName TEXT NOT NULL,
                    Rating INTEGER NOT NULL DEFAULT 5,
                    Comment TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE CASCADE
                );");

            try
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE Products ADD COLUMN Brand TEXT NULL;");
            }
            catch
            {
                // Bỏ qua nếu cột Brand đã tồn tại trong Products
            }

            try
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE ProductReviews ADD COLUMN ImageUrl TEXT NULL;");
            }
            catch
            {
                // Bỏ qua nếu cột ImageUrl đã tồn tại trong ProductReviews
            }

            try
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE ProductReviews ADD COLUMN ParentReviewId INTEGER NULL;");
            }
            catch
            {
                // Bỏ qua nếu cột ParentReviewId đã tồn tại trong ProductReviews
            }

            try
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE ProductReviews ADD COLUMN IsAdminReply INTEGER NOT NULL DEFAULT 0;");
            }
            catch
            {
                // Bỏ qua nếu cột IsAdminReply đã tồn tại trong ProductReviews
            }
        }

        // Thực thi cấu trúc bảng và hạt giống dữ liệu trực tiếp trong luồng khởi động
        await SeedData.Initialize(services);
        await context.Database.ExecuteSqlRawAsync("UPDATE Categories SET IsActive = 1 WHERE IsActive IS NULL;");
        Console.WriteLine("=== [SYSTEM PRODUCTION] Đồng bộ hạt giống SQLite thành công! ===");
    }
    catch (Exception ex)
    {
        Console.WriteLine("=== [SYSTEM WARNING] Bỏ qua lỗi ngắt mạch DB: " + ex.Message);
    }

    // Tự động kết nối Webhook Telegram Bot với website EcommerceHue trên Render và nhận diện Bot Username
    try
    {
        var telegramService = services.GetRequiredService<TelegramService>();
        await telegramService.FetchBotUsernameFromApiAsync();
        await telegramService.SetWebhookAsync("https://ecommercehue.onrender.com/api/telegram/webhook");
    }
    catch (Exception tgEx)
    {
        Console.WriteLine("=== [TELEGRAM WEBHOOK WARNING] Bỏ qua lỗi SetWebhook khi khởi động: " + tgEx.Message);
    }
}


if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // HSTS mặc định 30 ngày – điều chỉnh cho Production khi cần
    app.UseHsts();
}


app.UseHttpsRedirection();
app.UseRouting();

// --- Kích hoạt Middleware Authentication ---
// PHẢI đặt TRƯỚC UseAuthorization() để [Authorize] hoạt động đúng.
app.UseAuthentication();

app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

