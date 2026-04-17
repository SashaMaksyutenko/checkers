using CheckersGame.Hubs;
using CheckersGame.Services;
using CheckersGame.Controllers;

// Use AppContext.BaseDirectory so it works both locally and on server
var publicPath = Path.Combine(AppContext.BaseDirectory, "public");

// Fallback for local development
if (!Directory.Exists(publicPath))
{
    publicPath = Path.GetFullPath(
        Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "public"));
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = publicPath
});

// Services
builder.Services.AddSignalR();
builder.Services.AddSingleton<GameService>();
builder.Services.AddSingleton<SoapService>();
builder.Services.AddHttpContextAccessor();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = null; // зберігає PascalCase
});
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(
                "https://beta7.player1.win",
                "https://g2-beta.player1.win",
                "https://www.player1.win",
                "http://localhost:9000",
                "http://localhost:5177",
                "https://localhost:7038",
                "https://localhost:44329",
                "http://localhost:44329")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();

// Force eager initialization to catch startup errors
var gameService = app.Services.GetRequiredService<GameService>();
app.Logger.LogInformation("🎮 GameService initialized OK");
app.Logger.LogInformation("🌐 WebRoot: {path}", app.Environment.WebRootPath);
app.Logger.LogInformation("✅ WebRoot exists: {exists}", Directory.Exists(app.Environment.WebRootPath));

// ── MUST be first ─────────────────────────────────────────────────────────────
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features
            .Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
        if (feature?.Error != null)
            app.Logger.LogError(feature.Error,
                "❌ UNHANDLED EXCEPTION: {msg}", feature.Error.Message);
        context.Response.StatusCode = 500;
        await context.Response.WriteAsync($"Internal error: {feature?.Error?.Message}");
    });
});

app.UseCors();
app.UseWebSockets();
app.UseStaticFiles();

// SignalR hub
app.MapHub<CheckersHub>("/checkers-hub");

// /game → index.html
app.Map("/game", async ctx =>
{
    ctx.Response.ContentType = "text/html";
    await ctx.Response.SendFileAsync(
        Path.Combine(app.Environment.WebRootPath, "index.html"));
});

// / → login.html
app.MapGet("/", async ctx =>
{
    ctx.Response.ContentType = "text/html";
    await ctx.Response.SendFileAsync(
        Path.Combine(app.Environment.WebRootPath, "login.html"));
});

// /login GET → login.html (for redirects with ?t=TOKEN)
app.MapGet("/login", async ctx =>
{
    ctx.Response.ContentType = "text/html";
    await ctx.Response.SendFileAsync(
        Path.Combine(app.Environment.WebRootPath, "login.html"));
});

// /test-links - Test token generator (localhost only)
app.MapGet("/test-links", async ctx =>
{
    var host = ctx.Request.Host.Host;
    if (host != "localhost" && host != "127.0.0.1")
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.WriteAsJsonAsync(new { error = "Only available on localhost" });
        return;
    }
    ctx.Response.ContentType = "text/html";
    await ctx.Response.SendFileAsync(
        Path.Combine(app.Environment.WebRootPath, "test-links.html"));
});

// REST endpoints
app.MapPost("/login", AuthController.Login);
app.MapPost("/result", GameController.Result);
app.MapGet("/bot/info", GameController.GetBotInfo);
app.MapGet("/user/info", GameController.GetUserInfo);
app.MapPost("/getposition", GameController.GetPosition);
app.MapGet("/log", GameController.SetLog);
app.MapPost("/game/save-state", GameController.SaveGameState);
app.MapGet("/game/restore", GameController.RestoreGameState);

// Local development only - generate test token
app.MapGet("/generate-token", async ctx =>
{
    var host = ctx.Request.Host.Host;
    if (host != "localhost" && host != "127.0.0.1")
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.WriteAsJsonAsync(new { error = "Only available on localhost" });
        return;
    }

    var testToken = Guid.NewGuid().ToString("D").ToUpper();
    ctx.Response.ContentType = "application/json";
    await ctx.Response.WriteAsJsonAsync(new { token = testToken, redirect = $"/login?t={testToken}" });
});

app.Logger.LogInformation("🚀 Application starting up...");
app.Run();

