namespace GrowthDesk.Shared.Auth;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Agent = "Agent";
    public const string Viewer = "Viewer";
    public static readonly string[] All = [Admin, Agent, Viewer];
}
