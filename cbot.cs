using cAlgo.API;
using cAlgo.API.Internals;
using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Linq;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.FullAccess)]
    public class TelegramXAUUSDTrader : Robot
    {
        // ===================== PARAMETRI =====================

        [Parameter("Trade Label", DefaultValue = "TG_XAU")]
        public string TradeLabel { get; set; }

        [Parameter("Lot Size", Group = "Risk", DefaultValue = 0.01)]
        public double LotSize { get; set; }

        [Parameter("Stop Loss (pips)", Group = "Risk", DefaultValue = 300)]
        public int StopLossPips { get; set; }

        [Parameter("Take Profit (pips)", Group = "Risk", DefaultValue = 600)]
        public int TakeProfitPips { get; set; }

        [Parameter("Max Spread (pips)", Group = "Filters", DefaultValue = 30)]
        public double MaxSpreadPips { get; set; }

        [Parameter("Start Hour UTC", Group = "Filters", DefaultValue = 7)]
        public int StartHour { get; set; }

        [Parameter("End Hour UTC", Group = "Filters", DefaultValue = 20)]
        public int EndHour { get; set; }

        [Parameter("Max Signal Age (sec)", Group = "Filters", DefaultValue = 30)]
        public int MaxSignalAgeSeconds { get; set; }

        [Parameter("Market Tolerance (pips)", Group = "Entry", DefaultValue = 25)]
        public int MarketTolerancePips { get; set; }

        [Parameter("Enable Break Even", Group = "BE", DefaultValue = true)]
        public bool BreakEvenEnabled { get; set; }

        [Parameter("BE Trigger (pips)", Group = "BE", DefaultValue = 200)]
        public int BreakEvenTriggerPips { get; set; }

        [Parameter("BE Buffer (pips)", Group = "BE", DefaultValue = 5)]
        public int BreakEvenBufferPips { get; set; }

        [Parameter("Enable News Filter", Group = "News", DefaultValue = true)]
        public bool NewsFilterEnabled { get; set; }

        [Parameter("News File Path", Group = "News", DefaultValue = "C:\\Signals\\news.csv")]
        public string NewsFilePath { get; set; }

        [Parameter("News Block Minutes", Group = "News", DefaultValue = 10)]
        public int NewsBlockMinutes { get; set; }

        [Parameter("Signal File Path", DefaultValue = "C:\\Signals\\signal.json")]
        public string SignalFilePath { get; set; }

        [Parameter("Telegram Bot Token", Group = "Telegram", DefaultValue = "xxx")]
        public string TelegramBotToken { get; set; }

        [Parameter("Telegram Chat ID", Group = "Telegram", DefaultValue = "xxx")]
        public string TelegramChatId { get; set; }

        [Parameter("Max Loss ($)", DefaultValue = 5)]
        public double MaxLoss { get; set; }

        [Parameter("Check Interval (sec)", DefaultValue = 1)]
        public int CheckInterval { get; set; }

        // ===================== INTERNAL =====================
        private DateTime _lastSignalTime = DateTime.MinValue;
        private HttpClient _http;
        private string _lastSignalHash = "";

        // ===================== START =====================
        protected override void OnStart()
        {
            Print("🛡️ Global Loss Protection ATTIVA");
            Timer.Start(CheckInterval);

            if (string.IsNullOrEmpty(TelegramBotToken))
            {
                Print("❌ Configurazione Telegram non valida!");
                Stop();
                return;
            }
            
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(10);
            Print("🤖 Telegram XAUUSD Trader AVVIATO");
            SendTelegram("🤖 cBot AVVIATO su XAUUSD");
        }

        protected override void OnTimer()
        {
            double totalNetProfit = Positions.Sum(p => p.NetProfit);

            Print($"📊 Profit/Loss totale: {totalNetProfit}$");

            if (totalNetProfit <= -MaxLoss)
            {
                Print("🚨 MAX LOSS RAGGIUNTA → CHIUSURA TUTTE LE POSIZIONI");
                CloseAllPositions();
            }
        }

        private void CloseAllPositions()
        {
            foreach (var position in Positions)
            {
                ClosePosition(position);
            }
        }

        private string GetFileHash(string content)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(content));
                return BitConverter.ToString(hash);
            }
        }


        // ===================== TICK =====================
        protected override void OnTick()
        {
            if (SymbolName != "XAUUSD")
                return;

            CheckBreakEven();
            ReadSignal();
        }

        // ===================== SIGNAL =====================
        private void ReadSignal()
        {
            if (!File.Exists(SignalFilePath))
                return;

            string json = File.ReadAllText(SignalFilePath);
            string currentHash = GetFileHash(json);  

            if (currentHash == _lastSignalHash)
            return; // 🔇 NIENTE LOG, NIENTE LETTURA  

            _lastSignalHash = currentHash;

            Print("📄 Nuovo segnale rilevato");

            SignalData signal;

            try
            {
                signal = JsonSerializer.Deserialize<SignalData>(
                    File.ReadAllText(SignalFilePath));
                Print($"🧪 DEBUG JSON → Action:{signal.Action} | Low:{signal.EntryLow} | High:{signal.EntryHigh} | Time:{signal.Timestamp}");
            }
            catch
            {
                Print("❌ Errore lettura JSON");
                return;
            }

            Print("📄 signal.json letto");

            if (signal == null || signal.Timestamp <= _lastSignalTime)
            {
                Print($"⏩ Segnale già processato Timestamp: {signal.Timestamp} e lastsignaltime: {_lastSignalTime}");
                SendTelegram($"⏩ Segnale già processato Timestamp: {signal.Timestamp} e lastsignaltime: {_lastSignalTime}");
                return;
            }

            double age = (Server.Time - signal.Timestamp).TotalSeconds;
            Print($"⏱️ Età segnale: {age:F1} sec");

            bool isExpired = age > MaxSignalAgeSeconds;

            _lastSignalTime = signal.Timestamp;

            TradeType tradeType =
                signal.Action == "BUY" ? TradeType.Buy : TradeType.Sell;

            OpenTrade(tradeType, signal, isExpired);

            double volume = Symbol.QuantityToVolumeInUnits(LotSize);

            // ===================== RANGE SIGNAL =====================
            if (signal.EntryLow.HasValue && signal.EntryHigh.HasValue)
            {
                double entryNear, entryFar;

                if (tradeType == TradeType.Buy)
                {
                    entryNear = Math.Max(signal.EntryLow.Value, signal.EntryHigh.Value);
                    entryFar  = Math.Min(signal.EntryLow.Value, signal.EntryHigh.Value);
                }
                else
                {
                    entryNear = Math.Min(signal.EntryLow.Value, signal.EntryHigh.Value);
                    entryFar  = Math.Max(signal.EntryLow.Value, signal.EntryHigh.Value);
                }

                double currentPrice = tradeType == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
                double distancePips = Math.Abs(currentPrice - entryNear) / Symbol.PipSize;

                Print($"📏 RANGE | Near:{entryNear} Far:{entryFar} Dist:{distancePips:F1} pips");

                // 🔥 MARKET SE SEGNALE TARDIVO MA VICINO
                if (distancePips <= 50)
                {
                    ExecuteMarketOrder(
                        tradeType,
                        SymbolName,
                        volume,
                        TradeLabel,
                        StopLossPips,
                        TakeProfitPips
                    );

                    Print($"🚀 MARKET {tradeType} (late signal {distancePips:F1} pips)");
                    SendTelegram($"🚀 MARKET {tradeType} XAUUSD");
                }
                else
                {
                    PlaceLimitOrder(tradeType,SymbolName,volume,entryNear,TradeLabel,StopLossPips,TakeProfitPips);

                    Print($"🧲 LIMIT {tradeType} @ {entryNear}");
                    SendTelegram($"🧲 LIMIT {tradeType} XAUUSD @ {entryNear}");
                }

                // 📍 SECONDO ORDINE SEMPRE LIMIT
                PlaceLimitOrder(tradeType,SymbolName,volume,entryFar,TradeLabel + "_2",StopLossPips,TakeProfitPips);

                Print($"📌 Secondo LIMIT {tradeType} @ {entryFar}");
                SendTelegram($"📌 Secondo LIMIT {tradeType} @ {entryFar}");

                return;
            }


        }

        // ===================== OPEN TRADE =====================
        private void OpenTrade(TradeType tradeType, SignalData signal, bool isExpired)
        {
            Print($"📊 Nuovo segnale {tradeType}");

            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0)
            {
                Print("❌ Trade già aperto");
                return;
            }

            double volume = Symbol.QuantityToVolumeInUnits(LotSize);

            double currentPrice = tradeType == TradeType.Buy ? Symbol.Ask : Symbol.Bid;

            // ================= SINGLE PRICE SIGNAL =================
            if (signal.EntryPrice.HasValue)
            {
                double distance = Math.Abs(currentPrice - signal.EntryPrice.Value) / Symbol.PipSize;

                Print($"📏 Distanza prezzo: {distance:F1} pips - PipSize : {Symbol.PipSize}");

                if (distance <= 50)
                {
                    ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, StopLossPips, TakeProfitPips);
                    Print("🔥 MARKET (single price)");
                }
                else
                {
                    PlaceLimitOrder(tradeType, SymbolName, volume, signal.EntryPrice.Value, TradeLabel, StopLossPips, TakeProfitPips);
                    Print("🟡 LIMIT (single price)");
                }

                return;
            }

            Print("❌ Segnale non valido");
        }


        // ===================== BREAK EVEN =====================
        private void CheckBreakEven()
        {
            if (!BreakEvenEnabled)
                return;

            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                double profit =
                    pos.TradeType == TradeType.Buy
                        ? (Symbol.Bid - pos.EntryPrice) / Symbol.PipSize
                        : (pos.EntryPrice - Symbol.Ask) / Symbol.PipSize;

                if (profit < BreakEvenTriggerPips)
                    continue;

                double newSL =
                    pos.TradeType == TradeType.Buy
                        ? pos.EntryPrice + BreakEvenBufferPips * Symbol.PipSize
                        : pos.EntryPrice - BreakEvenBufferPips * Symbol.PipSize;

                if (pos.StopLoss != null &&
                    ((pos.TradeType == TradeType.Buy && pos.StopLoss >= newSL) ||
                     (pos.TradeType == TradeType.Sell && pos.StopLoss <= newSL)))
                    continue;

                ModifyPosition(pos, newSL, pos.TakeProfit);
                Print("🟢 BREAK EVEN ATTIVATO");
                SendTelegram("🟢 Break Even attivato su XAUUSD");
            }
        }

        // ===================== NEWS =====================
        private bool IsNewsTime()
        {
            if (!File.Exists(NewsFilePath))
                return false;

            foreach (var line in File.ReadAllLines(NewsFilePath))
            {
                if (DateTime.TryParse(line, out DateTime news))
                {
                    if (Math.Abs((Server.Time - news).TotalMinutes) <= NewsBlockMinutes)
                        return true;
                }
            }
            return false;
        }

        // ===================== TELEGRAM =====================
        private async void SendTelegram(string message)
        {
            try 
            { 
                string url = $"https://api.telegram.org/bot{TelegramBotToken}/sendMessage";
                var payload = new { chat_id = TelegramChatId, text = message };
                var json = JsonSerializer.Serialize(payload);
                var response = await _http.PostAsync(url, 
                    new StringContent(json, Encoding.UTF8, "application/json"));
                
                if (!response.IsSuccessStatusCode)
                {
                    string error = await response.Content.ReadAsStringAsync();
                    Print($"❌ Telegram error: {error}");
                }
            }
            catch (Exception ex) 
            { 
                Print($"❌ Telegram exception: {ex.Message}");
            }
        }

        // ===================== DATA =====================
        private class SignalData
        {
            [JsonPropertyName("action")]
            public string Action { get; set; }

            [JsonPropertyName("entry_low")]
            public double? EntryLow { get; set; }

            [JsonPropertyName("entry_high")]
            public double? EntryHigh { get; set; }

            [JsonPropertyName("entry_price")]
            public double? EntryPrice { get; set; }

            [JsonPropertyName("timestamp")]
            public DateTime Timestamp { get; set; }
        }

        protected override void OnStop()
        {

            Timer.Stop();
            Print("🛑 Global Loss Protection DISATTIVATA");

            _http?.Dispose();
            SendTelegram("🛑 cBot ARRESTATO");
        }

        private void Log(string level, string message)
        {
            Print($"[{Server.Time:HH:mm:ss}] {level} {message}");
        }
    }
}
