using System.Text;
using System.Linq;
using System.Text.Json;
using CheckersGame.Models;

namespace CheckersGame.Services;

public class SoapService
{
    private readonly string _serverUrl;
    private readonly int _defaultGameId;
    private readonly HttpClient _httpClient;
    private readonly ILogger<SoapService> _logger;

    public SoapService(IConfiguration config, ILogger<SoapService> logger)
    {
        _serverUrl = config["ServerUrl"]
            ?? "http://isapi.mekashron.com/SmartWinners/player1.dll/soap/IPlayer1";
        _defaultGameId = int.TryParse(config["GameID"], out var g) ? g : 2;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _logger = logger;
    }

    // ── Generic SOAP call ─────────────────────────────────────────────────
    private async Task<JsonElement?> CallAsync(string body)
    {
        try
        {
            _logger.LogInformation("SOAP → {url}", _serverUrl);
            var content = new StringContent(body, Encoding.UTF8, "text/xml");
            var response = await _httpClient.PostAsync(_serverUrl, content);

            _logger.LogInformation("SOAP ← HTTP {status}", response.StatusCode);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("SOAP HTTP error: {status}", response.StatusCode);
                return null;
            }

            var xml = await response.Content.ReadAsStringAsync();
            var start = xml.IndexOf('{');
            var end = xml.LastIndexOf('}');
            if (start < 0 || end < 0)
            {
                _logger.LogWarning("SOAP: no JSON found in response");
                return null;
            }
            var json = xml.Substring(start, end - start + 1);
            // 🔧 Sanitize: remove raw CR/LF inside JSON strings that break the parser
            json = System.Text.RegularExpressions.Regex.Replace(json, @"(?<!\\)\r", "\\r");
            json = System.Text.RegularExpressions.Regex.Replace(json, @"(?<!\\)\n", "\\n");
            // Remove any remaining raw control characters
            json = new string(json.Where(ch => ch >= ' ' || ch == '\t').ToArray());
            _logger.LogInformation("SOAP JSON: {json}", json);
            try { return JsonSerializer.Deserialize<JsonElement>(json); }
            catch (Exception parseEx) 
            {
                _logger.LogError("SOAP JSON parse error: {msg}", parseEx.Message);
                return null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("SOAP error: {msg}", ex.Message);
            return null;
        }
    }

    // ── XML escaping ──────────────────────────────────────────────────────
    private static string EscapeXml(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return System.Security.SecurityElement.Escape(text);
    }

    // 🔧 FIX: gameId=0 treated same as null — always use _defaultGameId if 0 or null
    private int ResolveGameId(int? gameId)
        => (gameId == null || gameId == 0) ? _defaultGameId : gameId.Value;

    // ── Entity_Get ────────────────────────────────────────────────────────
    public async Task<JsonElement?> EntityGet(string tokenId, int? gameId = null)
    {
        int gid = ResolveGameId(gameId);
        var escapedTokenId = EscapeXml(tokenId);
        _logger.LogInformation("EntityGet: token={token}, gameId={gid}", tokenId, gid);

        var soap = $@"<env:Envelope xmlns:env=""http://www.w3.org/2003/05/soap-envelope""
            xmlns:ns1=""urn:Player1.Intf-IPlayer1"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema""
            xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:enc=""http://www.w3.org/2003/05/soap-encoding""
            xmlns:ns2=""urn:CommonWSTypes"">
            <env:Body>
            <ns1:Entity_Get env:encodingStyle=""http://www.w3.org/2003/05/soap-encoding"">
            <tokenID xsi:type=""xsd:string"">{escapedTokenId}</tokenID>
            <gameID xsi:type=""xsd:int"">{gid}</gameID>
            <Fields enc:itemType=""xsd:string"" enc:arraySize=""2"" xsi:type=""ns2:ArrayOfString"">
            <item xsi:type=""xsd:string"">e.EntityId</item>
            <item xsi:type=""xsd:string"">c.countryname</item>
            </Fields>
            </ns1:Entity_Get>
            </env:Body>
            </env:Envelope>";
        return await CallAsync(soap);
    }

