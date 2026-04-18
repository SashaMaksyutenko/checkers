//checkershub.cs
using Microsoft.AspNetCore.SignalR;
using CheckersGame.Services;
using CheckersGame.Models;

namespace CheckersGame.Hubs;

public class CheckersHub : Hub
{
    private readonly GameService _game;
    private readonly ILogger<CheckersHub> _logger;

    public CheckersHub(GameService game, ILogger<CheckersHub> logger)
    {
        _game = game;
        _logger = logger;
    }

    public async Task JoinGame(PlayerInfo player)
    {
        if (player == null || string.IsNullOrEmpty(player.EntityId))
        {
            await Clients.Caller.SendAsync("nameTaken");
            return;
        }

        player.Id = Context.ConnectionId;
        player.ConnectionId = Context.ConnectionId;

        _logger.LogInformation("\U0001f3ae JoinGame: {name}({eid}) connId={cid}",
            player.PlayerName, player.EntityId, Context.ConnectionId);

        _game.CancelDisconnectTimer(player.EntityId);

        // ── Reconnect to existing room ─────────────────────────────────────
        var existingRoom = _game.FindRoomByEntityId(player.EntityId);
        if (existingRoom != null)
        {
            _logger.LogInformation("\u267b\ufe0f RECONNECT: room {room} for {eid}",
                existingRoom.RoomName, player.EntityId);

            if (existingRoom.Player1.EntityId == player.EntityId)
            {
                existingRoom.Player1.Id = Context.ConnectionId;
                existingRoom.Player1.ConnectionId = Context.ConnectionId;
            }
            else
            {
                existingRoom.Player2.Id = Context.ConnectionId;
                existingRoom.Player2.ConnectionId = Context.ConnectionId;
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, existingRoom.RoomName);
            await Clients.Caller.SendAsync("joinedRoom", existingRoom.RoomName);

            var state = _game.GetLatestGameState(existingRoom.RoomName);

            var resumePayload = new
            {
                players = new[] { existingRoom.Player1, existingRoom.Player2 },
                roomName = existingRoom.RoomName,
                boardState = state?.BoardState ?? "",
                currentPlayer = state?.CurrentPlayer ?? 0,
                player1Score = state?.Player1Score ?? 0,
                player2Score = state?.Player2Score ?? 0,
                lastMoveTime = state?.LastMoveTime ?? DateTime.UtcNow.ToString("O")
            };

            await Clients.Caller.SendAsync("resumeGame", resumePayload);

            bool p1Connected = !string.IsNullOrEmpty(existingRoom.Player1.ConnectionId);
            bool p2Connected = !string.IsNullOrEmpty(existingRoom.Player2.ConnectionId);

            if (p1Connected && p2Connected)
            {
                _logger.LogInformation("\u2705 Both players reconnected in {room} \u2014 scheduling bothPlayersReady", existingRoom.RoomName);
                var capturedRoom = existingRoom;
                var capturedState = state;
                // FIX: Get IHubContext from DI BEFORE the delay
                // Hub instance is disposed after JoinGame returns, so Clients is dead inside Task.Delay
                var hubContext = Context.GetHttpContext()!.RequestServices
                    .GetRequiredService<IHubContext<CheckersHub>>();
                _ = Task.Delay(1200).ContinueWith(async _ =>
                {
                    try
                    {
                        var freshState = _game.GetLatestGameState(capturedRoom.RoomName);
                        await hubContext.Clients.Group(capturedRoom.RoomName).SendAsync("bothPlayersReady", new
                        {
                            players = new[] { capturedRoom.Player1, capturedRoom.Player2 },
                            roomName = capturedRoom.RoomName,
                            boardState = freshState?.BoardState ?? capturedState?.BoardState ?? "",
                            currentPlayer = freshState?.CurrentPlayer ?? capturedState?.CurrentPlayer ?? 0,
                            player1Score = freshState?.Player1Score ?? capturedState?.Player1Score ?? 0,
                            player2Score = freshState?.Player2Score ?? capturedState?.Player2Score ?? 0,
                            lastMoveTime = freshState?.LastMoveTime ?? capturedState?.LastMoveTime ?? DateTime.UtcNow.ToString("O")
                        });
                        _logger.LogInformation("\U0001f4e1 bothPlayersReady sent to room {room}", capturedRoom.RoomName);
                    }
                    catch (Exception ex) { _logger.LogError("bothPlayersReady error: {msg}", ex.Message); }
                });
            }
            else
            {
                await Clients.OthersInGroup(existingRoom.RoomName)
                    .SendAsync("opponentReconnected", new { entityId = player.EntityId });
            }

            _logger.LogInformation("\U0001f4e6 resumeGame sent for {room}", existingRoom.RoomName);
            return;
        }

        // ── Guard: prevent duplicate join ──────────────────────────────────
        if (_game.IsWaiting(player.EntityId) || _game.IsInRoom(player.EntityId))
        {
            await Clients.Caller.SendAsync("nameTaken");
            return;
        }

        if (_game.IsExpired(player.EntityId))
        {
            _logger.LogInformation("\u26a0\ufe0f IsExpired for {eid} \u2014 clearing, letting player rejoin", player.EntityId);
            _game.ClearExpired(player.EntityId);
        }

        // ── Add to matchmaking queue ───────────────────────────────────────
        _game.AddWaitingPlayer(player);
        _logger.LogInformation("\u23f3 WAITING: {eid}", player.EntityId);

        var (p1, p2) = _game.TryMatchWaiting();
        if (p1 != null && p2 != null)
            await MatchPlayers(p1, p2);
    }

