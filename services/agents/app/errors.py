"""Errors in the same shape as the .NET services (ProblemDetails), so the web app shows them without special cases."""

from fastapi import Request
from fastapi.responses import JSONResponse


class Problem(Exception):
    """Raise this anywhere to answer with a status and a message the user may read."""

    def __init__(self, status: int, detail: str):
        super().__init__(detail)
        self.status = status
        self.detail = detail


def problem_response(request: Request, status: int, detail: str, **extra) -> JSONResponse:
    body = {"status": status, "detail": detail, "correlationId": getattr(request.state, "correlation_id", None)}
    return JSONResponse(body | extra, status_code=status, media_type="application/problem+json")
