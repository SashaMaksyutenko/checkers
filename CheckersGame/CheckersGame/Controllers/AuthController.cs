// using System.Text.Json;
// using CheckersGame.Services;

// namespace CheckersGame.Controllers;

// public static class AuthController
// {
//     public static async Task Login(HttpContext ctx)
//     {
//         var soap = ctx.RequestServices.GetRequiredService<SoapService>();
//         var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();

//         string? t = null;
//         int run = 0;
//         int gameId = 0;

//         var contentType = ctx.Request.ContentType ?? "";
//         if (contentType.Contains("application/json"))
//         {
//             var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
//             logger.LogInformation("Login body: {body}", body);
//             var json = JsonSerializer.Deserialize<JsonElement>(body);

//             t = json.TryGetProperty("t", out var tp) ? tp.GetString() : null;
//             run = json.TryGetProperty("run", out var rp) ? rp.GetInt32() : 0;
//             gameId = json.TryGetProperty("gameID", out var gid) ? gid.GetInt32() : 0;
//         }
//         else
//         {
//             var form = await ctx.Request.ReadFormAsync();
//             t = form["t"].ToString();
//             run = int.TryParse(form["run"].ToString(), out var r) ? r : 0;
//             gameId = int.TryParse(form["gameID"].ToString(), out var g) ? g : 0;
//         }

//         // Also check query string
//         if (string.IsNullOrEmpty(t))
//             t = ctx.Request.Query["t"].ToString();

//         if (gameId == 0)
//             int.TryParse(ctx.Request.Query["gameID"].ToString(), out gameId);

//         logger.LogInformation("Login token: {token}, run: {run}, gameId: {gameId}", t, run, gameId);

//         if (string.IsNullOrEmpty(t))
//         {
//             ctx.Response.StatusCode = 401;
//             await ctx.Response.WriteAsJsonAsync(new { error = "Token required" });
//             return;
//         }

//         var host = ctx.Request.Host.Host;
//         if (host == "localhost" || host == "127.0.0.1")
//         {
//             logger.LogInformation("Localhost bypass — skipping SOAP for token: {token}", t);
//             await ctx.Response.WriteAsJsonAsync(new { token = t, gameId });
//             return;
//         }

//         try
//         {
//             var result = await soap.EntityGet(t, gameId);

//             if (result == null)
//             {
//                 logger.LogWarning("EntityGet returned null for token: {token}", t);
//                 ctx.Response.StatusCode = 401;
//                 await ctx.Response.WriteAsJsonAsync(new { error = "Invalid credentials" });
//                 return;
//             }

//             var userInfo = result.Value;
//             logger.LogInformation("EntityGet result: {json}", userInfo.GetRawText());

//             if (userInfo.TryGetProperty("ResultCode", out var rc))
//             {
//                 var msg = userInfo.TryGetProperty("ResultMessage", out var rm)
//                     ? rm.GetString() : "Unknown";

//                 logger.LogWarning("SOAP ResultCode={code} Message={msg}", rc.GetInt32(), msg);

//                 if (run == 1 && msg == "Game is already running or finished")
//                 {
//                     logger.LogInformation("Game already running — allowing token: {token}", t);
//                     await ctx.Response.WriteAsJsonAsync(new { token = t, gameId });
//                     return;
//                 }

//                 ctx.Response.StatusCode = 401;
//                 await ctx.Response.WriteAsJsonAsync(new { error = msg ?? "Invalid credentials" });
//                 return;
//             }

//             logger.LogInformation("Login success for token: {token}", t);
//             await ctx.Response.WriteAsJsonAsync(new { token = t, gameId });
//         }
//         catch (Exception ex)
//         {
//             logger.LogError("Login exception: {msg}", ex.Message);
//             ctx.Response.StatusCode = 401;
//             await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
//         }
//     }
// }
using System.Text.Json;
using CheckersGame.Services;

namespace CheckersGame.Controllers;

public static class AuthController
{
    public static async Task Login(HttpContext ctx)
    {
        var soap = ctx.RequestServices.GetRequiredService<SoapService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();

        string? t = null;
        int run = 0;
        int gameId = 0;

        var contentType = ctx.Request.ContentType ?? "";
        if (contentType.Contains("application/json"))
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            logger.LogInformation("Login body: {body}", body);
            var json = JsonSerializer.Deserialize<JsonElement>(body);

            t = json.TryGetProperty("t", out var tp) ? tp.GetString() : null;
            run = json.TryGetProperty("run", out var rp) ? rp.GetInt32() : 0;

            // 🔧 Безпечна обробка gameID (рядок або число)
            gameId = 0;
            if (json.TryGetProperty("gameID", out var gid))
            {
                if (gid.ValueKind == JsonValueKind.String)
                {
                    int.TryParse(gid.GetString(), out gameId);
                }
                else if (gid.ValueKind == JsonValueKind.Number)
                {
                    gameId = gid.GetInt32();
                }
            }
        }
        else
        {
            var form = await ctx.Request.ReadFormAsync();
            t = form["t"].ToString();
            run = int.TryParse(form["run"].ToString(), out var r) ? r : 0;
            gameId = int.TryParse(form["gameID"].ToString(), out var g) ? g : 0;
        }

        // Also check query string
        if (string.IsNullOrEmpty(t))
            t = ctx.Request.Query["t"].ToString();

        if (gameId == 0)
            int.TryParse(ctx.Request.Query["gameID"].ToString(), out gameId);

        logger.LogInformation("Login token: {token}, run: {run}, gameId: {gameId}", t, run, gameId);

        // 🔧 Відкидаємо null токен
        if (string.IsNullOrEmpty(t) || t == "null")
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { error = "Token required" });
            return;
        }

        var host = ctx.Request.Host.Host;
        if (host == "localhost" || host == "127.0.0.1")
        {
            logger.LogInformation("Localhost bypass — skipping SOAP for token: {token}", t);
            await ctx.Response.WriteAsJsonAsync(new { token = t, gameId });
            return;
        }

        try
        {
            var result = await soap.EntityGet(t, gameId);

            if (result == null)
            {
                logger.LogWarning("EntityGet returned null for token: {token}", t);
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error = "Invalid credentials" });
                return;
            }

            var userInfo = result.Value;
            logger.LogInformation("EntityGet result: {json}", userInfo.GetRawText());

            if (userInfo.TryGetProperty("ResultCode", out var rc))
            {
                var msg = userInfo.TryGetProperty("ResultMessage", out var rm)
                    ? rm.GetString() : "Unknown";

                logger.LogWarning("SOAP ResultCode={code} Message={msg}", rc.GetInt32(), msg);

                if (run == 1 && msg == "Game is already running or finished")
                {
                    logger.LogInformation("Game already running — allowing token: {token}", t);
                    await ctx.Response.WriteAsJsonAsync(new { token = t, gameId });
                    return;
                }

                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error = msg ?? "Invalid credentials" });
                return;
            }

            // 🔧 Якщо SOAP повернув games_entryID — використовуємо його як gameId
            var gamesEntryID = userInfo.TryGetProperty("games_entryID", out var geid) ? geid.GetInt32() : 0;
            if (gamesEntryID > 0) gameId = gamesEntryID;

            logger.LogInformation("Login success for token: {token}, gameId={gameId}", t, gameId);
            await ctx.Response.WriteAsJsonAsync(new { token = t, gameId });
        }
        catch (Exception ex)
        {
            logger.LogError("Login exception: {msg}", ex.Message);
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
        }
    }
}