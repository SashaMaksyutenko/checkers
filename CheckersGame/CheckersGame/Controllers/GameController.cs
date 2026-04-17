//gamecontroller.cs
using System.Text.Json;
using CheckersGame.Services;
using CheckersGame.Models;

namespace CheckersGame.Controllers;

public static class GameController
{
    public static async Task Result(HttpContext ctx)
    {
        var soap = ctx.RequestServices.GetRequiredService<SoapService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var form = await ctx.Request.ReadFormAsync();

        var winner = form["winner"].ToString();
        var userJson = form["user"].ToString();
        var opponentJson = form["oppenent"].ToString();

        var user = JsonSerializer.Deserialize<PlayerInfo>(
            string.IsNullOrWhiteSpace(userJson) ? "{}" : userJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        var opponent = JsonSerializer.Deserialize<PlayerInfo>(
            string.IsNullOrWhiteSpace(opponentJson) ? "{}" : opponentJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        if (user == null || opponent == null)
        {
            await ctx.Response.WriteAsJsonAsync(new { success = false });
            return;
        }

        try
        {
            if (!string.IsNullOrEmpty(winner))
            {
                int r1 = user.EntityId == winner ? 2 : 3;
                int r2 = opponent.EntityId == winner ? 2 : 3;
                logger.LogInformation("🏁 Result: {winner} wins, logging statuses", winner);
                await soap.EntityEntryLog(user.TokenId, r1);
                await soap.EntityEntryLog(opponent.TokenId, r2);
                var result = await soap.EntityEntryUpdate(user.TokenId, opponent.TokenId, user.GamesEntryID, winner);
                if (result != null)
                {
                    logger.LogInformation("✅ Result submitted successfully");
                    await ctx.Response.WriteAsJsonAsync(new { success = true, token = user.TokenId, prizeUSD = result.PrizeUSD, gameId = result.GamesEntryID });
                    return;
                }
            }
            else
            {
                logger.LogInformation("🤝 Draw detected");
                await soap.EntityEntryLog(user.TokenId, 4);
                await soap.EntityEntryLog(opponent.TokenId, 4);
                await ctx.Response.WriteAsJsonAsync(new { success = true, token = user.TokenId });
                return;
            }
        }
        catch (Exception ex) { logger.LogError("Result error: {msg}", ex.Message); }

        await ctx.Response.WriteAsJsonAsync(new { success = false });
    }

    public static async Task GetBotInfo(HttpContext ctx)
    {
        var soap = ctx.RequestServices.GetRequiredService<SoapService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var t = ctx.Request.Query["t"].ToString();
        var betUsd = double.TryParse(ctx.Request.Query["betUsd"].ToString(),
            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var b) ? b : 0;

        var host0 = ctx.Request.Host.Host;
        if (host0 == "localhost" || host0 == "127.0.0.1")
        {
            logger.LogInformation("🤖 Localhost: returning mock bot");
            await ctx.Response.WriteAsJsonAsync(new { username = "Bot(99999)", CountryName = "UA", TokenId = "bot-token", entityId = "99999", betUsd, Status = 0, depth = 1 });
            return;
        }

        try
        {
            var result = await soap.BotGet(t, betUsd);
            if (result == null) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = "No players available" }); return; }
            var arr = JsonSerializer.Deserialize<JsonElement[]>(result.Value.GetRawText());
            if (arr == null || arr.Length == 0) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = "No players available" }); return; }
            var bot = arr[0];
            var level = int.TryParse(bot.TryGetProperty("game_level", out var lvl) ? lvl.GetString() : "1", out var l) ? l : 1;
            await ctx.Response.WriteAsJsonAsync(new
            {
                username = $"{bot.GetProperty("Name").GetString()}({bot.GetProperty("entityId").GetString()})",
                CountryName = bot.TryGetProperty("CountryName", out var cn) ? cn.GetString() : "",
                TokenId = bot.GetProperty("TokenId").GetString(),
                entityId = bot.GetProperty("entityId").GetString(),
                betUsd, Status = 0, depth = level * 3 - 2
            });
        }
        catch (Exception ex) { logger.LogError("🤖 BotGet error: {msg}", ex.Message); ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message }); }
    }

    public static async Task GetUserInfo(HttpContext ctx)
    {
        var game = ctx.RequestServices.GetRequiredService<GameService>();
        var soap = ctx.RequestServices.GetRequiredService<SoapService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var t = ctx.Request.Query["t"].ToString();
        var clientEntityId = ctx.Request.Query["entityId"].ToString();

        if (string.IsNullOrEmpty(t)) { ctx.Response.StatusCode = 401; await ctx.Response.WriteAsJsonAsync(new { error = "Token required" }); return; }

        logger.LogInformation("👤 GetUserInfo: token={token}, clientEntityId={eid}", t, clientEntityId);

        var host = ctx.Request.Host.Host;
        if (host == "localhost" || host == "127.0.0.1")
        {
            // 🔧 FIX: clientEntityId → reconnect; else SHA256(token) → deterministic, same token = same ID always
            string mockId;
            if (!string.IsNullOrEmpty(clientEntityId))
            {
                mockId = clientEntityId;
            }
            else
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(t));
                mockId = BitConverter.ToString(hash).Replace("-", "").Substring(0, 8).ToLower();
            }
            logger.LogInformation("👤 Localhost: returning mock user with entityId={id}", mockId);
            await ctx.Response.WriteAsJsonAsync(new { username = $"LocalPlayer({mockId})", Name = "LocalPlayer", betUsd = 5.0, Status = "0", CountryName = "UA", TokenId = t, gameID = 0, entityId = mockId, prizeUSD = 5.0 });
            return;
        }

        var existingRoom = game.FindRoomByToken(t);
        if (existingRoom != null)
        {
            var cached = existingRoom.Player1.TokenId == t ? existingRoom.Player1 : existingRoom.Player2;
            logger.LogInformation("👤 Found token in active room {room}, entityId={eid}", existingRoom.RoomName, cached.EntityId);
            await ctx.Response.WriteAsJsonAsync(new { username = cached.PlayerName, Name = cached.PlayerName, betUsd = cached.BetUsd, Status = cached.Status, CountryName = cached.CountryName, TokenId = t, gameID = cached.GameID, entityId = cached.EntityId, prizeUSD = cached.BetUsd });
            return;
        }

        try
        {
            var result = await soap.EntityGet(t);
            if (result == null || result.Value.TryGetProperty("ResultCode", out _))
            {
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error = "Invalid credentials" });
                return;
            }
            var userInfo = result.Value;
            var name = userInfo.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
            var entityId = userInfo.TryGetProperty("EntityId", out var eid) ? eid.ValueKind == JsonValueKind.Number ? eid.GetInt64().ToString() : eid.GetString() ?? "" : "";
            var betUsd = userInfo.TryGetProperty("betUsd", out var bv) ? bv.GetDouble() : 0;
            var status = userInfo.TryGetProperty("Status", out var s) ? s.GetInt32().ToString() : "0";
            var countryName = userInfo.TryGetProperty("countryname", out var c) ? c.GetString() ?? "" : "";
            var gamesEntryID = userInfo.TryGetProperty("games_entryID", out var geid) ? geid.GetInt32().ToString() : "";
            var gameID = string.IsNullOrEmpty(gamesEntryID) ? 0 : int.Parse(gamesEntryID);
            await ctx.Response.WriteAsJsonAsync(new { username = $"{name}({entityId})", Name = name, betUsd, Status = status, CountryName = countryName, TokenId = t, gameID, entityId, games_entryID = gamesEntryID, prizeUSD = betUsd });
        }
        catch (Exception ex) { logger.LogError("👤 GetUserInfo exception: {msg}", ex.Message); ctx.Response.StatusCode = 401; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message }); }
    }

    public static async Task GetPosition(HttpContext ctx)
    {
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var form = await ctx.Request.ReadFormAsync();
        var data = form["data"].ToString();
        try
        {
            using var client = new System.Net.Http.HttpClient();
            var content = new System.Net.Http.StringContent(JsonSerializer.Serialize(new { data }), System.Text.Encoding.UTF8, "application/json");
            var response = await client.PostAsync("http://localhost:3003/extract-move", content);
            var resultStr = await response.Content.ReadAsStringAsync();
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(resultStr);
        }
        catch (Exception ex) { await ctx.Response.WriteAsJsonAsync(new { success = false, error = ex.Message }); }
    }

    public static async Task SetLog(HttpContext ctx)
    {
        var soap = ctx.RequestServices.GetRequiredService<SoapService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var status2 = ctx.Request.Query["status2"].ToString();
        var status3 = ctx.Request.Query["status3"].ToString();
        var isDraw = ctx.Request.Query["isDraw"].ToString();
        try
        {
            int result = isDraw == "1" ? 4 : 2;
            await soap.EntityEntryLog(status2, result);
            await soap.EntityEntryLog(status3, 3);
            await ctx.Response.WriteAsJsonAsync(new { success = true });
        }
        catch (Exception ex) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { success = false, error = ex.Message }); }
    }

    public static async Task SaveGameState(HttpContext ctx)
    {
        var game = ctx.RequestServices.GetRequiredService<GameService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var form = await ctx.Request.ReadFormAsync();
        try
        {
            var gameId = form["gameId"].ToString(); var roomName = form["roomName"].ToString();
            var tokenId = form["tokenId"].ToString(); var boardState = form["boardState"].ToString();
            var currentPlayer = int.TryParse(form["currentPlayer"].ToString(), out var cp) ? cp : 0;
            var player1Score = int.TryParse(form["player1Score"].ToString(), out var p1s) ? p1s : 0;
            var player2Score = int.TryParse(form["player2Score"].ToString(), out var p2s) ? p2s : 0;
            if (string.IsNullOrEmpty(gameId) || string.IsNullOrEmpty(boardState)) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { success = false, error = "Missing required fields" }); return; }
            game.SaveGameState(gameId, roomName, tokenId, boardState, currentPlayer, player1Score, player2Score);
            await ctx.Response.WriteAsJsonAsync(new { success = true });
        }
        catch (Exception ex) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { success = false, error = ex.Message }); }
    }

    public static async Task RestoreGameState(HttpContext ctx)
    {
        var game = ctx.RequestServices.GetRequiredService<GameService>();
        var logger = ctx.RequestServices.GetRequiredService<ILogger<SoapService>>();
        var gameId = ctx.Request.Query["gameId"].ToString();
        try
        {
            if (string.IsNullOrEmpty(gameId)) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { success = false, error = "gameId required" }); return; }
            var state = game.RestoreGameState(gameId);
            if (state == null) { await ctx.Response.WriteAsJsonAsync(new { success = false }); return; }
            await ctx.Response.WriteAsJsonAsync(new { success = true, data = state });
        }
        catch (Exception ex) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { success = false, error = ex.Message }); }
    }
}


