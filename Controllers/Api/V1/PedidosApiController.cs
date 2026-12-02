using BarRestPOS.Data;
using BarRestPOS.Models.Api;
using BarRestPOS.Models.Entities;
using BarRestPOS.Services;
using BarRestPOS.Services.IServices;
using BarRestPOS.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

// ReSharper disable PossibleNullReferenceException

namespace BarRestPOS.Controllers.Api.V1;

[Authorize]
[Route("api/v1/pedidos")]
public class PedidosApiController : BaseApiController
{
    private readonly ApplicationDbContext _context;
    private readonly ExcelExportService _excelExportService;
    private readonly IImpresionService _impresionService;
    private readonly IInventarioService _inventarioService;
    private readonly OrdenLineasReemplazoService _lineasService;
    private readonly PedidoCancelacionService _pedidoCancelacionService;
    private readonly IConfiguracionService _configuracionService;
    private readonly IAuditService _auditService;
    private readonly ILogger<PedidosApiController> _logger;
    private readonly IConfiguration _configuration;

    public PedidosApiController(
        ApplicationDbContext context,
        ExcelExportService excelExportService,
        IImpresionService impresionService,
        IInventarioService inventarioService,
        OrdenLineasReemplazoService lineasService,
        PedidoCancelacionService pedidoCancelacionService,
        IConfiguracionService configuracionService,
        IAuditService auditService,
        ILogger<PedidosApiController> logger,
        IConfiguration configuration)
    {
        _context = context;
        _excelExportService = excelExportService;
        _impresionService = impresionService;
        _inventarioService = inventarioService;
        _lineasService = lineasService;
        _pedidoCancelacionService = pedidoCancelacionService;
        _configuracionService = configuracionService;
        _auditService = auditService;
        _logger = logger;
        _configuration = configuration;
    }

    private static IQueryable<Factura> FiltrarPorTipoPedido(IQueryable<Factura> q, string? tipo)
    {
        if (string.IsNullOrWhiteSpace(tipo)) return q;
        return tipo.Trim().ToLowerInvariant() switch
        {
            "delivery" => q.Where(f => f.OrigenPedido == SD.OrigenPedidoDelivery),
            "llevar" => q.Where(f => f.OrigenPedido == SD.OrigenPedidoLlevar),
            "mesa" => q.Where(f =>
                f.OrigenPedido == SD.OrigenPedidoSalon
                || f.OrigenPedido == null
                || f.OrigenPedido == ""),
            _ => q
        };
    }

    /// <summary>
    /// Tras mover un pedido activo de mesa A a B: B → Ocupada; A → Libre si no quedan otros pedidos activos en A.
    /// </summary>
    private void SincronizarEstadosMesasPorPedido(Factura pedido, int? mesaIdAlInicio)
    {
        if (pedido.Estado == SD.EstadoOrdenPagado || pedido.Estado == SD.EstadoOrdenCancelado)
            return;

        if (pedido.MesaId.HasValue)
        {
            var mesaNueva = _context.Mesas.FirstOrDefault(m => m.Id == pedido.MesaId.Value && m.Activo);
            if (mesaNueva != null)
                mesaNueva.Estado = SD.EstadoMesaOcupada;
        }

        if (mesaIdAlInicio.HasValue && mesaIdAlInicio != pedido.MesaId)
        {
            var otrosEnOrigen = _context.Facturas.Count(f =>
                f.MesaId == mesaIdAlInicio.Value
                && f.Id != pedido.Id
                && f.Estado != SD.EstadoOrdenPagado
                && f.Estado != SD.EstadoOrdenCancelado);

            if (otrosEnOrigen == 0)
            {
                var mesaOrigen = _context.Mesas.FirstOrDefault(m => m.Id == mesaIdAlInicio.Value);
                if (mesaOrigen != null)
                    mesaOrigen.Estado = SD.EstadoMesaLibre;
            }
        }
    }

    /// <summary>
    /// Permite que PUT /pedidos/{id} con items: [] deje la orden vacía sin PIN:
    /// - elimina líneas y opciones,
    /// - devuelve inventario reservado (si ControlarStock=true),
    /// - pone monto en 0,
    /// - desacopla la mesa para liberarla si aplica.
    /// </summary>
    private string? VaciarPedidoSinLineas(Factura pedido, int usuarioId, int? mesaIdAlInicio)
    {
        if (pedido.FacturaServicios.Any(fs => fs.Estado != SD.EstadoCocinaPendiente))
        {
            return "Anti-Fraude: No puede vaciar un pedido que contiene productos que ya están en preparación o listos. Pida a un administrador que cancele la orden.";
        }

        using var tx = _context.Database.BeginTransaction();
        try
        {
            var cantidadesPorProducto = pedido.FacturaServicios
                .GroupBy(fs => fs.ServicioId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Cantidad));

            if (cantidadesPorProducto.Count > 0)
            {
                var servicios = _context.Servicios
                    .Where(s => cantidadesPorProducto.Keys.Contains(s.Id))
                    .ToDictionary(s => s.Id, s => s);

                foreach (var (productoId, cantidad) in cantidadesPorProducto)
                {
                    if (!servicios.TryGetValue(productoId, out var svc)) continue;
                    if (!svc.ControlarStock) continue;
                    if (cantidad <= 0) continue;

                    _inventarioService.RegistrarEntrada(
                        productoId,
                        cantidad,
                        null,
                        null,
                        null,
                        $"Devolución por vaciado de pedido {pedido.Numero}",
                        usuarioId);
                }
            }

            _context.FacturaServicios.RemoveRange(pedido.FacturaServicios);
            pedido.FacturaServicios.Clear();

            pedido.Monto = 0;
            pedido.Estado = SD.EstadoOrdenGuardado;
            pedido.EstadoCocina = SD.EstadoCocinaPendiente;
            pedido.MesaId = null;
            pedido.FechaActualizacion = DateTime.Now;

            SincronizarEstadosMesasPorPedido(pedido, mesaIdAlInicio);

            _context.SaveChanges();
            tx.Commit();
            return null;
        }
        catch (Exception ex)
        {
            tx.Rollback();
            _logger.LogError(ex, "Error al vaciar pedido {PedidoId} desde items vacíos", pedido.Id);
            return "Error al vaciar el pedido.";
        }
    }

    [HttpGet]
    public IActionResult GetAll(
        [FromQuery] string? estado,
        [FromQuery] string? tipo,
        [FromQuery] int? mesaId,
        [FromQuery] int? meseroId,
        [FromQuery] DateTime? desde,
        [FromQuery] DateTime? hasta,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 50;
        if (pageSize > 200) pageSize = 200;

        var query = _context.Facturas
            .AsNoTracking()
            .Include(f => f.Mesa)
            .Include(f => f.Cliente)
            .Include(f => f.Mesero)
            .AsQueryable();

        query = FiltrarPorTipoPedido(query, tipo);

        if (!string.IsNullOrWhiteSpace(estado)) query = query.Where(f => f.Estado == estado);
        if (mesaId.HasValue) query = query.Where(f => f.MesaId == mesaId.Value);
        if (meseroId.HasValue) query = query.Where(f => f.MeseroId == meseroId.Value);
        if (desde.HasValue) query = query.Where(f => f.FechaCreacion >= desde.Value);
        if (hasta.HasValue)
        {
            var hastaInclusivo = hasta.Value.TimeOfDay == TimeSpan.Zero ? hasta.Value.Date.AddDays(1).AddTicks(-1) : hasta.Value;
            query = query.Where(f => f.FechaCreacion <= hastaInclusivo);
        }

        var total = query.Count();
        var items = query
            .OrderByDescending(f => f.FechaCreacion)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(f => new
            {
                f.Id,
                f.Numero,
                f.OrigenPedido,
                f.MesaId,
                Mesa = f.Mesa != null ? f.Mesa.Numero : null,
                f.ClienteId,
                Cliente = f.Cliente != null ? f.Cliente.Nombre : null,
                f.MeseroId,
                Mesero = f.Mesero != null ? f.Mesero.NombreCompleto : null,
                f.Estado,
                f.EstadoCocina,
                f.Monto,
                f.FechaCreacion,
                f.FechaPagado
            })
            .ToList();

        var ids = items.Select(i => i.Id).ToList();
        var productosPorPedido = _context.FacturaServicios
            .AsNoTracking()
            .Where(x => ids.Contains(x.FacturaId))
            .GroupBy(x => x.FacturaId)
            .Select(g => new { PedidoId = g.Key, Count = g.Count() })
            .ToDictionary(x => x.PedidoId, x => x.Count);

        var paidIds = items.Where(i => i.Estado == SD.EstadoOrdenPagado).Select(i => i.Id).ToList();
        var pagosPorPedido = new Dictionary<int, (decimal Neto, decimal Descuento)>();
        if (paidIds.Count > 0)
        {
            var idSet = paidIds.ToHashSet();
            var pagosBatch = _context.Pagos
                .AsNoTracking()
                .Include(p => p.PagoFacturas)
                .Where(p => (p.FacturaId.HasValue && idSet.Contains(p.FacturaId.Value))
                    || p.PagoFacturas.Any(pf => idSet.Contains(pf.FacturaId)))
                .ToList();
            var netoMap = CobroFacturaHelper.NetoCobradoPorFactura(idSet, pagosBatch);
            var descMap = CobroFacturaHelper.DescuentoPorFactura(idSet, pagosBatch);
            foreach (var pid in paidIds)
                pagosPorPedido[pid] = (netoMap.GetValueOrDefault(pid), descMap.GetValueOrDefault(pid));
        }

        var itemsConProductos = items.Select(i => new
        {
            i.Id,
            i.Numero,
            tipo = PedidoOrigenHelper.TipoDesdeOrigen(i.OrigenPedido),
            origenPedido = i.OrigenPedido,
            i.MesaId,
            i.Mesa,
            i.ClienteId,
            i.Cliente,
            i.MeseroId,
            i.Mesero,
            i.Estado,
            i.EstadoCocina,
            i.Monto,
            SubtotalPedidoCordobas = i.Monto,
            DescuentoCordobas = i.Estado == SD.EstadoOrdenPagado && pagosPorPedido.TryGetValue(i.Id, out var pd) ? pd.Descuento : (decimal?)null,
            TotalNetoCobradoCordobas = i.Estado == SD.EstadoOrdenPagado && pagosPorPedido.TryGetValue(i.Id, out var pn) ? pn.Neto : (decimal?)null,
            i.FechaCreacion,
            i.FechaPagado,
            ProductosCount = productosPorPedido.TryGetValue(i.Id, out var count) ? count : 0
        }).ToList();

        return OkResponse(new PagedResult<object>
        {
            Items = itemsConProductos.Cast<object>().ToList(),
            Page = page,
            PageSize = pageSize,
            TotalItems = total,
            TotalPages = (int)Math.Ceiling((double)total / pageSize)
        });
    }

    [HttpGet("resumen")]
    public IActionResult Resumen(
        [FromQuery] string? estado,
        [FromQuery] string? tipo,
        [FromQuery] int? mesaId,
        [FromQuery] int? meseroId,
        [FromQuery] DateTime? desde,
        [FromQuery] DateTime? hasta)
    {
        var query = _context.Facturas
            .AsNoTracking()
            .AsQueryable();

        query = FiltrarPorTipoPedido(query, tipo);

        if (!string.IsNullOrWhiteSpace(estado)) query = query.Where(f => f.Estado == estado);
        if (mesaId.HasValue) query = query.Where(f => f.MesaId == mesaId.Value);
        if (meseroId.HasValue) query = query.Where(f => f.MeseroId == meseroId.Value);
        if (desde.HasValue) query = query.Where(f => f.FechaCreacion >= desde.Value);
        if (hasta.HasValue)
        {
            var hastaInclusivo = hasta.Value.TimeOfDay == TimeSpan.Zero ? hasta.Value.Date.AddDays(1).AddTicks(-1) : hasta.Value;
            query = query.Where(f => f.FechaCreacion <= hastaInclusivo);
        }

        var totalPedidos = query.Count();
        var pedidosMesa = query.Count(f =>
            f.OrigenPedido == SD.OrigenPedidoSalon || f.OrigenPedido == null || f.OrigenPedido == "");
        var pedidosDelivery = query.Count(f => f.OrigenPedido == SD.OrigenPedidoDelivery);
        var pedidosLlevar = query.Count(f => f.OrigenPedido == SD.OrigenPedidoLlevar);
        var pagados = query.Count(f => f.Estado == SD.EstadoOrdenPagado);
        var pendientes = query.Count(f => f.Estado == SD.EstadoOrdenPendiente || f.Estado == SD.EstadoOrdenEnCocina || f.Estado == SD.EstadoOrdenListo || f.Estado == SD.EstadoOrdenServido);
        var montoTotalConsumo = query.Where(f => f.Estado != SD.EstadoOrdenCancelado).Sum(f => (decimal?)f.Monto) ?? 0;

        var pagadosIds = query.Where(f => f.Estado == SD.EstadoOrdenPagado).Select(f => f.Id).ToList();
        decimal montoTotalCobradoNeto = 0;
        decimal descuentoTotalCordobas = 0;
        if (pagadosIds.Count > 0)
        {
            var idSet = pagadosIds.ToHashSet();
            var pagosBatch = _context.Pagos
                .AsNoTracking()
                .Include(p => p.PagoFacturas)
                .Where(p => (p.FacturaId.HasValue && idSet.Contains(p.FacturaId.Value))
                    || p.PagoFacturas.Any(pf => idSet.Contains(pf.FacturaId)))
                .ToList();
            montoTotalCobradoNeto = CobroFacturaHelper.SumNetoCobrado(idSet, pagosBatch);
            descuentoTotalCordobas = CobroFacturaHelper.DescuentoPorFactura(idSet, pagosBatch).Values.Sum();
            descuentoTotalCordobas = Math.Round(descuentoTotalCordobas, 2, MidpointRounding.AwayFromZero);
        }

        return OkResponse(new
        {
            TotalPedidos = totalPedidos,
            PedidosPorTipo = new
            {
                mesa = pedidosMesa,
                delivery = pedidosDelivery,
                llevar = pedidosLlevar
            },
            Pagados = pagados,
            Pendientes = pendientes,
            MontoTotal = montoTotalConsumo,
            MontoTotalConsumoCordobas = montoTotalConsumo,
            MontoTotalCobradoNetoCordobas = montoTotalCobradoNeto,
            DescuentoTotalCordobas = descuentoTotalCordobas
        });
    }

    /// <summary>Cancelar cualquier pedido (mesa, delivery, llevar) con PIN. Devolución de stock solo en productos no preparados.</summary>
    [HttpPost("{id:int}/cancelar")]
    public IActionResult Cancelar(int id, [FromBody] CancelarPedidoRequest? request)
    {
        var pin = _configuracionService.ObtenerValor(SD.ConfigClavePinCancelacionPedidos)?.Trim();
        if (string.IsNullOrEmpty(pin))
            return FailResponse("Configure el PIN de cancelación en Configuraciones (PinCancelacionPedidos).", StatusCodes.Status503ServiceUnavailable);

        var codigo = request?.Codigo?.Trim();
        if (string.IsNullOrEmpty(codigo))
            return FailResponse("El código de verificación es requerido.", StatusCodes.Status400BadRequest);

        if (!string.Equals(codigo, pin, StringComparison.Ordinal))
            return StatusCode(StatusCodes.Status403Forbidden, new ApiResponse<object>
            {
                Success = false,
                Message = "Código de verificación inválido.",
                Data = null
            });

        var userId = SecurityHelper.GetUserId(User);
        if (!userId.HasValue)
            return FailResponse("Usuario no autenticado.", StatusCodes.Status401Unauthorized);

        var err = _pedidoCancelacionService.EjecutarCancelacion(id, userId.Value);
        if (err != null)
            return FailResponse(err, err.Contains("no encontrado") ? StatusCodes.Status404NotFound : StatusCodes.Status409Conflict);

        return OkResponse(new { id, estado = SD.EstadoOrdenCancelado }, "Pedido cancelado correctamente.");
    }

    [HttpGet("{id:int}")]
    public IActionResult GetById(int id)
    {
        var pedido = _context.Facturas
            .AsNoTracking()
            .AsSplitQuery()
            .Include(f => f.Mesa)
            .Include(f => f.Cliente)
            .Include(f => f.Mesero)
            .Include(f => f.FacturaServicios)
                .ThenInclude(x => x.Servicio)
            .Include(f => f.FacturaServicios)
                .ThenInclude(x => x.OpcionesSeleccionadas)
            .FirstOrDefault(f => f.Id == id);

        if (pedido == null) return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);

        var tipo = PedidoOrigenHelper.TipoDesdeOrigen(pedido.OrigenPedido);

        var pagos = _context.Pagos
            .AsNoTracking()
            .Include(p => p.PagoFacturas)
            .Where(p => p.FacturaId == id || p.PagoFacturas.Any(pf => pf.FacturaId == id))
            .OrderByDescending(p => p.FechaPago)
            .ToList();

        var subtotalPedidoCordobas = pedido.Monto;
        var descuentoCordobas = pagos.Sum(p => CobroFacturaHelper.DescuentoAtribuidoAPedido(p, id));
        descuentoCordobas = Math.Round(descuentoCordobas, 2, MidpointRounding.AwayFromZero);
        var totalNetoCobradoCordobas = pagos.Sum(p => CobroFacturaHelper.NetoAplicadoAPedido(p, id));
        totalNetoCobradoCordobas = Math.Round(totalNetoCobradoCordobas, 2, MidpointRounding.AwayFromZero);

        var pagosDto = pagos.Select(p => new
        {
            p.Id,
            p.FechaPago,
            p.TipoPago,
            p.Moneda,
            MontoNetoCobradoCordobas = Math.Round(CobroFacturaHelper.NetoAplicadoAPedido(p, id), 2, MidpointRounding.AwayFromZero),
            p.Monto,
            DescuentoMontoEnPago = p.DescuentoMonto,
            DescuentoAtribuidoCordobas = Math.Round(CobroFacturaHelper.DescuentoAtribuidoAPedido(p, id), 2, MidpointRounding.AwayFromZero),
            p.DescuentoMotivo,
            p.MontoRecibido,
            p.Vuelto,
            p.TipoCambio,
            p.Observaciones
        }).ToList();

        return OkResponse(new
        {
            pedido.Id,
            pedido.Numero,
            tipo,
            origenPedido = pedido.OrigenPedido,
            pedido.MesaId,
            Mesa = pedido.Mesa?.Numero,
            pedido.ClienteId,
            Cliente = pedido.Cliente?.Nombre,
            pedido.MeseroId,
            Mesero = pedido.Mesero?.NombreCompleto,
            pedido.Estado,
            pedido.EstadoCocina,
            pedido.Monto,
            clienteNombreDelivery = pedido.OrigenPedido == SD.OrigenPedidoDelivery ? pedido.DeliveryClienteNombre : null,
            clienteTelefonoDelivery = pedido.OrigenPedido == SD.OrigenPedidoDelivery ? pedido.DeliveryClienteTelefono : null,
            clienteDireccionDelivery = pedido.OrigenPedido == SD.OrigenPedidoDelivery ? pedido.DeliveryClienteDireccion : null,
            SubtotalPedidoCordobas = subtotalPedidoCordobas,
            DescuentoCordobas = descuentoCordobas,
            TotalNetoCobradoCordobas = totalNetoCobradoCordobas,
            Pagos = pagosDto,
            pedido.Observaciones,
            pedido.FechaCreacion,
            pedido.FechaPagado,
            Items = pedido.FacturaServicios.Select(i => new
            {
                i.Id,
                i.ServicioId,
                Servicio = i.Servicio != null ? i.Servicio.Nombre : "Producto eliminado",
                i.Cantidad,
                i.PrecioUnitario,
                i.Monto,
                i.Estado,
                i.Notas,
                opcionesResumen = ProductoOpcionesLineaHelper.OpcionesResumen(i.OpcionesSeleccionadas),
                opcionesSeleccionadas = ProductoOpcionesLineaHelper.MapOpcionesLineaRespuesta(i.OpcionesSeleccionadas)
            })
        });
    }

    private string UrlImpresionCocinaAbsoluta(int ordenId) =>
        PublicRequestUrls.ImpresionCocinaAbsolute(Request, _configuration, ordenId);

    /// <summary>
    /// Salón / para llevar: envía a cocina (KDS), marca fechas, pone líneas de cocina en preparación y devuelve URL del ticket (misma regla que KDS: <see cref="CocinaCatalogoHelper"/>).
    /// Delivery: usar <c>PATCH /api/v1/delivery/pedidos/{id}/enviar-cocina</c>.
    /// </summary>
    [HttpPatch("{id:int}/enviar-cocina")]
    public IActionResult EnviarCocina(int id)
    {
        var pedido = _context.Facturas
            .Include(f => f.FacturaServicios)
            .ThenInclude(l => l.Servicio)
            .ThenInclude(s => s!.CategoriaProducto)
            .FirstOrDefault(f => f.Id == id);

        if (pedido == null)
            return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);

        if (pedido.OrigenPedido == SD.OrigenPedidoDelivery)
            return FailResponse("Para delivery use PATCH /api/v1/delivery/pedidos/{id}/enviar-cocina.", StatusCodes.Status400BadRequest);

        if (pedido.Estado == SD.EstadoOrdenPagado || pedido.Estado == SD.EstadoOrdenCancelado)
            return FailResponse("No se puede enviar a cocina un pedido pagado o cancelado.", StatusCodes.Status409Conflict);

        var lineasCocina = CocinaCatalogoHelper.LineasCocina(pedido.FacturaServicios).ToList();
        var lineasBar = CocinaCatalogoHelper.LineasBar(pedido.FacturaServicios).ToList();
        var lineasSoloCobro = pedido.FacturaServicios
            .Where(l => !CocinaCatalogoHelper.FacturaServicioRequiereCocina(l) 
                     && !CocinaCatalogoHelper.FacturaServicioRequiereBar(l))
            .ToList();

        bool tieneCocina = lineasCocina.Count > 0;
        bool tieneBar = lineasBar.Count > 0;

        bool tienePendientesCocina = lineasCocina.Any(l => l.Estado == SD.EstadoCocinaPendiente);
        bool tienePendientesBar = lineasBar.Any(l => l.Estado == SD.EstadoCocinaPendiente);
        bool tienePendientesSoloCobro = lineasSoloCobro.Any(l => l.Estado == SD.EstadoCocinaPendiente);
        bool tienePendientes = tienePendientesCocina || tienePendientesBar || tienePendientesSoloCobro;

        if (!tienePendientes)
        {
            // Si ya está entregado, no se puede reenviar
            if (pedido.EstadoCocina == SD.EstadoCocinaEntregado)
                return FailResponse("La cocina ya marcó este pedido como entregado.", StatusCodes.Status409Conflict);

            // Si está en preparación o listo y no hay nada nuevo, bloqueamos el reenvío
            if (pedido.EstadoCocina == SD.EstadoCocinaEnPreparacion || pedido.EstadoCocina == SD.EstadoCocinaListo)
            {
                return FailResponse("El pedido ya fue enviado a cocina. Agregue nuevos productos si desea hacer una adición.", StatusCodes.Status409Conflict);
            }
        }

        var ahora = DateTime.Now;
        pedido.Estado = SD.EstadoOrdenEnCocina;
        pedido.EstadoCocina = SD.EstadoCocinaEnPreparacion;
        pedido.FechaEnvioCocina = ahora;
        pedido.FechaActualizacion = ahora;

        var idsCocinaNuevos = new System.Collections.Generic.List<int>();
        var idsBarNuevos = new System.Collections.Generic.List<int>();

        if (tieneCocina)
        {
            foreach (var item in lineasCocina.Where(l => l.Estado == SD.EstadoCocinaPendiente))
            {
                idsCocinaNuevos.Add(item.Id);
                item.Estado = SD.EstadoCocinaEnPreparacion;
                item.FechaEnvioCocina = ahora;
            }
        }

        if (tieneBar)
        {
            foreach (var item in lineasBar.Where(l => l.Estado == SD.EstadoCocinaPendiente))
            {
                idsBarNuevos.Add(item.Id);
                item.Estado = SD.EstadoCocinaEnPreparacion;
                item.FechaEnvioCocina = ahora;
            }
        }

        foreach (var item in lineasSoloCobro.Where(l => l.Estado == SD.EstadoCocinaPendiente))
        {
            item.Estado = SD.EstadoCocinaEnPreparacion;
            item.FechaEnvioCocina = ahora;
        }

        SincronizarEstadosMesasPorPedido(pedido, pedido.MesaId);

        try
        {
            _context.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return FailResponse("El pedido fue modificado por otro usuario. Recargue e intente de nuevo.",
                StatusCodes.Status409Conflict);
        }

        var urlsNuevas = new Dictionary<string, string>();
        
        string urlCocina = $"/api/v1/impresion/cocina/{id}";
        if (idsCocinaNuevos.Count > 0)
        {
            urlCocina += "?lineas=" + string.Join(",", idsCocinaNuevos);
        }
        
        string urlBar = $"/api/v1/impresion/bar/{id}";
        if (idsBarNuevos.Count > 0)
        {
            urlBar += "?lineas=" + string.Join(",", idsBarNuevos);
        }

        if (idsCocinaNuevos.Count > 0) urlsNuevas["urlImpresionCocina"] = urlCocina;
        if (idsBarNuevos.Count > 0) urlsNuevas["urlImpresionBar"] = urlBar;

        return OkResponse(new
        {
            estado = SD.EstadoOrdenEnCocina,
            estadoCocina = SD.EstadoCocinaEnPreparacion,
            impresionUrls = urlsNuevas,
            urlImpresionCocina = urlsNuevas.TryGetValue("urlImpresionCocina", out var uCoc) ? uCoc : null,
            urlImpresionBar = urlsNuevas.TryGetValue("urlImpresionBar", out var uBar) ? uBar : null
        }, "Pedido enviado exitosamente.");
    }

    [HttpPut("{id:int}")]
    public IActionResult Update(int id, [FromBody] ActualizarPedidoRequest request)
    {
        var pedido = _context.Facturas
            .Include(f => f.FacturaServicios)
                .ThenInclude(fs => fs.OpcionesSeleccionadas)
            .FirstOrDefault(f => f.Id == id);
        if (pedido == null) return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);
        if (pedido.Estado == SD.EstadoOrdenPagado || pedido.Estado == SD.EstadoOrdenCancelado)
            return FailResponse("No se puede editar un pedido pagado o cancelado.");
        if (pedido.OrigenPedido == SD.OrigenPedidoDelivery)
            return FailResponse("Los pedidos delivery se editan con PUT /api/v1/delivery/pedidos/{id}.", StatusCodes.Status400BadRequest);

        var mesaIdAlInicio = pedido.MesaId;

        if (request.Items != null)
        {
            var userId = SecurityHelper.GetUserId(User);
            if (!userId.HasValue)
                return FailResponse("Usuario no autenticado.", StatusCodes.Status401Unauthorized);

            bool permitirModificarPrecios = SecurityHelper.HasAnyRole(User, SD.RolAdministrador, SD.RolCajero, SD.RolCaja);

            if (request.Items.Count == 0)
            {
                var errVaciado = VaciarPedidoSinLineas(pedido, userId.Value, mesaIdAlInicio);
                if (errVaciado != null)
                    return FailResponse(errVaciado, StatusCodes.Status400BadRequest);

                return OkResponse(new
                {
                    pedido.Id,
                    pedido.Monto,
                    pedido.Estado,
                    pedido.EstadoCocina,
                    pedido.MesaId,
                    vacio = true
                }, "Pedido vaciado correctamente.");
            }

            var refPedido = string.IsNullOrWhiteSpace(pedido.Numero) ? $"#{pedido.Id}" : pedido.Numero;
            var errLineas = _lineasService.ReemplazarLineas(_context, _inventarioService, pedido, request.Items, userId.Value, refPedido, permitirModificarPrecios);
            if (errLineas != null)
                return FailResponse(errLineas, StatusCodes.Status400BadRequest);

            if (request.MesaId.HasValue) pedido.MesaId = request.MesaId;
            if (request.ClienteId.HasValue) pedido.ClienteId = request.ClienteId;
            if (request.MeseroId.HasValue) pedido.MeseroId = request.MeseroId;
            if (!string.IsNullOrWhiteSpace(request.Observaciones)) pedido.Observaciones = request.Observaciones.Trim();
            if (!string.IsNullOrWhiteSpace(request.Estado))
            {
                pedido.Estado = request.Estado.Trim();
                if (pedido.Estado == SD.EstadoOrdenPagado) pedido.FechaPagado = DateTime.Now;
                if (pedido.Estado == SD.EstadoOrdenEnCocina) pedido.FechaEnvioCocina ??= DateTime.Now;
            }
            if (!string.IsNullOrWhiteSpace(request.EstadoCocina)) pedido.EstadoCocina = request.EstadoCocina.Trim();

            pedido.FechaActualizacion = DateTime.Now;

            SincronizarEstadosMesasPorPedido(pedido, mesaIdAlInicio);

            try
            {
                _context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                return FailResponse("El pedido fue modificado por otro usuario. Recargue e intente de nuevo.",
                    StatusCodes.Status409Conflict);
            }

            return OkResponse(new { pedido.Id, pedido.Monto, pedido.Estado }, "Pedido actualizado");
        }

        if (request.MesaId.HasValue) pedido.MesaId = request.MesaId;
        if (request.ClienteId.HasValue) pedido.ClienteId = request.ClienteId;
        if (request.MeseroId.HasValue) pedido.MeseroId = request.MeseroId;
        if (!string.IsNullOrWhiteSpace(request.Observaciones)) pedido.Observaciones = request.Observaciones.Trim();
        if (!string.IsNullOrWhiteSpace(request.Estado))
        {
            pedido.Estado = request.Estado.Trim();
            if (pedido.Estado == SD.EstadoOrdenPagado) pedido.FechaPagado = DateTime.Now;
            if (pedido.Estado == SD.EstadoOrdenEnCocina) pedido.FechaEnvioCocina ??= DateTime.Now;
        }
        if (!string.IsNullOrWhiteSpace(request.EstadoCocina)) pedido.EstadoCocina = request.EstadoCocina.Trim();

        SincronizarEstadosMesasPorPedido(pedido, mesaIdAlInicio);

        try
        {
            _context.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return FailResponse("El pedido fue modificado por otro usuario. Recargue e intente de nuevo.",
                StatusCodes.Status409Conflict);
        }
        return OkResponse(new { pedido.Id, pedido.Monto, pedido.Estado }, "Pedido actualizado");
    }

    /// <summary>Quita una línea del pedido (mesa/salón) sin reemplazar todo el carrito.</summary>
    [HttpDelete("{pedidoId:int}/lineas/{lineaId:int}")]
    public IActionResult EliminarLinea(int pedidoId, int lineaId)
    {
        var pedido = _context.Facturas
            .Include(f => f.FacturaServicios)
                .ThenInclude(fs => fs.OpcionesSeleccionadas)
            .FirstOrDefault(f => f.Id == pedidoId);
        if (pedido == null) return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);
        if (pedido.Estado == SD.EstadoOrdenPagado || pedido.Estado == SD.EstadoOrdenCancelado)
            return FailResponse("No se puede editar un pedido pagado o cancelado.");
        if (pedido.OrigenPedido == SD.OrigenPedidoDelivery)
            return FailResponse("Use DELETE /api/v1/delivery/pedidos/{id}/lineas/{lineaId} para delivery.", StatusCodes.Status400BadRequest);

        var userId = SecurityHelper.GetUserId(User);
        if (!userId.HasValue)
            return FailResponse("Usuario no autenticado.", StatusCodes.Status401Unauthorized);

        var mesaIdAlInicio = pedido.MesaId;
        var refPedido = string.IsNullOrWhiteSpace(pedido.Numero) ? $"#{pedido.Id}" : pedido.Numero;
        using var tx = _context.Database.BeginTransaction();
        var (vacio, err) = _lineasService.EliminarLinea(_context, _inventarioService, pedido, lineaId, userId.Value, refPedido);
        if (err != null)
        {
            return FailResponse(err, StatusCodes.Status400BadRequest);
        }

        SincronizarEstadosMesasPorPedido(pedido, mesaIdAlInicio);
        _context.SaveChanges();
        tx.Commit();

        return OkResponse(new
        {
            pedido.Id,
            pedido.Monto,
            pedido.Estado,
            pedido.MesaId,
            vacio
        }, vacio ? "Línea eliminada. Pedido vacío." : "Línea eliminada.");
    }

    /// <summary>
    /// Mueve un pedido activo a otra mesa (misma orden, mismas líneas). Actualiza estados de mesas origen/destino.
    /// </summary>
    [HttpPatch("{id:int}/mesa")]
    public IActionResult CambiarMesa(int id, [FromBody] CambiarMesaPedidoRequest request)
    {
        if (request.MesaId <= 0)
            return FailResponse("mesaId debe ser un id de mesa válido.");

        var pedido = _context.Facturas.FirstOrDefault(f => f.Id == id);
        if (pedido == null) return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);
        if (pedido.Estado == SD.EstadoOrdenPagado || pedido.Estado == SD.EstadoOrdenCancelado)
            return FailResponse("No se puede cambiar la mesa de un pedido pagado o cancelado.", StatusCodes.Status409Conflict);

        if (pedido.MesaId == request.MesaId)
        {
            var mesaActual = _context.Mesas.AsNoTracking().FirstOrDefault(m => m.Id == request.MesaId);
            return OkResponse(new
            {
                pedido.Id,
                pedido.Numero,
                pedido.MesaId,
                Mesa = mesaActual?.Numero
            }, "El pedido ya está en esa mesa.");
        }

        var mesaDestino = _context.Mesas.FirstOrDefault(m => m.Id == request.MesaId && m.Activo);
        if (mesaDestino == null)
            return FailResponse("Mesa destino no encontrada o inactiva.", StatusCodes.Status404NotFound);

        var otroPedidoActivo = _context.Facturas.Any(f =>
            f.MesaId == request.MesaId
            && f.Id != pedido.Id
            && f.Estado != SD.EstadoOrdenPagado
            && f.Estado != SD.EstadoOrdenCancelado);

        if (otroPedidoActivo)
            return FailResponse("La mesa destino ya tiene otro pedido activo.", StatusCodes.Status409Conflict);

        if (mesaDestino.Estado != SD.EstadoMesaLibre)
            return FailResponse(
                $"La mesa destino no está libre (estado actual: {mesaDestino.Estado}). Elija una mesa libre.",
                StatusCodes.Status409Conflict);

        var mesaIdAlInicio = pedido.MesaId;
        
        // Guardar la mesa de origen (solo en el primer traslado, para no pisar el origen real)
        if (string.IsNullOrEmpty(pedido.MesaOrigenNumero))
        {
            var mesaActualParaOrigen = _context.Mesas.AsNoTracking().FirstOrDefault(m => m.Id == pedido.MesaId);
            pedido.MesaOrigenNumero = mesaActualParaOrigen?.Numero ?? (pedido.MesaId.HasValue ? $"Mesa {pedido.MesaId.Value}" : null);
        }
        
        pedido.MesaId = request.MesaId;

        SincronizarEstadosMesasPorPedido(pedido, mesaIdAlInicio);
        _context.SaveChanges();

        // Registrar acción en la bitácora de auditoría
        try
        {
            var mesaOrigen = _context.Mesas.AsNoTracking().FirstOrDefault(m => m.Id == mesaIdAlInicio);
            var mesaOrigenNum = mesaOrigen?.Numero ?? (mesaIdAlInicio.HasValue ? $"Mesa {mesaIdAlInicio.Value}" : "N/A");
            
            _auditService.RegistrarAccionAsync(
                "TrasladoMesa",
                mesaDestino.Numero,
                pedido.Id,
                new { desdeMesa = mesaOrigenNum, haciaMesa = mesaDestino.Numero }
            ).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al registrar auditoria de traslado de mesa");
        }

        return OkResponse(new
        {
            pedido.Id,
            pedido.Numero,
            pedido.MesaId,
            Mesa = mesaDestino.Numero,
            pedido.Monto,
            pedido.Estado
        }, "Mesa del pedido actualizada.");
    }

    [HttpPatch("{id:int}/estado")]
    public IActionResult CambiarEstado(int id, [FromBody] CambiarEstadoPedidoRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Estado)) return FailResponse("Estado es requerido.");

        var nuevoEstado = request.Estado.Trim();
        if (string.Equals(nuevoEstado, SD.EstadoOrdenPagado, StringComparison.OrdinalIgnoreCase))
            return FailResponse("No se puede marcar una orden como Pagado por esta ruta. Use el flujo de cobro en Caja/POS.", StatusCodes.Status409Conflict);
        if (string.Equals(nuevoEstado, SD.EstadoOrdenCancelado, StringComparison.OrdinalIgnoreCase))
            return FailResponse("No se puede cancelar una orden por esta ruta. Use la cancelación con PIN.", StatusCodes.Status409Conflict);

        var pedido = _context.Facturas.FirstOrDefault(f => f.Id == id);
        if (pedido == null) return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);
        if (pedido.Estado == SD.EstadoOrdenPagado || pedido.Estado == SD.EstadoOrdenCancelado)
            return FailResponse("No se puede cambiar el estado de una orden pagada o cancelada.", StatusCodes.Status409Conflict);

        pedido.Estado = nuevoEstado;
        pedido.FechaActualizacion = DateTime.Now;
        _context.SaveChanges();

        return OkResponse(new { pedido.Id, pedido.Estado }, "Estado actualizado");
    }

    [HttpGet("{id:int}/precuenta")]
    public IActionResult Precuenta(int id)
    {
        var pedido = _context.Facturas
            .AsNoTracking()
            .AsSplitQuery()
            .Include(f => f.Mesa)
            .Include(f => f.Mesero)
            .Include(f => f.FacturaServicios)
                .ThenInclude(x => x.Servicio)
            .Include(f => f.FacturaServicios)
                .ThenInclude(x => x.OpcionesSeleccionadas)
            .FirstOrDefault(f => f.Id == id);

        if (pedido == null) return FailResponse("Pedido no encontrado.", StatusCodes.Status404NotFound);
        if (pedido.Estado == SD.EstadoOrdenCancelado) return FailResponse("No se puede generar pre-cuenta de un pedido cancelado.");

        return OkResponse(new
        {
            PedidoId = pedido.Id,
            PedidoNumero = pedido.Numero,
            UrlImpresionPrecuenta = $"/api/v1/impresion/comanda/{pedido.Id}"
        }, "Pre-cuenta generada");
    }

    [HttpGet("{id:int}/precuenta/html")]
    public IActionResult PrecuentaHtml(int id)
    {
        var pedido = _context.Facturas
            .AsNoTracking()
            .AsSplitQuery()
            .Include(f => f.Mesa)
            .Include(f => f.Mesero)
            .Include(f => f.FacturaServicios)
                .ThenInclude(x => x.Servicio)
            .Include(f => f.FacturaServicios)
                .ThenInclude(x => x.OpcionesSeleccionadas)
            .FirstOrDefault(f => f.Id == id);

        if (pedido == null) return NotFound("Pedido no encontrado.");
        if (pedido.Estado == SD.EstadoOrdenCancelado) return BadRequest("No se puede generar pre-cuenta de un pedido cancelado.");

        return Ok("Impresión nativa activada, use la API de impresión POST en su lugar.");
    }

    [HttpPost("{id:int}/separar")]
    public IActionResult Separar(int id, [FromBody] SepararCuentaRequest request)
    {
        if (request.LineasAMover == null || !request.LineasAMover.Any())
            return FailResponse("Debe especificar las líneas a separar.");

        var pedidoOriginal = _context.Facturas
            .Include(f => f.FacturaServicios)
                .ThenInclude(fs => fs.OpcionesSeleccionadas)
            .FirstOrDefault(f => f.Id == id);

        if (pedidoOriginal == null)
            return FailResponse("Pedido original no encontrado.", StatusCodes.Status404NotFound);

        if (pedidoOriginal.Estado == SD.EstadoOrdenPagado || pedidoOriginal.Estado == SD.EstadoOrdenCancelado)
            return FailResponse("No se puede separar un pedido pagado o cancelado.", StatusCodes.Status400BadRequest);

        // Crear nueva factura clonada
        var nuevoPedido = new Factura
        {
            Numero = GenerarNumeroFactura(),
            FechaCreacion = DateTime.Now,
            FechaActualizacion = DateTime.Now,
            Estado = pedidoOriginal.Estado, // Pendiente o En Cocina
            EstadoCocina = pedidoOriginal.EstadoCocina,
            MesaId = pedidoOriginal.MesaId,
            MeseroId = pedidoOriginal.MeseroId,
            ClienteId = pedidoOriginal.ClienteId,
            OrigenPedido = pedidoOriginal.OrigenPedido,
            ServicioId = pedidoOriginal.ServicioId,
            Categoria = pedidoOriginal.Categoria,
            Observaciones = "Cuenta separada de orden #" + pedidoOriginal.Numero,
            FacturaServicios = new List<FacturaServicio>()
        };

        decimal montoRestado = 0;

        foreach (var lineaReq in request.LineasAMover)
        {
            var lineaOriginal = pedidoOriginal.FacturaServicios.FirstOrDefault(fs => fs.Id == lineaReq.FacturaServicioId);
            if (lineaOriginal == null) continue;

            if (lineaReq.Cantidad >= lineaOriginal.Cantidad)
            {
                // Mover línea completa
                pedidoOriginal.FacturaServicios.Remove(lineaOriginal);
                nuevoPedido.FacturaServicios.Add(lineaOriginal);
                montoRestado += lineaOriginal.Monto;
            }
            else if (lineaReq.Cantidad > 0)
            {
                // Split cantidad
                decimal precioUnitario = lineaOriginal.Monto / lineaOriginal.Cantidad;
                decimal montoMover = Math.Round(precioUnitario * lineaReq.Cantidad, 2, MidpointRounding.AwayFromZero);

                // Restar a original
                lineaOriginal.Cantidad -= lineaReq.Cantidad;
                lineaOriginal.Monto -= montoMover;

                // Crear clon para nueva factura
                var nuevaLinea = new FacturaServicio
                {
                    ServicioId = lineaOriginal.ServicioId,
                    Cantidad = lineaReq.Cantidad,
                    Monto = montoMover,
                    Estado = lineaOriginal.Estado,
                    Notas = lineaOriginal.Notas,
                    PrecioUnitario = lineaOriginal.PrecioUnitario
                };
                foreach (var opcion in lineaOriginal.OpcionesSeleccionadas)
                {
                    nuevaLinea.OpcionesSeleccionadas.Add(new FacturaServicioOpcionSeleccion
                    {
                        ProductoOpcionGrupoId = opcion.ProductoOpcionGrupoId,
                        ProductoOpcionItemId = opcion.ProductoOpcionItemId,
                        NombreGrupo = opcion.NombreGrupo,
                        NombreOpcion = opcion.NombreOpcion,
                        PrecioAdicional = opcion.PrecioAdicional
                    });
                }
                nuevoPedido.FacturaServicios.Add(nuevaLinea);
                montoRestado += montoMover;
            }
        }

        if (!nuevoPedido.FacturaServicios.Any())
            return FailResponse("No se movió ninguna línea válida.");

        pedidoOriginal.Monto -= montoRestado;
        nuevoPedido.Monto = nuevoPedido.FacturaServicios.Sum(fs => fs.Monto);
        pedidoOriginal.FechaActualizacion = DateTime.Now;

        _context.Facturas.Add(nuevoPedido);
        using var tx = _context.Database.BeginTransaction();
        try
        {
            _context.SaveChanges();

            if (pedidoOriginal.FacturaServicios.Count == 0)
            {
                pedidoOriginal.Monto = 0;
                pedidoOriginal.Estado = SD.EstadoOrdenGuardado;
                pedidoOriginal.EstadoCocina = SD.EstadoCocinaPendiente;
                var mesaIdAlInicio = pedidoOriginal.MesaId;
                pedidoOriginal.MesaId = null;
                SincronizarEstadosMesasPorPedido(pedidoOriginal, mesaIdAlInicio);
                _context.SaveChanges();
            }

            tx.Commit();
        }
        catch (DbUpdateConcurrencyException)
        {
            return FailResponse("El pedido fue modificado por otro usuario. Recargue e intente de nuevo.",
                StatusCodes.Status409Conflict);
        }

        var mesaStr = pedidoOriginal.MesaId.HasValue ? _context.Mesas.Find(pedidoOriginal.MesaId.Value)?.Numero : (!string.IsNullOrEmpty(pedidoOriginal.OrigenPedido) && pedidoOriginal.OrigenPedido.ToLower() != "salon" ? pedidoOriginal.OrigenPedido : "S/M");
        _auditService.RegistrarAccionAsync(
            "SeparacionCuenta",
            mesaStr,
            pedidoOriginal.Id,
            new { desdeOrden = pedidoOriginal.Numero, haciaOrden = nuevoPedido.Numero, montoTrasladado = montoRestado }
        ).GetAwaiter().GetResult();

        return OkResponse(new { NuevoPedidoId = nuevoPedido.Id }, "Cuenta separada exitosamente.");
    }

    [HttpGet("exportar-excel")]
    public IActionResult ExportarExcel(
        [FromQuery] string? estado,
        [FromQuery] string? tipo,
        [FromQuery] int? mesaId,
        [FromQuery] int? meseroId,
        [FromQuery] DateTime? desde,
        [FromQuery] DateTime? hasta)
    {
        var query = _context.Facturas
            .AsNoTracking()
            .Include(f => f.Mesa)
            .Include(f => f.Mesero)
            .AsQueryable();

        query = FiltrarPorTipoPedido(query, tipo);

        if (!string.IsNullOrWhiteSpace(estado)) query = query.Where(f => f.Estado == estado);
        if (mesaId.HasValue) query = query.Where(f => f.MesaId == mesaId.Value);
        if (meseroId.HasValue) query = query.Where(f => f.MeseroId == meseroId.Value);
        if (desde.HasValue) query = query.Where(f => f.FechaCreacion >= desde.Value);
        if (hasta.HasValue)
        {
            var hastaInclusivo = hasta.Value.TimeOfDay == TimeSpan.Zero ? hasta.Value.Date.AddDays(1).AddTicks(-1) : hasta.Value;
            query = query.Where(f => f.FechaCreacion <= hastaInclusivo);
        }

        var pedidosBase = query
            .OrderByDescending(f => f.FechaCreacion)
            .Select(f => new
            {
                f.Id,
                f.Numero,
                f.OrigenPedido,
                f.FechaCreacion,
                Mesa = f.Mesa != null ? $"Mesa {f.Mesa.Numero}" : "-",
                Mesero = f.Mesero != null ? f.Mesero.NombreCompleto : "-",
                f.Estado,
                f.Monto,
                f.FechaPagado
            })
            .ToList();

        var paidExportIds = pedidosBase.Where(p => p.Estado == SD.EstadoOrdenPagado).Select(p => p.Id).ToList();
        var pagosExport = new Dictionary<int, (decimal Neto, decimal Desc)>();
        if (paidExportIds.Count > 0)
        {
            var idSet = paidExportIds.ToHashSet();
            var pagosBatch = _context.Pagos
                .AsNoTracking()
                .Include(p => p.PagoFacturas)
                .Where(p => (p.FacturaId.HasValue && idSet.Contains(p.FacturaId.Value))
                    || p.PagoFacturas.Any(pf => idSet.Contains(pf.FacturaId)))
                .ToList();
            var nm = CobroFacturaHelper.NetoCobradoPorFactura(idSet, pagosBatch);
            var dm = CobroFacturaHelper.DescuentoPorFactura(idSet, pagosBatch);
            foreach (var pid in paidExportIds)
                pagosExport[pid] = (nm.GetValueOrDefault(pid), dm.GetValueOrDefault(pid));
        }

        var pedidos = pedidosBase.Select(f => new
        {
            f.Numero,
            Tipo = PedidoOrigenHelper.TipoDesdeOrigen(f.OrigenPedido),
            f.FechaCreacion,
            f.Mesa,
            f.Mesero,
            f.Estado,
            Monto = f.Monto,
            DescuentoCordobas = f.Estado == SD.EstadoOrdenPagado && pagosExport.TryGetValue(f.Id, out var pe) ? pe.Desc : (decimal?)null,
            TotalNetoCobradoCordobas = f.Estado == SD.EstadoOrdenPagado && pagosExport.TryGetValue(f.Id, out var pn) ? pn.Neto : (decimal?)null,
            f.FechaPagado
        }).ToList();

        var excel = _excelExportService.ExportarPedidos(pedidos);
        var nombre = $"pedidos_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
        return File(excel, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", nombre);
    }

    private string GenerarNumeroFactura()
    {
        var fecha = DateTime.Today;
        var ultimo = _context.Facturas
            .Where(f => f.FechaCreacion.Date == fecha)
            .OrderByDescending(f => f.Id)
            .FirstOrDefault();

        if (ultimo == null)
            return $"{fecha:yyyyMMdd}-0001";

        var partes = ultimo.Numero.Split('-');
        if (partes.Length == 2 && int.TryParse(partes[1], out int consecutivo))
        {
            return $"{fecha:yyyyMMdd}-{(consecutivo + 1):D4}";
        }

        return $"{fecha:yyyyMMdd}-{(ultimo.Id + 1):D4}";
    }
}

public class CambiarEstadoPedidoRequest
{
    public string Estado { get; set; } = string.Empty;
}

public class CambiarMesaPedidoRequest
{
    public int MesaId { get; set; }
}

public class SepararCuentaRequest
{
    public List<LineaAMover> LineasAMover { get; set; } = new();
}

public class LineaAMover
{
    public int FacturaServicioId { get; set; }
    public int Cantidad { get; set; }
}
