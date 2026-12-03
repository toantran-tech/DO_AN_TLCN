using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace WashGo.HttpApi.Host
{
    /// <summary>
    /// While an account still holds its issued temporary password (User.RequiresPasswordChange), every API except the
    /// ones needed to replace it, read the session state or sign out answers 403 meta.code = PasswordChangeRequired —
    /// also when called directly, not only through the web client. The flag is read from the same User row that
    /// JWT validation already loads, so the gate costs no extra query.
    /// </summary>
    public static class PasswordChangeGate
    {
        public const string Code = "PasswordChangeRequired";
        private const string ItemKey = "washgo.password-change-required";

        public static void Remember(HttpContext http) => http.Items[ItemKey] = true;

        /// <summary>Endpoints a gated account may still call (method, path).</summary>
        public static bool IsAllowed(string method, PathString path)
        {
            var p = (path.Value ?? string.Empty).TrimEnd('/').ToLowerInvariant();
            if (HttpMethods.IsOptions(method))
                return true;
            if (HttpMethods.IsGet(method))
                return p is "/auth/me" or "/auth/security" or "/auth/sessions";
            if (HttpMethods.IsPost(method))
                return p is "/auth/change-password" or "/auth/logout" or "/auth/refresh-token" or "/auth/sessions/revoke-others"
                    // Anonymous sign-in/recovery flows stay usable even if a stale bearer token is still attached.
                    or "/auth/login" or "/auth/google" or "/auth/google/admin" or "/auth/register"
                    or "/auth/send-otp" or "/auth/verify-otp" or "/auth/reset-password";
            if (HttpMethods.IsDelete(method))
                return p.StartsWith("/auth/sessions/", StringComparison.Ordinal);
            return false;
        }

        public static async Task InvokeAsync(HttpContext http, Func<Task> next)
        {
            if (http.Items.ContainsKey(ItemKey) && !IsAllowed(http.Request.Method, http.Request.Path))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new
                {
                    succeeded = false,
                    statusCode = 403,
                    message = "Bạn cần đổi mật khẩu được cấp trước khi tiếp tục sử dụng hệ thống.",
                    meta = new { code = Code }
                });
                return;
            }
            await next();
        }
    }
}
