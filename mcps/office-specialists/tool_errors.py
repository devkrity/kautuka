"""Keep expected Office refusals visible through the MCP SDK."""

from functools import wraps

from mcp.server.mcpserver.exceptions import ToolError


def report_errors(*expected):
    def decorate(func):
        @wraps(func)
        def call(*args, **kwargs):
            try:
                return func(*args, **kwargs)
            except (ValueError, OSError, *expected) as exc:
                raise ToolError(f"{type(exc).__name__}: {exc}") from exc

        return call

    return decorate
