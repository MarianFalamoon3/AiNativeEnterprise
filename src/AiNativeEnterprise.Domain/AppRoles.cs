namespace AiNativeEnterprise.Domain;

public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Analyst = "Analyst";
    public const string User = "User";

    public static readonly IReadOnlyList<string> All = [Admin, Analyst, User];
}
