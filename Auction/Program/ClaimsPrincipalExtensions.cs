using System.Security.Claims;

namespace Program;
public static class ClaimsPrincipalExtensions
{
    public static Guid GetUserId(this ClaimsPrincipal principal)
    {
        return Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out Guid userId)
            ? userId : Guid.Empty;
    }
    public static string? GetLinkedAccountId(this ClaimsPrincipal principal)
    {
        return principal.FindFirstValue("linked_account_id");
    }
}