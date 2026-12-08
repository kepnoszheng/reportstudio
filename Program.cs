using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Authorization;
using ReportBox.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews(o =>
{
    // 整个工具都要登录，登录页单独 AllowAnonymous
    var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    o.Filters.Add(new AuthorizeFilter(policy));
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ReportStore>();
builder.Services.AddSingleton<MappingStore>();
builder.Services.AddSingleton<ReportExecutor>();
builder.Services.AddSingleton<SchemaReader>();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Account/Login";
        o.LogoutPath = "/Account/Logout";
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.Cookie.Name = "reportbox.auth";
        o.Cookie.HttpOnly = true;
    });

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");

// 建元数据表 + 内置演示库 + 初始模板
var store = app.Services.GetRequiredService<ReportStore>();
var mappings = app.Services.GetRequiredService<MappingStore>();
var schema = app.Services.GetRequiredService<SchemaReader>();
store.Init();
mappings.Init();
DemoSeed.Ensure(store, mappings, schema);

app.Run();
