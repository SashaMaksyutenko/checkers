namespace CheckersGame.Models
{
    public class GameRoom
    {
        public string RoomName { get; set; } = "";
        public PlayerInfo Player1 { get; set; } = new();
        public PlayerInfo Player2 { get; set; } = new();
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? DisconnectedEntityId { get; set; }
        public int CurrentPlayer { get; set; } = 0;
        public bool IsBotGame { get; set; } = false;
    }
}