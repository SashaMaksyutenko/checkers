
/////////////gameservice///////////
/// ///////////////////////

using System.Collections.Concurrent;
using CheckersGame.Models;
using Microsoft.Data.Sqlite;

namespace CheckersGame.Services;

public class GameStateSnapshot
{
    public string? BoardState { get; set; }
    public int CurrentPlayer { get; set; }
    public int Player1Score { get; set; }
    public int Player2Score { get; set; }
    public string? LastMoveTime { get; set; }  // 🔧 For timer sync on reconnect
}

public class GameService
{
    private readonly ILogger<GameService> _logger;
    private readonly string _dbPath;
    private readonly ConcurrentDictionary<string, GameRoom> _rooms = new();
    private readonly ConcurrentDictionary<string, PlayerInfo> _waitingPlayers = new();
    private readonly ConcurrentDictionary<string, PlayerInfo> _groupPlayers = new();
    private readonly ConcurrentDictionary<string, System.Timers.Timer> _disconnectTimers = new();

    public GameService(ILogger<GameService> logger, IConfiguration config)
    {
        _logger = logger;
        _dbPath = config["SqlitePath"] ?? "checkers_game.db";
        _logger.LogInformation("GameService starting, DB path: {path}", _dbPath);
        try { InitDb(); _logger.LogInformation("InitDb OK"); }
        catch (Exception ex) { _logger.LogError("InitDb FAILED: {msg}", ex.Message); throw; }
        try { RestoreRoomsFromDb(); _logger.LogInformation("RestoreRoomsFromDb OK"); }
        catch (Exception ex) { _logger.LogError("RestoreRoomsFromDb FAILED: {msg}", ex.Message); }
    }

