# The agents service (Phase 4)

`services/agents` is GrowthDesk's Python service. Day 24 builds the service itself: the way in, the permission checks,
one AI call and the tests. The knowledge base (Day 25) and the agent team (Day 26 on) are built on it.
Why it is a separate service: [ADR 0007](adr/0007-python-agents-service.md).

## One request, step by step

```
Browser ─▶ gateway: signed in? within the rate limit?
             └─▶ agents service, with X-Internal-Key added by the gateway
                   1. main.py   right gateway key?          no  → 401
                   2. auth.py   valid access token, known role?  no → 401 / 403
                   3. crm.py    asks the CRM for the workspace as the same user    not a member → 404
                   4. the endpoint runs
```

## The files

| File | What it does | The same thing in the .NET services |
| --- | --- | --- |
| `app/main.py` | Builds the app; the endpoints | `Program.cs` and `Endpoints/` |
| `app/config.py` | Settings from environment variables | `appsettings.json` and `IOptions<T>` |
| `app/auth.py` | The gateway key and the access token | `InternalKey.cs` and `AuthExtensions.cs` |
| `app/crm.py` | Calls the CRM as the signed-in user | a typed `HttpClient` |
| `app/llm.py` | Gemini or Claude, with tokens, cost and an hourly cap | `AiChatClient.cs` |
| `app/deps.py` | What an endpoint can ask for: the user, the workspace, a manager | `WorkspaceFilter.cs` |
| `app/db.py`, `app/migrations/` | The connection pool and the numbered SQL files | `CrmDb.cs` and EF migrations |
| `app/documents.py`, `knowledge.py`, `chunks.py`, `embeddings.py` | The knowledge base ([knowledge.md](knowledge.md)) | an endpoint file and its service |
| `app/runs.py`, `team.py`, `specialists.py`, `checker.py` | The agent team ([agent-team.md](agent-team.md)) and its checker ([checker.md](checker.md)) | an endpoint file, its service and a background worker |
| `app/actions.py`, `control.py` | What the agents may do, and the stop switch ([autonomy.md](autonomy.md)) | an endpoint file and its service |
| `app/scores.py`, `app/evaluation/` | How the agents are doing, and the evaluation set of their prompts ([improvement.md](improvement.md)) | an endpoint file; `EvalSet.cs` |
| `app/connector.py` | The MCP server for Claude ([mcp.md](mcp.md)) | an endpoint file |
| `app/errors.py` | Errors as ProblemDetails | `ErrorHandling.cs` |
| `tests/` | pytest tests with a fake CRM and a fake AI provider | the xUnit projects |
| `requirements.txt` | Packages the service needs, versions fixed | the `.csproj` package list |
| `requirements-dev.txt` | Test tools only | the test project's packages |

## Python, for a .NET developer

- **`async def` / `await`** work as in C#: the thread is free while the CRM or the AI answers.
- **`@app.get("/path")`** above a function is `app.MapGet("/path", …)`.
- **`Annotated[User, Depends(current_user)]`** is dependency injection: FastAPI runs `current_user` first and passes
  the result in. An endpoint that asks for `CurrentWorkspace` can't run without the membership check.
- **`@dataclass(frozen=True)`** is a `record`.
- **`raise Problem(404, "…")`** ends the request with that status, like returning `Results.Problem(…)`.
- **A pytest fixture** is a function whose result is passed to every test that names it; `parametrize` is `[Theory]`.
- **Indentation is the braces.** Four spaces, never tabs.

## Endpoints

| Endpoint | Who | What |
| --- | --- | --- |
| `GET /health` | anyone | Render's and Docker's health check |
| `GET /api/agents/ping` | any role | The service and who you are |
| `GET /api/agents/w/{ws}/status` | members | Your role there, the Python version, AI on or off |
| `POST /api/agents/w/{ws}/test` | managers | One small AI call with a fixed question; answer, tokens, cost |

The AI test sends the business name and industry only. The provider's own error text goes to the log, not to the user.

## Settings

| Variable | Needed | What |
| --- | --- | --- |
| `JWT_SIGNING_KEY` | yes | The same value as the .NET services |
| `INTERNAL_KEY` | yes | The same value as the gateway's `Internal__Key` |
| `CRM_BASE_URL` | yes | Where the CRM answers |
| `AI_PROVIDER`, `GEMINI_API_KEY` or `ANTHROPIC_API_KEY`, `AI_MODEL` | no | As in the CRM; empty = AI off |
| `AI_CHECKER_MODEL` | no | The second model that checks the agents; empty = the provider's default, `off` = none |
| `DATABASE_URL` | for the knowledge base | Postgres with pgvector, as a URL or `host=… dbname=… user=…` |
| `AI_CALLS_PER_HOUR` | no | Cost cap for this service, 60 by default |

Without the two required keys the service stops at start-up, and names the missing setting without printing its value.

## Tests

No Python needed on your PC; they run in the image's test stage, as in CI:

```
docker build --target test --progress plain --no-cache-filter test -t agents-test services/agents
```

The knowledge base's and the agent team's tests need a Postgres with pgvector and are skipped there. `scripts\day30-run.ps1` runs them against a
separate database, `agents_test`, in the local stack. They empty the tables, so they refuse a database whose name doesn't end
in `_test`.
