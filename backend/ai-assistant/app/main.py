import os
from typing import Optional

import httpx
from fastapi import FastAPI, HTTPException
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, Field


app = FastAPI(title="Neon Assistant", version="0.1.0")

allowed_origins = [
    origin.strip()
    for origin in os.getenv("ALLOWED_ORIGINS", "http://localhost:5173").split(",")
    if origin.strip()
]
app.add_middleware(
    CORSMiddleware,
    allow_origins=allowed_origins,
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)


class ChatRequest(BaseModel):
    message: str = Field(min_length=1, max_length=4000)
    history: list[dict] = Field(default_factory=list, max_length=30)


class ChatResponse(BaseModel):
    reply: str


def fallback_reply(message: str) -> str:
    text = message.lower()
    if any(word in text for word in ("balance", "available funds")):
        return "I can help you find account balances. Open the Balance page for current account and available-balance details."
    if any(word in text for word in ("payment", "pay", "transfer")):
        return "For a payment, open Payments, enter the payee and amount, and review the payment before submitting."
    if "card" in text:
        return "For card activity, open Card Activity. Card payment demonstrations are available from Card Payment Entry."
    if "fund" in text:
        return "To add funds, open Fund Account and follow the funding instructions."
    if any(word in text for word in ("hello", "hi", "hey")):
        return "Hello, I’m Neon. I can point you to account, payment, card, and funding features."
    return "I’m Neon. Tell me whether you need help with balances, payments, cards, or funding."


@app.get("/health")
async def health() -> dict:
    return {"status": "ok"}


@app.post("/chat", response_model=ChatResponse)
async def chat(request: ChatRequest) -> ChatResponse:
    api_key = os.getenv("OPENAI_API_KEY")
    if not api_key:
        return ChatResponse(reply=fallback_reply(request.message))

    base_url = os.getenv("OPENAI_BASE_URL", "https://api.openai.com/v1").rstrip("/")
    model = os.getenv("OPENAI_MODEL", "gpt-4o-mini")
    messages = [
        {
            "role": "system",
            "content": (
                "You are Neon, a helpful assistant for a neobank demo. "
                "Be concise, and never claim to have performed banking actions."
            ),
        },
        *[
            {"role": item.get("role", "user"), "content": item.get("content", "")}
            for item in request.history
            if item.get("role") in ("user", "assistant") and item.get("content")
        ],
        {"role": "user", "content": request.message},
    ]

    try:
        async with httpx.AsyncClient(timeout=30) as client:
            response = await client.post(
                f"{base_url}/chat/completions",
                headers={"Authorization": f"Bearer {api_key}"},
                json={"model": model, "messages": messages},
            )
            response.raise_for_status()
            data = response.json()
            reply = data["choices"][0]["message"]["content"]
    except (httpx.HTTPError, KeyError, IndexError, TypeError) as exc:
        raise HTTPException(status_code=502, detail="The configured AI provider could not complete the request.") from exc

    return ChatResponse(reply=reply)
