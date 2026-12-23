
namespace AuthApi.Security;
internal static class UserRoles
{
    public const string Customer = "customer";
    public const string Admin = "admin";
    public const string Staff = "staff";
    public static readonly string[] Backoffice = [Admin, Staff];
}
