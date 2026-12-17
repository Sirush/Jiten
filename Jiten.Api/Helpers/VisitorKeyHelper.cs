using Jiten.Api.Telemetry;

namespace Jiten.Api.Helpers;

public static class VisitorKeyHelper
{
    public static string For(HttpContext context) => ClientIp.Resolve(context);
}