    public async Task GroupGame(PlayerInfo player, string inviteRoom)
    {
        if (string.IsNullOrEmpty(player.EntityId)) return;
        player.Id = Context.ConnectionId;
        player.ConnectionId = Context.ConnectionId;
        var groupName = inviteRoom.Split('?')[0];
        player.InviteRoom = groupName;
        if (!_game.IsInGroup(player.EntityId, groupName))
            _game.AddGroupPlayer(player);
        var members = _game.GetGroupPlayers(groupName);
        if (members.Count >= 2)
            await MatchPlayers(members[0], members[1]);
        else
            await Clients.Caller.SendAsync("waitingGroupMember",
                new[] { new { entityId = 111, name = "Waiting for your invited friend" } });
    }

    public async Task SaveState(string roomName, string boardState, int currentPlayer, int p1Score, int p2Score)
    {
        var room = _game.GetRoom(roomName);
        if (room == null) return;
        _game.UpsertGameState(roomName, boardState, currentPlayer, p1Score, p2Score);
        _logger.LogInformation("\U0001f4be State saved: {room}", roomName);
    }

    public async Task Move(object moveData)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("opponentMove", moveData);
    }

    public async Task MoveClick(object moveData)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("opponentMove_click", moveData);
    }

    public async Task SendEmoji(string emojiName)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("sendEmoji", emojiName);
    }

    public async Task Updatetimer(object timer)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("updatetimer", timer);
    }

    public async Task ActiveStatus(bool status)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("active_status", status);
    }

    public async Task Giveup(int playerName)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.Group(room.RoomName).SendAsync("giveup", playerName);
    }

    public async Task Toggleuser(object status)
    {
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("toggleuser", status);
    }

    public async Task DisconnectGame()
    {
        _game.RemoveWaitingByConnectionId(Context.ConnectionId);
        _game.RemoveGroupByConnectionId(Context.ConnectionId);
        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null) return;
        await Clients.OthersInGroup(room.RoomName).SendAsync("playerDisconnected", room.RoomName);
        _game.RemoveRoom(room.RoomName);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("\u274c Disconnected: {cid}", Context.ConnectionId);

        _game.RemoveWaitingByConnectionId(Context.ConnectionId);
        _game.RemoveGroupByConnectionId(Context.ConnectionId);

        var room = _game.FindRoomByConnectionId(Context.ConnectionId);
        if (room == null)
        {
            await base.OnDisconnectedAsync(exception);
            return;
        }

        var disconnected = (room.Player1.Id == Context.ConnectionId || room.Player1.ConnectionId == Context.ConnectionId)
            ? room.Player1 : room.Player2;
        var entityId = disconnected.EntityId;
        var disconnectedConnId = Context.ConnectionId;
        var capturedRoomName = room.RoomName;

        _logger.LogInformation("\u26a0\ufe0f Player {eid} left room {room}", entityId, capturedRoomName);

        // Clear ConnectionId so bothPlayersReady check correctly detects disconnected
        if (room.Player1.EntityId == entityId)
        {
            room.Player1.ConnectionId = "";
            room.Player1.Id = "";
        }
        else
        {
            room.Player2.ConnectionId = "";
            room.Player2.Id = "";
        }

        if (string.IsNullOrEmpty(entityId))
        {
            _game.RemoveRoom(capturedRoomName);
            await base.OnDisconnectedAsync(exception);
            return;
        }

        // Get IHubContext for use in timer callback (hub will be disposed by then)
        var hubContext = Context.GetHttpContext()!.RequestServices
            .GetRequiredService<IHubContext<CheckersHub>>();

        _game.StartDisconnectTimer(entityId, 60_000, async () =>
        {
            var r = _game.FindRoomByEntityId(entityId);
            if (r == null)
            {
                _logger.LogInformation("Room already gone for {eid}", entityId);
                return;
            }

            var rp = r.Player1.EntityId == entityId ? r.Player1 : r.Player2;
            if (!string.IsNullOrEmpty(rp.ConnectionId))
            {
                _logger.LogInformation("\u267b\ufe0f Player {eid} already reconnected \u2014 no action", entityId);
                return;
            }

            _logger.LogInformation("\u23f1\ufe0f Player {eid} timeout \u2014 ending room {room}", entityId, capturedRoomName);
            _game.MarkExpired(entityId);
            await hubContext.Clients.Group(capturedRoomName)
                .SendAsync("playerDisconnected", capturedRoomName);
            _game.TryAtomicRemoveRoom(capturedRoomName);
        });

        await base.OnDisconnectedAsync(exception);
    }

    private async Task MatchPlayers(PlayerInfo p1, PlayerInfo p2)
    {
        var roomName = _game.GenerateRoomName();
        _logger.LogInformation("\u26a1 MATCH: {p1} \u2194 {p2}", p1.PlayerName, p2.PlayerName);

        try
        {
            var host = Context.GetHttpContext()?.Request.Host.Host ?? "";
            bool isLocal = host == "localhost" || host == "127.0.0.1";

            if (isLocal)
            {
                p1.GamesEntryID = p2.GamesEntryID = 999999;
                p1.PrizeUSD = p2.PrizeUSD = 0;
                p1.GameID = p2.GameID = 999999;
            }
            else
            {
                var soap = Context.GetHttpContext()!.RequestServices.GetRequiredService<SoapService>();
                var entry = await soap.EntityEntryUpdate(p1.TokenId, p2.TokenId, 0);
                if (entry == null)
                {
                    _logger.LogWarning("MatchPlayers: SOAP returned null");
                    var p1Cid = string.IsNullOrEmpty(p1.ConnectionId) ? p1.Id : p1.ConnectionId;
                    var p2Cid = string.IsNullOrEmpty(p2.ConnectionId) ? p2.Id : p2.ConnectionId;
                    await Clients.Client(p1Cid).SendAsync("nameTaken");
                    await Clients.Client(p2Cid).SendAsync("nameTaken");
                    return;
                }
                p1.GamesEntryID = p2.GamesEntryID = entry.GamesEntryID;
                p1.PrizeUSD = p2.PrizeUSD = entry.PrizeUSD;
                p1.GameID = p2.GameID = entry.GamesEntryID;
            }

            var room = new GameRoom { RoomName = roomName, Player1 = p1, Player2 = p2 };
            _game.AddRoom(room);
            _game.UpsertGameState(roomName, "", 0, 0, 0);

            var p1ConnId = string.IsNullOrEmpty(p1.ConnectionId) ? p1.Id : p1.ConnectionId;
            var p2ConnId = string.IsNullOrEmpty(p2.ConnectionId) ? p2.Id : p2.ConnectionId;

            await Groups.AddToGroupAsync(p1ConnId, roomName);
            await Groups.AddToGroupAsync(p2ConnId, roomName);

            await Clients.Client(p1ConnId).SendAsync("joinedRoom", roomName);
            await Clients.Client(p2ConnId).SendAsync("joinedRoom", roomName);

            await Clients.Group(roomName).SendAsync("startGamebySocket", new[] { p1, p2 });

            _logger.LogInformation("\U0001f3ae ROOM CREATED: {room} ({p1} vs {p2})",
                roomName, p1.PlayerName, p2.PlayerName);
        }
        catch (Exception ex)
        {
            _logger.LogError("MatchPlayers error: {msg}", ex.Message);
        }
    }
}