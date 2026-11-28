using System;
using System.Linq;
using System.Threading.Tasks;
using BarRestPOS.Data;
using BarRestPOS.Models.Entities;
using BarRestPOS.Services.IServices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BarRestPOS.Controllers.Api.V1;

[Authorize(Policy = "Administrador")]
[Route("api/v1/costos")]
public class CostosApiController : BaseApiController
{
    private const string ClavePrincipal = "Principal";

    private readonly ApplicationDbContext _context;
    private readonly IAuditService _auditService;

    public CostosApiController(ApplicationDbContext context, IAuditService auditService)
    {
        _context = context;
        _auditService = auditService;
    }

    [HttpGet("estado")]
    public async Task<IActionResult> ObtenerEstado()
    {
        var estado = await _context.CostosEstados
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Clave == ClavePrincipal);

        if (estado == null || string.IsNullOrWhiteSpace(estado.DatosJson))
        {
            return OkResponse(new
            {
                inicializado = false,
                datosJson = (string?)null,
                fechaActualizacion = (DateTime?)null,
                usuarioActualizacion = (string?)null
            });
        }

        return OkResponse(new
        {
            inicializado = true,
            datosJson = estado.DatosJson,
            fechaActualizacion = estado.FechaActualizacion,
            usuarioActualizacion = estado.UsuarioActualizacion
        });
    }

    [HttpPut("estado")]
    public async Task<IActionResult> GuardarEstado([FromBody] GuardarCostosEstadoRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.DatosJson))
        {
            return FailResponse("DatosJson es requerido.");
        }

        var ahora = DateTime.Now;
        var usuario = User.Identity?.Name ?? "sistema";

        var estado = await _context.CostosEstados
            .FirstOrDefaultAsync(x => x.Clave == ClavePrincipal);

        if (estado == null)
        {
            estado = new CostosEstado
            {
                Clave = ClavePrincipal,
                DatosJson = request.DatosJson,
                FechaCreacion = ahora,
                FechaActualizacion = ahora,
                UsuarioActualizacion = usuario
            };
            _context.CostosEstados.Add(estado);
        }
        else
        {
            estado.DatosJson = request.DatosJson;
            estado.FechaActualizacion = ahora;
            estado.UsuarioActualizacion = usuario;
        }

        await _context.SaveChangesAsync();

        await _auditService.RegistrarAccionAsync(
            "COSTOS_ESTADO_GUARDADO",
            null,
            null,
            new { clave = ClavePrincipal, longitudBytes = request.DatosJson.Length, usuario });

        return OkResponse(new
        {
            fechaActualizacion = estado.FechaActualizacion,
            usuarioActualizacion = estado.UsuarioActualizacion
        });
    }

    [HttpDelete("estado")]
    public async Task<IActionResult> LimpiarEstado()
    {
        var estado = await _context.CostosEstados
            .FirstOrDefaultAsync(x => x.Clave == ClavePrincipal);

        var existia = estado != null;
        if (estado != null)
        {
            _context.CostosEstados.Remove(estado);
            await _context.SaveChangesAsync();
        }

        await _auditService.RegistrarAccionAsync(
            "COSTOS_ESTADO_LIMPIADO",
            null,
            null,
            new { clave = ClavePrincipal, existia, usuario = User.Identity?.Name ?? "sistema" });

        return OkResponse(new { limpiado = true }, "Estado de costos limpiado.");
    }

    [HttpGet("ventas-reales")]
    public async Task<IActionResult> ObtenerVentasReales()
    {
        var dias15Desde = DateTime.Today.AddDays(-14);
        var dias30Desde = DateTime.Today.AddDays(-29);

        var itemsAgrupados = await _context.FacturaServicios
            .AsNoTracking()
            .Where(fs => fs.Servicio.Activo
                && fs.Factura.Estado != "Cancelado"
                && fs.Factura.Estado != "Anulado"
                && fs.Factura.FechaCreacion >= dias30Desde)
            .GroupBy(fs => new
            {
                fs.ServicioId,
                fs.Servicio.Codigo,
                fs.Servicio.Nombre,
                fs.Servicio.Precio,
                fs.Servicio.PrecioCompra
            })
            .Select(g => new
            {
                productoId = g.Key.ServicioId,
                codigo = g.Key.Codigo,
                nombre = g.Key.Nombre,
                precioActual = g.Key.Precio,
                precioCompraActual = g.Key.PrecioCompra,
                ventas15Dias = g.Sum(x => x.Factura.FechaCreacion >= dias15Desde ? x.Cantidad : 0),
                ventas30Dias = g.Sum(x => x.Cantidad)
            })
            .ToListAsync();

        var items = itemsAgrupados
            .OrderByDescending(x => x.ventas30Dias)
            .ToList();

        return OkResponse(new
        {
            dias15Desde,
            dias30Desde,
            items
        });
    }

    [HttpPost("aplicar-precio-pos")]
    public async Task<IActionResult> AplicarPrecioPos([FromBody] AplicarPrecioPosRequest? request)
    {
        if (request == null || request.ProductoId <= 0 || request.PrecioVenta < 0 || request.PrecioCompra < 0)
        {
            return FailResponse("Datos inválidos. ProductoId debe ser mayor a 0 y los precios deben ser mayores o iguales a 0.");
        }

        var producto = await _context.Servicios
            .FirstOrDefaultAsync(s => s.Id == request.ProductoId);

        if (producto == null)
        {
            return FailResponse("Producto no encontrado.", StatusCodes.Status404NotFound);
        }

        var precioAnterior = producto.Precio;
        var precioCompraAnterior = producto.PrecioCompra;

        producto.Precio = request.PrecioVenta;
        producto.PrecioCompra = request.PrecioCompra;

        await _context.SaveChangesAsync();

        await _auditService.RegistrarAccionAsync(
            "COSTOS_PRECIO_APLICADO_POS",
            null,
            null,
            new
            {
                productoId = producto.Id,
                nombre = producto.Nombre,
                precioAnterior,
                precioNuevo = producto.Precio,
                precioCompraAnterior,
                precioCompraNuevo = producto.PrecioCompra
            });

        return OkResponse(new
        {
            id = producto.Id,
            nombre = producto.Nombre,
            precio = producto.Precio,
            precioCompra = producto.PrecioCompra
        });
    }

    public class GuardarCostosEstadoRequest
    {
        public string? DatosJson { get; set; }
    }

    public class AplicarPrecioPosRequest
    {
        public int ProductoId { get; set; }
        public decimal PrecioVenta { get; set; }
        public decimal PrecioCompra { get; set; }
    }
}

