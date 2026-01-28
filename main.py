import re
import json
import os
import asyncio
from datetime import datetime, timezone

from telethon import TelegramClient, events

# ==================================================
# CONFIG
# ==================================================

API_ID = xxx            # <-- INSERISCI API ID
API_HASH = "xxx"      # <-- INSERISCI API HASH
SESSION_NAME = "tg_session"

OUTPUT_FILE = r"C:\Signals\signal.json"

# 🧪 CANALE DI TEST (scrivi TU)
TEST_CHAT = "testsegnaliforex"

TEST_GROUP = "testsegnaliforex"  # username o ID

# 📡 CANALI REALI (scrivono altri)
SIGNAL_CHANNELS = [
    "xxx"
]

# ==================================================
# REGEX
# ==================================================

def normalize(text: str) -> str:
    text = text.lower()
    for ch in ["📉", "📈", "@", "entry", "now", ":", "-", "–", "/", "\\", "|"]:
        text = text.replace(ch, " ")
    return " ".join(text.split())

    
def extract_action(text: str):
    if "buy" in text:
        return "BUY"
    if "sell" in text:
        return "SELL"
    return None
    
def extract_prices(text: str):
    return [float(n) for n in re.findall(r"\d+(?:\.\d+)?", text)]


# ==================================================
# UTILS
# ==================================================

def log(msg):
    now = datetime.now().strftime("%H:%M:%S")
    print(f"[{now}] {msg}")

def write_json(data):
    with open(OUTPUT_FILE, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    log("✅ signal.json scritto:")
    log(json.dumps(data, indent=2))

# ==================================================
# TELEGRAM CLIENT
# ==================================================

client = TelegramClient(SESSION_NAME, API_ID, API_HASH)

# ==================================================
# HANDLER TEST (MESSAGGI SCRITTI DA TE)
# ==================================================

@client.on(events.NewMessage)
async def handler(event):
    if not event.chat:
        return

    chat = event.chat
    chat_type = type(chat).__name__
    username = getattr(chat, "username", "") or ""
    title = getattr(chat, "title", "") or ""

    print(f"📨 Chat type: {chat_type} | title: {title} | username: {username}")

    if title.lower() == TEST_CHAT.lower():
        print("✅ MESSAGGIO DAL GRUPPO TEST")
        print(event.message.text)
        
        await process_message(event, source="LIVE")

# ==================================================
# HANDLER LIVE (MESSAGGI DEI CANALI SEGNALI)
# ==================================================

@client.on(events.NewMessage(chats=SIGNAL_CHANNELS, incoming=True))
async def live_handler(event):
    await process_message(event, source="LIVE")

# ==================================================
# PARSING LOGIC
# ==================================================

async def process_message(event, source):
    text = event.message.text
    if not text:
        return

    chat = event.chat
    chat_username = getattr(chat, "username", "")
    chat_title = getattr(chat, "title", "")

    log(f"📩 Messaggio da: {chat_title or chat_username}")

    # ===================== 1️⃣ SE ARRIVA DA CANALE WHITELIST =====================
    if chat_username in SIGNAL_CHANNELS:
        log("➡️ Canale WHITELIST → inoltro al gruppo TEST")

        try:
            await event.client.send_message(
                TEST_GROUP,
                f"📡 SEGNALE INOLTRATO DA @{chat_username}\n\n{text}"
            )
            log("✅ Inoltrato correttamente")
        except Exception as e:
            log(f"❌ Errore inoltro: {e}")

        return  # ⛔ STOP QUI, NIENTE PARSING

    # ===================== 2️⃣ SOLO IL GRUPPO TEST PARSA =====================
    if chat_username != TEST_GROUP:
        log("⏭️ Chat non autorizzata al parsing")
        return

    log("🧪 Parsing dal gruppo TEST")

    # 🔽 QUI ENTRA LA FUNZIONE DI PARSING CHE ABBIAMO GIÀ FATTO
    await parse_and_write_signal(text)
    
    
async def parse_and_write_signal(text):
    text_norm = normalize(text)
    action = extract_action(text_norm)

    if not action:
        log("❌ BUY/SELL non trovato")
        return

    prices = extract_prices(text_norm)

    if not prices:
        log("❌ Nessun prezzo trovato")
        return

    if len(prices) == 1:
        signal = {
            "symbol": "XAUUSD",
            "action": action,
            "entry_price": prices[0],
            "timestamp": datetime.utcnow().isoformat() + "Z"
        }
        log(f"✅ SINGLE → {signal}")
    else:
        signal = {
            "symbol": "XAUUSD",
            "action": action,
            "entry_low": min(prices),
            "entry_high": max(prices),
            "timestamp": datetime.utcnow().isoformat() + "Z"
        }
        log(f"✅ RANGE → {signal}")

    write_json(signal)
    log("💾 signal.json aggiornato")


# ==================================================
# START
# ==================================================

async def main():
    log("🤖 Telegram → JSON avviato")
    log(f"🧪 Gruppo TEST: {TEST_CHAT}")
    log(f"📡 Canali LIVE: {SIGNAL_CHANNELS}")

    if not os.path.exists(os.path.dirname(OUTPUT_FILE)):
        os.makedirs(os.path.dirname(OUTPUT_FILE))

    await client.start()
    await client.run_until_disconnected()

if __name__ == "__main__":
    asyncio.run(main())
