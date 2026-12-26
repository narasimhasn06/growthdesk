"""Talking to the language model: Gemini by default, Claude by config, over plain HTTP.

The Python twin of the CRM's GrowthDeskChatClient, with the same settings, default models and price list, so an AI
call costs and counts the same whichever service makes it. The agents (Day 26) will all go through `Llm.ask`.
"""

import asyncio
import logging
import time
from collections import deque
from dataclasses import dataclass

import httpx

from .config import CLAUDE_CHECKER, CLAUDE_DEFAULT, GEMINI_CHECKER, GEMINI_DEFAULT, Settings
from .errors import Problem

log = logging.getLogger("agents.llm")

# US dollars per million tokens (in, out), from the providers' price pages on 26 Dec 2026. gemini-3.6-flash is at its
# price from 1 Jan 2027 (half of it until then). The same list as AiCost in the CRM.
PRICES = {
    GEMINI_DEFAULT: (0.30, 2.50), GEMINI_CHECKER: (0.25, 1.50), "gemini-3.6-flash": (1.50, 7.50),
    CLAUDE_DEFAULT: (0.10, 0.50), CLAUDE_CHECKER: (2.00, 10.00),
}

BUSY = (503, 529)  # the model is overloaded for a moment (529 is Claude's); a 429 is our own quota, so it isn't retried
WAITS = (1, 3)  # seconds before the second and the third try
PATIENCE = 15  # seconds after which a slow "busy" is given up on, because someone is waiting at the page


@dataclass(frozen=True)
class Answer:
    text: str
    input_tokens: int
    output_tokens: int
    cost_usd: float
    ms: int


def provider_problem(provider: str, e: Exception) -> Problem:
    """The provider's own message stays in the log; the user gets the status only."""
    if isinstance(e, httpx.HTTPStatusError):
        log.warning("%s answered %s: %s", provider, e.response.status_code, e.response.text[:200])
        return Problem(502, f"{provider} answered {e.response.status_code}. Try again in a minute.")
    log.warning("%s failed: %s", provider, type(e).__name__)
    return Problem(502, f"{provider} didn't give a usable answer. Try again in a minute.")


async def post(http: httpx.AsyncClient, url: str, **request) -> httpx.Response:
    """A POST to an AI provider, tried again when the model is busy. A failed call isn't billed or counted again."""
    started = time.monotonic()
    for wait in WAITS:
        res = await http.post(url, **request)
        if res.status_code not in BUSY or time.monotonic() - started > PATIENCE:
            break
        log.info("%s is busy (%s), trying again in %s s", res.request.url.host, res.status_code, wait)
        await asyncio.sleep(wait)
    else:
        res = await http.post(url, **request)
    res.raise_for_status()
    return res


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

    @property
    def checker_model(self) -> str:
        """The second model, for the checker; "" when AI or the checker is off."""
        chosen = self._s.ai_checker_model.strip()
        if not self.provider or chosen.lower() == "off":
            return ""
        return chosen or (CLAUDE_CHECKER if self.provider == "Claude" else GEMINI_CHECKER)

    async def ask(
        self, system: str, user: str, max_tokens: int = 400, json_answer: bool = False, model: str = "",
        think_little: bool = False, timeout: int = 30,
    ) -> Answer:
        """`model` names another model of the same provider for this one call. `think_little` keeps a Gemini model from
        thinking for half a minute before a small answer."""
        if not self.provider:
            raise Problem(409, "AI is off: set AI_PROVIDER and its API key.")
        model = model or self.model
        self.take_slot()
        started = self._clock()
        call = self._claude if self.provider == "Claude" else self._gemini
        try:
            text, tokens_in, tokens_out = await call(
                model, system, user, max_tokens, json_answer, think_little, timeout)
        except (httpx.HTTPError, ValueError) as e:
            raise provider_problem(self.provider, e) from e
        if not text.strip():
            raise Problem(502, f"{self.provider} gave an empty answer.")
        cost = self._cost(model, tokens_in, tokens_out)
        ms = round((self._clock() - started) * 1000)
        used = (self.provider, model, tokens_in, tokens_out, cost, ms)
        log.info("AI %s %s: %d in, %d out, about $%.6f, %d ms", *used)
        return Answer(text.strip(), tokens_in, tokens_out, cost, ms)

    def take_slot(self) -> None:
        now = self._clock()
        while self._calls and now - self._calls[0] >= 3600:
            self._calls.popleft()
        if len(self._calls) >= self._s.ai_calls_per_hour:
            raise Problem(429, "The agents have used this hour's AI calls. Try again later.")
        self._calls.append(now)

    def _cost(self, model: str, tokens_in: int, tokens_out: int) -> float:
        fallback = CLAUDE_DEFAULT if self.provider == "Claude" else GEMINI_DEFAULT
        price_in, price_out = PRICES.get(model, PRICES[fallback])
        if model == self.model:  # the two settings are the main model's price
            price_in = self._s.ai_input_usd_per_million or price_in
            price_out = self._s.ai_output_usd_per_million or price_out
        return round((tokens_in * price_in + tokens_out * price_out) / 1_000_000, 6)

    async def _gemini(
        self, model: str, system: str, user: str, max_tokens: int, json_answer: bool, think_little: bool, timeout: int
    ) -> tuple[str, int, int]:
        # Room for the model's own thinking on top of the answer
        config = {"maxOutputTokens": max_tokens + 1024}
        if model == self.model:  # some of the newer models refuse a temperature
            config["temperature"] = 0.2
        if think_little and not model.startswith(("gemini-1", "gemini-2")):  # those answer 400 to it
            config["thinkingConfig"] = {"thinkingLevel": "LOW"}
        if json_answer:
            config["responseMimeType"] = "application/json"
        res = await post(
            self._http,
            f"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent",
            headers={"x-goog-api-key": self._s.gemini_api_key.get_secret_value()},
            json={
                "systemInstruction": {"parts": [{"text": system}]},
                "contents": [{"role": "user", "parts": [{"text": user}]}],
                "generationConfig": config,
            },
            timeout=timeout,
        )
        data = res.json()
        candidates = data.get("candidates") or [{}]
        parts = candidates[0].get("content", {}).get("parts", [])
        text = "".join(p.get("text", "") for p in parts if not p.get("thought"))
        usage = data.get("usageMetadata", {})
        # Thinking tokens are billed as output
        out = usage.get("candidatesTokenCount", 0) + usage.get("thoughtsTokenCount", 0)
        return text, usage.get("promptTokenCount", 0), out

    async def _claude(
        self, model: str, system: str, user: str, max_tokens: int, json_answer: bool, think_little: bool, timeout: int
    ) -> tuple[str, int, int]:
        res = await post(
            self._http,
            "https://api.anthropic.com/v1/messages",
            headers={"x-api-key": self._s.anthropic_api_key.get_secret_value(), "anthropic-version": "2023-06-01"},
            json={
                "model": model,
                "max_tokens": max_tokens,
                "system": system,
                "messages": [{"role": "user", "content": user}],
            },
            timeout=timeout,
        )
        data = res.json()
        text = "".join(b.get("text", "") for b in data.get("content", []) if b.get("type") == "text")
        usage = data.get("usage", {})
        return text, usage.get("input_tokens", 0), usage.get("output_tokens", 0)
