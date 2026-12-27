namespace GrowthDesk.Shared.Auth;

/// Day 30 (ADR 0013): the extra claims in the two-minute token the gateway makes when Claude calls through the MCP server.
/// It is the token of the user who connected Claude, limited to the one workspace and the access they chose.
public static class ConnectorClaims
{
    public const string Workspace = "mcp_ws";
    public const string Access = "mcp_access";     // Read or Write
    public const string Client = "mcp_client";     // "Claude", for the audit log
    public const string Read = "read";
    public const string Write = "write";
}

/// Marks an endpoint that changes something and that a connector may still use. Every other one refuses it, so a new
/// endpoint is closed to Claude until someone decides otherwise.
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConnectorMayWriteAttribute : Attribute;
