using BarRestPOS.Services.IServices;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BarRestPOS.Filters;

/// <summary>
/// Emite eventos livianos por SignalR tras cualquier mutación HTTP exitosa (2xx)
/// en los recursos críticos del POS (mesas, delivery, cocina, caja y catálogo).
/// </summary>
public class PosRealtimeActionFilter : IAsyncActionFilter
{
    private readonly IPosRealtimeNotifier _notifier;

    public PosRealtimeActionFilter(IPosRealtimeNotifier notifier)
    {
        _notifier = notifier;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();

        var method = context.HttpContext.Request.Method;
        if (!HttpMethods.IsPost(method) &&
            !HttpMethods.IsPut(method) &&
            !HttpMethods.IsPatch(method) &&
            !HttpMethods.IsDelete(method))
        {
            return;
        }

        if (executed.Exception != null && !executed.ExceptionHandled)
            return;

        var statusCode = ResolveStatusCode(executed.Result, context.HttpContext.Response.StatusCode);
        if (statusCode < 200 || statusCode >= 300)
            return;

        var path = context.HttpContext.Request.Path.Value?.ToLowerInvariant() ?? string.Empty;
        var topics = ResolveTopics(path);
        if (topics.Length == 0)
            return;

        await _notifier.NotifyAsync(topics, path);
    }

    private static int ResolveStatusCode(IActionResult? result, int responseStatusCode)
    {
        if (result is ObjectResult obj && obj.StatusCode.HasValue)
            return obj.StatusCode.Value;
        if (result is StatusCodeResult sc)
            return sc.StatusCode;
        return responseStatusCode;
    }

    private static string[] ResolveTopics(string path)
    {
        if (path.StartsWith("/api/v1/pedidos") || path.StartsWith("/api/v1/pos"))
            return new[] { "mesas", "delivery", "cocina", "caja" };

        if (path.StartsWith("/api/v1/delivery"))
        {
            if (path.EndsWith("/whatsapp-link"))
                return Array.Empty<string>();
            return new[] { "delivery", "cocina", "caja" };
        }

        if (path.StartsWith("/api/v1/mesas"))
            return new[] { "mesas" };

        if (path.StartsWith("/api/v1/cocina"))
            return new[] { "cocina", "mesas", "delivery" };

        if (path.StartsWith("/api/v1/caja") || path.StartsWith("/api/v1/ventas"))
            return new[] { "caja", "mesas", "delivery" };

        if (path.StartsWith("/api/v1/productos") || path.StartsWith("/api/v1/costos/aplicar-precio-pos"))
            return new[] { "catalogo" };

        if (path.StartsWith("/api/v1/catalogos"))
            return new[] { "catalogo", "mesas" };

        if (path.StartsWith("/api/v1/impresion/cancelacion-linea"))
            return new[] { "mesas", "cocina", "delivery" };

        return Array.Empty<string>();
    }
}
