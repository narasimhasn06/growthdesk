"""Talking to the language model: Gemini by default, Claude by config, over plain HTTP.

The Python twin of the CRM's GrowthDeskChatClient, with the same settings, default models and price list, so an AI
call costs and counts the same whichever service makes it. The agents (Day 26) will all go through `Llm.ask`.
"""

import logging
import time
from collections import deque
from dataclasses import dataclass

import httpx

from .config import CLAUDE_DEFAULT, GEMINI_DEFAULT, Settings
from .errors import Problem

log = logging.getLogger("agents.llm")

PRICES = {"Gemini": (0.10, 0.40), "Claude": (1.00, 5.00)}  # US dollars per million tokens: in, out


@dataclass(frozen=True)
class Answer:
    text: str
    input_tokens: int
    output_tokens: int
    cost_usd: float
    ms: int


class Llm:
    def __init__(self, http: httpx.AsyncClient, settings: Settings, clock=time.monotonic):
        self._http = http
        self._s = settings
        self._clock = clock
        self._calls: deque[float] = deque()  # when each call in the last hour was made

    @property
    def provider(self) -> str:
        """"Gemini", "Claude", or "" when AI is off (no provider, or no key for it)."""
        name = self._s.ai_provider.strip().lower()
        if name == "gemini" and self._s.gemini_api_key.get_secret_value():
            return "Gemini"
        if name == "claude" and self._s.anthropic_api_key.get_secret_value():
            return "Claude"
        return ""

    @property
    def model(self) -> str:
        if not self.provider:
            return ""
        return self._s.ai_model or (CLAUDE_DEFAULT if self.provider == "Claude" else GEMINI_DEFAULT)

    async def ask(self, system: str, user: str, max_tokens: int = 400) -> Answer:
        if not self.provider:
            raise Problem(409, "AI is off: set AI_PROVIDER and its API key.")
        self._take_slot()
        started = self._clock()
        call = self._claude if self.provider == "Claude" else self._gemini
        try:
            text, tokens_in, tokens_out = await call(system, user, max_tokens)
        except httpx.HTTPStatusError as e:
            # The provider's own message stays in the log; the user gets the status only
            log.warning("%s answered %s: %s", self.provider, e.response.status_code, e.response.text[:200])
            raise Problem(502, f"{self.provider} answered {e.response.status_code}. Try again in a minute.") from e
        except (httpx.HTTPError, ValueError) as e:
            log.warning("%s failed: %s", self.provider, type(e).__name__)
            raise Problem(502, f"{self.provider} didn't give a usable answer. Try again in a minute.") from e
        if not text.strip():
            raise Problem(502, f"{self.provider} gave an empty answer.")
        cost = self._cost(tokens_in, tokens_out)
        ms = round((self._clock() - started) * 1000)
        used = (self.provider, self.model, tokens_in, tokens_out, cost, ms)
        log.info("AI %s %s: %d in, %d out, about $%.6f, %d ms", *used)
        return Answer(text.strip(), tokens_in, tokens_out, cost, ms)

    def _take_slot(self) -> None:
        now = self._clock()
        while self._calls and now - self._calls[0] >= 3600:
            self._calls.popleft()
        if len(self._calls) >= self._s.ai_calls_per_hour:
            raise Problem(429, "The agents have used this hour's AI calls. Try again later.")
        self._calls.append(now)

    def _cost(self, tokens_in: int, tokens_out: int) -> float:
        default_in, default_out = PRICES[self.provider]
        price_in = self._s.ai_input_usd_per_million or default_in
        price_out = self._s.ai_output_usd_per_million or default_out
        return round((tokens_in * price_in + tokens_out * price_out) / 1_000_000, 6)

    async def _gemini(self, system: str, user: str, max_tokens: int) -> tuple[str, int, int]:
        res = await self._http.post(
            f"https://generativelanguage.googleapis.com/v1beta/models/{self.model}:generateContent",
            headers={"x-goog-api-key": self._s.gemini_api_key.get_secret_value()},
            json={
                "systemInstruction": {"parts": [{"text": system}]},
                "contents": [{"role": "user", "parts": [{"text": user}]}],
                # Room for the model's own thinking on top of the answer
                "generationConfig": {"maxOutputTokens": max_tokens + 1024, "temperature": 0.2},
            },
            timeout=30,
        )
        res.raise_for_status()
        data = res.json()
        candidates = data.get("candidates") or [{}]
        parts = candidates[0].get("content", {}).get("parts", [])
        text = "".join(p.get("text", "") for p in parts if not p.get("thought"))
        usage = data.get("usageMetadata", {})
        # Thinking tokens are billed as output
        out = usage.get("candidatesTokenCount", 0) + usage.get("thoughtsTokenCount", 0)
        return text, usage.get("promptTokenCount", 0), out

    async def _claude(self, system: str, user: str, max_tokens: int) -> tuple[str, int, int]:
        res = await self._http.post(
            "https://api.anthropic.com/v1/messages",
            headers={"x-api-key": self._s.anthropic_api_key.get_secret_value(), "anthropic-version": "2023-06-01"},
            json={
                "model": self.model,
                "max_tokens": max_tokens,
                "system": system,
                "messages": [{"role": "user", "content": user}],
            },
            timeout=30,
        )
        res.raise_for_status()
        data = res.json()
        text = "".join(b.get("text", "") for b in data.get("content", []) if b.get("type") == "text")
        usage = data.get("usage", {})
        return text, usage.get("input_tokens", 0), usage.get("output_tokens", 0)