    // ── Entity_Entry_Update ───────────────────────────────────────────────
    public async Task<EntryUpdateResult?> EntityEntryUpdate(
        string token1, string token2, int entryId, string? winnerId = null, int? gameId = null)
    {
        int gid = ResolveGameId(gameId);
        var escapedToken1 = EscapeXml(token1);
        var escapedToken2 = EscapeXml(token2);
        var escapedWinnerId = EscapeXml(winnerId);
        _logger.LogInformation("EntityEntryUpdate: t1={t1}, t2={t2}, entryId={eid}, gameId={gid}, winner={w}",
            token1, token2, entryId, gid, winnerId);

        string namesArray = winnerId != null
            ? $@"<NamesArray enc:itemType=""xsd:string"" enc:arraySize=""1"" xsi:type=""ns2:ArrayOfString"">
               <item xsi:type=""xsd:string"">won_EntityId</item></NamesArray>
               <ValuesArray enc:itemType=""xsd:string"" enc:arraySize=""1"" xsi:type=""ns2:ArrayOfString"">
               <item xsi:type=""xsd:string"">{escapedWinnerId}</item></ValuesArray>"
            : @"<NamesArray xsi:nil=""true"" xsi:type=""ns2:ArrayOfString""/>
               <ValuesArray xsi:nil=""true"" xsi:type=""ns2:ArrayOfString""/>";

        var soap = $@"<env:Envelope xmlns:env=""http://www.w3.org/2003/05/soap-envelope""
            xmlns:ns1=""urn:Player1.Intf-IPlayer1"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema""
            xmlns:enc=""http://www.w3.org/2003/05/soap-encoding"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance""
            xmlns:ns2=""urn:CommonWSTypes"">
            <env:Body>
            <ns1:Entity_Entry_Update env:encodingStyle=""http://www.w3.org/2003/05/soap-encoding"">
            <TokenIds enc:itemType=""xsd:string"" enc:arraySize=""2"" xsi:type=""ns2:ArrayOfString"">
            <item xsi:type=""xsd:string"">{escapedToken1}</item>
            <item xsi:type=""xsd:string"">{escapedToken2}</item>
            </TokenIds>
            <gameID xsi:type=""xsd:int"">{gid}</gameID>
            <games_entryID xsi:type=""xsd:int"">{entryId}</games_entryID>
            {namesArray}
            </ns1:Entity_Entry_Update>
            </env:Body>
            </env:Envelope>";

        var result = await CallAsync(soap);
        if (result == null) return null;
        var ret = result.Value;
        if (!ret.TryGetProperty("ResultCode", out var rc) || rc.GetInt32() != 0)
        {
            _logger.LogWarning("EntityEntryUpdate failed: {r}", ret.ToString());
            return null;
        }
        return new EntryUpdateResult
        {
            GamesEntryID = ret.TryGetProperty("games_entryID", out var eid) ? eid.GetInt32() : 0,
            PrizeUSD = ret.TryGetProperty("prizeUSD", out var p) ? p.GetDouble() : 0
        };
    }

    // ── Entity_Entry_Log ──────────────────────────────────────────────────
    public async Task EntityEntryLog(string tokenId, int status)
    {
        // 🔧 FIX: skip if tokenId is empty or mock bot token
        if (string.IsNullOrEmpty(tokenId) || tokenId == "bot-token")
        {
            _logger.LogInformation("EntityEntryLog skipped for empty/bot token");
            return;
        }

        var escapedTokenId = EscapeXml(tokenId);
        _logger.LogInformation("EntityEntryLog: token={token}, status={status}", tokenId, status);

        var soap = $@"<env:Envelope xmlns:env=""http://www.w3.org/2003/05/soap-envelope""
            xmlns:ns1=""urn:Player1.Intf-IPlayer1"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema""
            xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:enc=""http://www.w3.org/2003/05/soap-encoding"">
            <env:Body>
            <ns1:Entity_Entry_Log env:encodingStyle=""http://www.w3.org/2003/05/soap-encoding"">
            <tokenID xsi:type=""xsd:string"">{escapedTokenId}</tokenID>
            <status xsi:type=""xsd:int"">{status}</status>
            </ns1:Entity_Entry_Log>
            </env:Body>
            </env:Envelope>";
        await CallAsync(soap);
    }

    // ── Bot_Get ───────────────────────────────────────────────────────────
    public async Task<JsonElement?> BotGet(string tokenId, double betUsd, int? gameId = null)
    {
        int gid = ResolveGameId(gameId);
        var escapedTokenId = EscapeXml(tokenId);
        _logger.LogInformation("BotGet: token={token}, betUsd={bet}, gameId={gid}", tokenId, betUsd, gid);

        var soap = $@"<env:Envelope xmlns:env=""http://www.w3.org/2003/05/soap-envelope""
            xmlns:ns1=""urn:Player1.Intf-IPlayer1"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema""
            xmlns:enc=""http://www.w3.org/2003/05/soap-encoding"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"">
            <env:Body>
            <ns1:Bot_Get env:encodingStyle=""http://www.w3.org/2003/05/soap-encoding"">
            <GameId xsi:type=""xsd:int"">{gid}</GameId>
            <betUSD xsi:type=""xsd:double"">{betUsd}</betUSD>
            <count xsi:type=""xsd:int"">1</count>
            <tokenID xsi:type=""xsd:string"">{escapedTokenId}</tokenID>
            </ns1:Bot_Get>
            </env:Body>
            </env:Envelope>";
        return await CallAsync(soap);
    }
}