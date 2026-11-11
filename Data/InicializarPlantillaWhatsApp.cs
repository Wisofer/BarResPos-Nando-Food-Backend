using BarRestPOS.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BarRestPOS.Data;

public static class InicializarPlantillaWhatsApp
{
    public static void CrearPlantillaDefaultSiNoExiste(ApplicationDbContext context, ILogger logger)
    {
        try
        {
            // Si el cliente ya tiene cualquier plantilla registrada, se respeta intacta sin sobrescribir
            if (context.PlantillasMensajeWhatsApp.Any())
            {
                logger.LogInformation("Plantillas de WhatsApp existentes detectadas. Se preservan sin cambios.");
                return;
            }

            logger.LogInformation("Creando plantilla por defecto de WhatsApp...");

            var nuevaPlantillaDefault = new PlantillaMensajeWhatsApp
            {
                Nombre = "Plantilla por Defecto",
                Mensaje = "*{NombreRestaurante} - TICKET DIGITAL*\n" +
                          "==========================================\n" +
                          "*Cliente:* {NombreCliente}\n" +
                          "*Pedido:* {CodigoPedido}\n" +
                          "*Fecha:* {Fecha}\n\n" +
                          "*Detalle de tu Compra:*\n" +
                          "{DetallePedido}" +
                          "==========================================\n" +
                          "*Subtotal:* {Subtotal}\n" +
                          "{Descuento}" +
                          "*Total a Pagar:* {Total}\n" +
                          "*Método de Pago:* {MetodoPago}\n" +
                          "==========================================\n" +
                          "¡Muchas gracias por su preferencia!",
                Activa = true,
                EsDefault = true,
                FechaCreacion = DateTime.Now
            };

            context.PlantillasMensajeWhatsApp.Add(nuevaPlantillaDefault);
            context.SaveChanges();

            logger.LogInformation("Plantilla por defecto de WhatsApp creada correctamente.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error al crear la plantilla por defecto de WhatsApp.");
        }
    }
}

