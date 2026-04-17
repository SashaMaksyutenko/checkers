namespace CheckersGame.Models
{
    public class PlayerInfo
    {
        public string Id { get; set; } = "";           // legacy SignalR connection ID
        public string ConnectionId { get; set; } = ""; // current connection ID
        public string PlayerName { get; set; } = "";
        public string TokenId { get; set; } = "";
        public string EntityId { get; set; } = "";
        public string CountryName { get; set; } = "";
        public string Status { get; set; } = "";
        public double BetUsd { get; set; }
        public int GameID { get; set; } = 2;
        public int GamesEntryID { get; set; }
        public double PrizeUSD { get; set; }
        public int IsBot { get; set; }
        public string? InviteRoom { get; set; }
    }
}