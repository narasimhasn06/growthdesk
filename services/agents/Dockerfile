# The agents service (Phase 4). Build context = this folder. Three stages:
#   base   Python and the packages the service needs
#   test   adds pytest and ruff and runs them:  docker build --target test services/agents
#   final  what runs in compose and on Render, without the test tools
FROM python:3.13-slim AS base
WORKDIR /srv
# Write logs straight away; no .pyc files in the image
# LANGSMITH_TRACING: LangGraph can report every run to LangChain's cloud. It is off by default; this keeps it off.
ENV LANGSMITH_TRACING=false PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1 PIP_NO_CACHE_DIR=1 PIP_DISABLE_PIP_VERSION_CHECK=1
COPY requirements.txt ./
RUN pip install -r requirements.txt

FROM base AS test
COPY requirements-dev.txt ./
RUN pip install -r requirements-dev.txt
COPY pyproject.toml ./
COPY app/ app/
COPY tests/ tests/
# The knowledge base's tests need a Postgres with pgvector, so they are skipped here and run with `docker run` (see
# docs/agents.md and the agents job in CI)
RUN ruff check --no-cache . && pytest

FROM base AS final
COPY app/ app/
RUN useradd --system --no-create-home agents
USER agents
EXPOSE 8080
# Render sets PORT; compose uses 8080. exec makes uvicorn the main process, so it gets the stop signal.
CMD ["sh", "-c", "exec uvicorn --factory app.main:create_app --host 0.0.0.0 --port ${PORT:-8080} --no-access-log"]