    // ── SQLite ────────────────────────────────────────────────────────────────
    private void InitDb()
    {
        using var conn = OpenDb();
        conn.Execute(@"
            CREATE TABLE IF NOT EXISTS game_rooms (
                room_name      TEXT PRIMARY KEY,
                player1_json   TEXT NOT NULL,
                player2_json   TEXT NOT NULL,
                current_player INTEGER NOT NULL DEFAULT 0,
                is_bot_game    INTEGER NOT NULL DEFAULT 0,
                created_at     TEXT NOT NULL DEFAULT (datetime('now'))
            );");
        conn.Execute(@"
            CREATE TABLE IF NOT EXISTS game_state (
                room_name      TEXT PRIMARY KEY,
                board_state    TEXT NOT NULL DEFAULT '',
                current_player INTEGER NOT NULL DEFAULT 0,
                player1_score  INTEGER NOT NULL DEFAULT 0,
                player2_score  INTEGER NOT NULL DEFAULT 0,
                last_move_time TEXT DEFAULT '',
                updated_at     TEXT NOT NULL DEFAULT (datetime('now'))
            );");
        
        // 🔧 FIX: Ensure lastMoveTime column exists (for DB migration)
        try
        {
            using var migConn = OpenDb();
            using var checkCmd = migConn.CreateCommand();
            checkCmd.CommandText = "PRAGMA table_info(game_state)";
            using var reader = checkCmd.ExecuteReader();
            bool hasLastMoveTime = false;
            while (reader.Read())
            {
                var colName = reader["name"].ToString();
                if (colName == "last_move_time")
                {
                    hasLastMoveTime = true;
                    break;
                }
            }
            
            if (!hasLastMoveTime)
            {
                using var addCmd = migConn.CreateCommand();
                addCmd.CommandText = "ALTER TABLE game_state ADD COLUMN last_move_time TEXT NOT NULL DEFAULT (datetime('now'))";
                addCmd.ExecuteNonQuery();
                _logger.LogInformation("✅ Added last_move_time column to game_state");
            }
        }
        catch (Exception ex) { 
            _logger.LogWarning("⚠️ Migration check: {msg}", ex.Message); 
        }
        
        _logger.LogInformation("SQLite DB initialized at {path}", _dbPath);
    }

    private SqliteConnection OpenDb()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        return conn;
    }

    private void SaveRoomToDb(GameRoom room)
    {
        try
        {
            using var conn = OpenDb();
            conn.Execute(@"
                INSERT OR REPLACE INTO game_rooms
                    (room_name, player1_json, player2_json, current_player, is_bot_game)
                VALUES (@room, @p1, @p2, @cp, @bot)",
                new
                {
                    room = room.RoomName,
                    p1 = System.Text.Json.JsonSerializer.Serialize(room.Player1),
                    p2 = System.Text.Json.JsonSerializer.Serialize(room.Player2),
                    cp = room.CurrentPlayer,
                    bot = room.IsBotGame ? 1 : 0
                });
        }
        catch (Exception ex) { _logger.LogError("SaveRoomToDb: {msg}", ex.Message); }
    }

    private void DeleteRoomFromDb(string roomName)
    {
        try
        {
            using var conn = OpenDb();
            conn.Execute("DELETE FROM game_rooms WHERE room_name = @room", new { room = roomName });
            conn.Execute("DELETE FROM game_state WHERE room_name = @room", new { room = roomName });
        }
        catch (Exception ex) { _logger.LogError("DeleteRoomFromDb: {msg}", ex.Message); }
    }

    private void RestoreRoomsFromDb()
    {
        try
        {
            using var conn = OpenDb();
            // 🔧 FIX: Do NOT delete rooms on restart!
            // IIS pool restarts every 1 minute — rooms must survive.
            // Only clean up rooms older than 2 hours (stale data)
            conn.Execute("DELETE FROM game_rooms WHERE created_at < datetime('now', '-2 hours')");
            conn.Execute("DELETE FROM game_state WHERE updated_at < datetime('now', '-2 hours')");

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT room_name, player1_json, player2_json, current_player, is_bot_game FROM game_rooms";
            using var reader = cmd.ExecuteReader();
            int count = 0;
            while (reader.Read())
            {
                var room = new GameRoom
                {
                    RoomName = reader.GetString(0),
                    Player1 = System.Text.Json.JsonSerializer.Deserialize<PlayerInfo>(reader.GetString(1))!,
                    Player2 = System.Text.Json.JsonSerializer.Deserialize<PlayerInfo>(reader.GetString(2))!,
                    CurrentPlayer = reader.GetInt32(3),
                    IsBotGame = reader.GetInt32(4) == 1
                };
                // 🔧 Clear stale ConnectionIds — they're dead after server restart
                // Players will get new ConnectionIds when they reconnect via JoinGame
                room.Player1.ConnectionId = "";
                room.Player1.Id = "";
                room.Player2.ConnectionId = "";
                room.Player2.Id = "";
                _rooms[room.RoomName] = room;
                count++;
            }
            _logger.LogInformation("Restored {count} rooms from SQLite", count);
        }
        catch (Exception ex) { _logger.LogError("RestoreRoomsFromDb: {msg}", ex.Message); }
    }

    // ── Game State ─────────────────────────────────────────────────────────────
    public void UpsertGameState(string roomName, string boardState, int currentPlayer, int p1Score, int p2Score)
    {
        try
        {
            var nowUtc = DateTime.UtcNow.ToString("O"); // ISO 8601 with Z
            using var conn = OpenDb();
            // 🔧 FIX: Only update last_move_time when current_player changes (new turn)
            // This makes lastMoveTime = when the current turn STARTED
            // So elapsed = now - lastMoveTime = time spent on current move → accurate timer sync
            conn.Execute(@"
                INSERT INTO game_state (room_name, board_state, current_player, player1_score, player2_score, last_move_time, updated_at)
                VALUES (@room, @board, @cp, @p1, @p2, @now, @now)
                ON CONFLICT(room_name) DO UPDATE SET
                    board_state = @board,
                    player1_score = @p1, player2_score = @p2,
                    last_move_time = CASE WHEN current_player != @cp THEN @now ELSE last_move_time END,
                    current_player = @cp,
                    updated_at = @now",
                new { room = roomName, board = boardState, cp = currentPlayer, p1 = p1Score, p2 = p2Score, now = nowUtc });
        }
        catch (Exception ex) { _logger.LogError("UpsertGameState: {msg}", ex.Message); }
    }

    public GameStateSnapshot? GetLatestGameState(string roomName)
    {
        try
        {
            using var conn = OpenDb();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT board_state, current_player, player1_score, player2_score, last_move_time FROM game_state WHERE room_name = @room";
            cmd.Parameters.AddWithValue("@room", roomName);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                return new GameStateSnapshot
                {
                    BoardState = reader.IsDBNull(0) ? null : reader.GetString(0),
                    CurrentPlayer = reader.GetInt32(1),
                    Player1Score = reader.GetInt32(2),
                    Player2Score = reader.GetInt32(3),
                    LastMoveTime = reader.IsDBNull(4) ? DateTime.UtcNow.ToString("O") : reader.GetString(4)
                };
        }
        catch (Exception ex) { _logger.LogError("GetLatestGameState: {msg}", ex.Message); }
        return null;
    }

    // Legacy compatibility
    public void SaveGameState(string gameId, string roomName, string tokenId, string boardState,
        int currentPlayer, int player1Score, int player2Score)
        => UpsertGameState(roomName, boardState, currentPlayer, player1Score, player2Score);

    public dynamic? RestoreGameState(string gameId)
    {
        var state = GetLatestGameState(gameId);
        if (state == null) return null;
        return new { boardState = state.BoardState, currentPlayer = state.CurrentPlayer,
            player1Score = state.Player1Score, player2Score = state.Player2Score };
    }

    // ── Waiting players ───────────────────────────────────────────────────────
    public bool IsWaiting(string entityId) => _waitingPlayers.ContainsKey(entityId);
    public void AddWaiting(PlayerInfo p) => _waitingPlayers[p.EntityId] = p;
    public void AddWaitingPlayer(PlayerInfo p) => AddWaiting(p);
    public void RemoveWaiting(string entityId) => _waitingPlayers.TryRemove(entityId, out _);
    public void RemoveWaitingByConnectionId(string connId)
    {
        var p = _waitingPlayers.Values.FirstOrDefault(x => x.Id == connId || x.ConnectionId == connId);
        if (p != null) _waitingPlayers.TryRemove(p.EntityId, out _);
    }
    public (PlayerInfo? p1, PlayerInfo? p2) TryMatchWaiting()
    {
        if (_waitingPlayers.Count < 2) return (null, null);
        var list = _waitingPlayers.Values.Take(2).ToList();
        _waitingPlayers.TryRemove(list[0].EntityId, out _);
        _waitingPlayers.TryRemove(list[1].EntityId, out _);
        return (list[0], list[1]);
    }

    // ── Group players ─────────────────────────────────────────────────────────
    public bool IsInGroup(string entityId, string inviteRoom)
        => _groupPlayers.ContainsKey(entityId + "_" + inviteRoom);
    public void AddGroupPlayer(PlayerInfo p)
        => _groupPlayers[p.EntityId + "_" + p.InviteRoom] = p;
    public List<PlayerInfo> GetGroupPlayers(string inviteRoom)
        => _groupPlayers.Values.Where(p => p.InviteRoom == inviteRoom).ToList();
    public void RemoveGroupByConnectionId(string connId)
    {
        var p = _groupPlayers.Values.FirstOrDefault(x => x.Id == connId || x.ConnectionId == connId);
        if (p != null) _groupPlayers.TryRemove(p.EntityId + "_" + p.InviteRoom, out _);
    }

    // ── Rooms ─────────────────────────────────────────────────────────────────
    public bool IsInRoom(string entityId)
        => _rooms.Values.Any(r => r.Player1.EntityId == entityId || r.Player2.EntityId == entityId);
    public GameRoom? FindRoomByEntityId(string entityId)
        => _rooms.Values.FirstOrDefault(r => r.Player1.EntityId == entityId || r.Player2.EntityId == entityId);
    public GameRoom? FindRoomByConnectionId(string connId)
        => _rooms.Values.FirstOrDefault(r =>
            r.Player1.Id == connId || r.Player1.ConnectionId == connId ||
            r.Player2.Id == connId || r.Player2.ConnectionId == connId);
    public GameRoom? FindRoomByToken(string tokenId)
        => _rooms.Values.FirstOrDefault(r => r.Player1.TokenId == tokenId || r.Player2.TokenId == tokenId);
    public GameRoom? GetRoom(string roomName)
    {
        _rooms.TryGetValue(roomName, out var room);
        return room;
    }
    public string GenerateRoomName() => $"ROOM_{Guid.NewGuid().ToString("N")[..8].ToUpper()}";
    public void AddRoom(GameRoom room)
    {
        _rooms[room.RoomName] = room;
        SaveRoomToDb(room);
        _logger.LogInformation("Room added: {room}", room.RoomName);
    }
    public void RemoveRoom(string roomName)
    {
        if (_rooms.TryRemove(roomName, out _))
        {
            DeleteRoomFromDb(roomName);
            _logger.LogInformation("Room removed: {room}", roomName);
        }
    }
    public bool TryAtomicRemoveRoom(string roomName)
    {
        if (!_rooms.TryRemove(roomName, out _)) return false;
        DeleteRoomFromDb(roomName);
        _logger.LogInformation("Room removed: {room}", roomName);
        return true;
    }

    // ── Expired players (disconnected > 60s, room was deleted) ─────────────────
    private readonly ConcurrentDictionary<string, DateTime> _expiredPlayers = new();

    public bool IsExpired(string entityId)
        => _expiredPlayers.ContainsKey(entityId);

    public void ClearExpired(string entityId)
        => _expiredPlayers.TryRemove(entityId, out _);

    public void MarkExpired(string entityId)
    {
        _expiredPlayers[entityId] = DateTime.UtcNow;
        // Auto-clean after 10 minutes to prevent memory leak
        _ = Task.Delay(TimeSpan.FromMinutes(10)).ContinueWith(t =>
        {
            _expiredPlayers.TryRemove(entityId, out DateTime _ignored);
        });
        _logger.LogInformation("💀 Player {eid} marked as expired", entityId);
    }

    // ── Disconnect timers ─────────────────────────────────────────────────────
    public void StartDisconnectTimer(string entityId, int milliseconds, Func<Task>? onExpired = null)
    {
        CancelDisconnectTimer(entityId);
        var timer = new System.Timers.Timer(milliseconds);
        timer.AutoReset = false;
        timer.Elapsed += (_, _) =>
        {
            CancelDisconnectTimer(entityId);
            if (onExpired != null)
                Task.Run(async () =>
                {
                    try { await onExpired(); }
                    catch (Exception ex) { _logger.LogError("DisconnectTimer: {msg}", ex.Message); }
                });
        };
        _disconnectTimers[entityId] = timer;
        timer.Start();
        _logger.LogInformation("⏱️ Disconnect timer started for {entity} ({ms}ms)", entityId, milliseconds);
    }
    public void CancelDisconnectTimer(string entityId)
    {
        if (_disconnectTimers.TryRemove(entityId, out var timer))
        {
            timer.Stop();
            timer.Dispose();
            _logger.LogInformation("✅ Disconnect timer cancelled for {entity}", entityId);
        }
    }
}

internal static class SqliteExtensions
{
    public static void Execute(this SqliteConnection conn, string sql, object? parameters = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (parameters != null)
            foreach (var prop in parameters.GetType().GetProperties())
            {
                var p = cmd.CreateParameter();
                p.ParameterName = "@" + prop.Name;
                p.Value = prop.GetValue(parameters) ?? DBNull.Value;
                cmd.Parameters.Add(p);
            }
        cmd.ExecuteNonQuery();
    }
}