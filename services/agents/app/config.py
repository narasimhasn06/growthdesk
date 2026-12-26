"""Settings, read once from environment variables when the service starts.

This is what appsettings.json + IOptions<T> does in the .NET services. pydantic matches each field below to an
environment variable of the same name in capitals (jwt_signing_key <- JWT_SIGNING_KEY) and checks its type.
"""

from pydantic import Field, SecretStr
from pydantic_settings import BaseSettings, SettingsConfigDict

GEMINI_DEFAULT = "gemini-3.5-flash-lite"  # the same defaults as the CRM's AiOptions
CLAUDE_DEFAULT = "claude-haiku-5-5"
GEMINI_CHECKER = "gemini-3.1-flash-lite"  # Day 27: another model than the one that writes, and as fast
CLAUDE_CHECKER = "claude-sonnet-5-6"


class Settings(BaseSettings):
    # An empty variable (AI_MODEL=) counts as "not set", so compose can pass every name through.
    # hide_input_in_errors: a start-up error names the bad setting but never prints its value.
    model_config = SettingsConfigDict(env_ignore_empty=True, extra="ignore", hide_input_in_errors=True)

    # SecretStr prints as ********, so a key can't end up in a log by accident.
    # Both keys are required: the service refuses to start without them.
    jwt_signing_key: SecretStr = Field(min_length=32)
    internal_key: SecretStr = Field(min_length=16)
    jwt_issuer: str = "growthdesk"
    jwt_audience: str = "growthdesk-api"

    crm_base_url: str = "http://localhost:8081"

    # Day 25: the knowledge base's Postgres, as a URL or "host=... dbname=... user=...". Empty = no knowledge base.
    database_url: SecretStr = SecretStr("")

    ai_provider: str = ""  # "", "Gemini" or "Claude"
    gemini_api_key: SecretStr = SecretStr("")
    anthropic_api_key: SecretStr = SecretStr("")
    ai_model: str = ""
    ai_checker_model: str = ""  # Day 27: empty = the provider's checker above, "off" = no checker
    ai_input_usd_per_million: float = 0  # 0 = the list price of the main model
    ai_output_usd_per_million: float = 0
    ai_calls_per_hour: int = 60  # a cost cap for the whole service
