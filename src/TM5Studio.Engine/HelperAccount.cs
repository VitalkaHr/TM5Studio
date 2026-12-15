using System.Security.Principal;

namespace Studio;

public static class HelperAccount
{
    public const int Mismatch = 5;
    public const string Message = "Подтвердите повышение прав под той же учётной записью, в которой запущена Studio.";
    public static string Current
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            return user.User!.Value;
        }
    }
}
